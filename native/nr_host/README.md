# DLSS NR host

This directory contains the maintained DLSS5Tool-derived host used by this
application, under the accompanying MIT license. It replaces the build-time
dependency on a mutable, ignored `_ref` checkout. Build with
`native/build-host.bat`; NVIDIA NGX headers/libraries remain in `third_party`.

Use `DLSS5_HOST_OUTPUT` and `DLSS5_HOST_INTERMEDIATE` to redirect the DLL
and build intermediates for isolated tests. The Windows SDK supplies Cabinet
for LZMS decompression and D3DCompiler for the output gain shader.

## Ordered passes, B weights and output gain

Call `dlssnr_configure_passes` once after `dlssnr_init` and before
`dlssnr_create_feature` when using these extensions. Omit this call for a
single pass with the built-in weights and unit gain. The second preset is
0 (off), 1 (A) or 2 (B). Call `dlssnr_append_pass` for each additional pass
before feature creation. Its preset is 0 (Auto), 1 (A) or 2 (B). To use
Auto for pass two, leave the original second preset off and append Auto.
Each feature owns its NGX parameters and history. All passes share the original
motion field, depth and reset flag. Changing motion guidance recreates all
features with the same pass settings.

`model_weights.h` reads the [OptiScaler-F5 NRWD v1 format](https://github.com/janblade/OptiScaler-F5-DLSSNR-Multipass/releases/tag/v0.1.42).
It validates the resource size and base CRC32, decompresses the byte differences
with LZMS and verifies the reconstructed CRC32. Only the process-private copy
of the read-only `WEIGHTS_CC_SMALL_FP8` data resource changes. Shutdown restores
it before unloading the runtime. All B passes use the same weights. A failed
selection aborts session creation. The ZIP and MSIX packages include the
unmodified StrongB and RealPhoto differences under `runtime/nr_weights`
for non-commercial use. See the [upstream credits](../../docs/licenses/OptiScaler-F5-NR-Weights-NOTICE.txt).

An extra texture per in-flight slot is allocated only for multiple passes
or non-unit gain. Passes alternate between the two output textures. `output_gain.h` scales the final correction against the original input
before temporal filtering. For gain above 1, the extra change per channel is
limited to half the larger absolute input or result value. The shader clamps
normalized RGB to [0, 1] and keeps the input alpha. Tiled jobs restrict this
operation to the active rectangle.

## Shared frames

`gpu_frames.h` adds per-slot committed D3D12 shared buffers for RGBA input,
R16G16 motion and NR output. The managed CUDA owner checks the adapter LUID
before importing them. Existing CPU process/enqueue/dequeue interfaces retain
their behavior, including RGBA16F and tiled processing.

The GPU frame contract is synchronous:

1. Configure motion guidance and call `dlssnr_gpu_frames_create` before importing
   buffers. A pending feature reconfiguration is applied here.
2. Obtain the next idle native slot and fill its color/motion buffers in CUDA.
3. Complete the CUDA stream, then call `dlssnr_gpu_frames_process`. It performs
   GPU copies, NR evaluation and output copy, and waits for its D3D12 fence.
4. CUDA may now consume the output. Finish that work before another transaction
   or shutdown. Feature reconfiguration invalidates imports; the caller must
   release them first. The application holds configuration fixed per transcode.
5. Unmap/free CUDA imports before `dlssnr_gpu_frames_close` or host shutdown.

Shared buffers enter and leave D3D12 in COMMON state. Handles belong to the
exporter and stay open until imports are released. No host memory pointer is
interpreted as a device pointer, and GPU transaction failures are not retried
through the CPU path with sentinel inputs. The shader kernels and their tests
are under `src/Dlss5Demo.Core/Cuda` and `tests/Dlss5Demo.Tests`.
