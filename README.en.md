**English** | [**中文**](README.md)

<div align="center">
  <img src="src/Dlss5Demo.App/Assets/dlss5-video-enc.png" alt="Logo" width="96">

  <h1>Dlss5VideoEnc</h1>

  <h3>NVIDIA DLSS NR / RTX Video Transcoding Workbench</h3>

  <h4>
    A Windows desktop transcoder built with Avalonia 12 + FluentAvalonia<br>
    Optional DLSS NR denoising → optional RTX Video super resolution (2× / 4×) → optional optical-flow / RIFE interpolation (2× / 4× / 6×) → FFmpeg encoding, with HDR and a live side-by-side preview
  </h4>
  <div>
    <a href="https://github.com/Johnwikix/Dlss5VideoEnc/releases/latest"><img src="https://img.shields.io/github/downloads/Johnwikix/Dlss5VideoEnc/total?label=Downloads" alt="Downloads"></a>
    <img src="https://img.shields.io/badge/Language-C%23-purple" alt="C#">
    <img src="https://img.shields.io/badge/UI-Avalonia%2012-blue" alt="Avalonia">
    <img src="https://img.shields.io/badge/Theme-FluentAvalonia%203-blue" alt="FluentAvalonia">
    <img src="https://img.shields.io/badge/.NET-10.0-purple" alt=".NET 10">
    <img src="https://img.shields.io/badge/Platform-Windows%2010%2B%20x64-blue" alt="Platform">
    <img src="https://img.shields.io/badge/GPU-NVIDIA%20RTX-76B900" alt="NVIDIA RTX">
    <img src="https://img.shields.io/badge/License-MITNC--1.0-red" alt="License">
  </div>

  <div>
    <a href="https://github.com/Johnwikix/Dlss5VideoEnc"><img src="https://img.shields.io/badge/GitHub-Johnwikix%2FDlss5VideoEnc-181717?logo=github&logoColor=white" alt="GitHub Repo"></a>
    <img src="https://img.shields.io/github/stars/Johnwikix/Dlss5VideoEnc?style=social" alt="Stars">
    <img src="https://img.shields.io/github/forks/Johnwikix/Dlss5VideoEnc?style=social" alt="Forks">
    <img src="https://img.shields.io/github/watchers/Johnwikix/Dlss5VideoEnc?style=social" alt="Watchers">
  </div>

  <br>

</div>

<br>

## 📥 Download & Install

### One-command, self-signed all-in-one MSIX for three GPU backends

Run `pwsh -File .\tools\package-three-gpu.ps1` from the repository root on Windows x64. By default it packages the NVIDIA, AMD and Intel workers, all verified models/HIP modules and the pinned `fruc_vulkan` FFmpeg already tracked under `runtime\` (via Git LFS), producing a self-contained MSIX and public CER in `dist\ThreeGPU-version-time\` with signing and integrity checks. It does not install the app, trust certificates or retain the signing key.

To install, verify the `.cer` fingerprint independently, import the `.cer` into Local Machine → Trusted People, and install the `.msix`. No separate `prepare-three-gpu.ps1` or model import step is needed before running on supported NVIDIA, AMD (RX 9060 / 9070) or Intel (Arc 140V / B570 / B580) GPUs. The two NVIDIA B deltas are non-commercial only, and this all-in-one package is for private/local use only (do not redistribute). Pass `-RebuildWorkers` if you want to re-download and recompile workers from upstream archives; see [dependencies and verification](docs/experimental-nr.md).

<div align="center">

| [ZIP / folder release](https://github.com/Johnwikix/Dlss5VideoEnc/releases/latest) | [MSIX package](https://github.com/Johnwikix/Dlss5VideoEnc/releases/latest) |
| :---: | :---: |
| Portable, ships .NET, FFmpeg, NVIDIA / AMD / Intel NR & VSR runtimes, all models and RIFE; logs and settings live next to the app, redirectable with `DLSS5_DATA_DIR` | The exact same all-in-one payload, installable with `Add-AppxPackage` after signing; data is redirected to the MSIX private LocalCache |

</div>

Both editions are produced by `tools\package.ps1` as a complete `win-x64` payload in a timestamped `dist\` folder. In this private repository, binary runtimes, FFmpeg shared libraries and models under `runtime\` are tracked with **Git LFS** — run `git lfs pull` after cloning to build, run or package directly, or refresh them via "Runtime & Model Preparation" below.

Unsigned MSIX packages require a trusted signature. Use `-CreateTestCertificate`, then import the `.cer` into Trusted Root Certification Authorities before installing.

### GPU availability

The workbench detects adapters and opens hardware encoders for each codec at startup. It dims unavailable modules, disables unsupported choices within shared controls and falls back to software encoding when the selected backend is unavailable. Mixed systems can expose several encoders.

| Feature | Requirements |
| --- | --- |
| Video conversion, audio, filters, GIF | CPU and the bundled FFmpeg libraries |
| H.264, HEVC, AV1 hardware encoding | NVIDIA NVENC, Intel QSV or AMD AMF, checked per codec |
| Hardware decoding | NVIDIA NVDEC. Auto can fall back to CPU at the first frame. |
| Experimental NR and still images | Optional [AMD RX 9060 / 9070 or Intel Arc 140V / B570 / B580](docs/experimental-nr.md) (workers & models are bundled in `runtime\experimental-nr`, overridable via `DLSS5_EXPERIMENTAL_NR_DIR`). Single-pass SDR only. |
| NVIDIA DLSS NR and still images | NVIDIA RTX, NR host and a compatible runtime. Motion guidance and fine matching are checked separately. |
| RTX Video super resolution and forced HDR | Separate RTX Video and driver checks. Forced HDR also needs a 10-bit encoder and is disabled with RIFE. |
| Interpolation | A successful NVIDIA Vulkan optical flow trial, or RTX on Windows 11 24H2 or later with the RIFE model and the Windows ML NVIDIA TensorRT RTX provider |

RIFE stays disabled during the background Windows ML provider check. Other features remain available. Input format, frame size, model compatibility and available memory are checked during processing. Run the test executable with `--detect` for the detected capabilities.

<br>

## 🌟 Features

### 🎬 Video Transcoding & Encoding

#### Non-RTX hardware and CPU-only encoding

The workbench falls back to software when the default NVENC encoder is unavailable. You can also select a detected Intel QSV or AMD AMF encoder. Without a recognized RTX adapter or the NR host, the CLI and desktop `--autorun` default to software decoding, `libx265` and NR off. Use `--cpu 1` on any machine to skip GPU detection and disable GPU enhancements. Direct video transcoding needs only the six matching FFmpeg shared libraries. Set `DLSS5_RUNTIME_DIR` to their directory. Still image enhancement requires an available NR backend.

Choose AMD or Intel under **DLSS NR → NR 后端** to enable experimental NR. The workbench remembers the selection. The CLI and desktop `--autorun` accept `--nr-backend amd` or `--nr-backend intel`. Automatic detection never selects these backends. They use separate workers, software decode and SDR RGBA8 with no NVIDIA optical flow, SR, interpolation or forced HDR. Intel prefers Arc 140V and excludes 140T. Both workers and their verified models are bundled under `runtime\experimental-nr` (and can be overridden with `DLSS5_EXPERIMENTAL_NR_DIR`); unsupported adapters and processing errors fail the job. See the [experimental NR guide](docs/experimental-nr.md).

The navigation pane starts collapsed. Use the menu button to expand it. The workbench groups settings into Video, Audio, Picture, Enhancement and DLSS NR tabs. Workbench jobs process the whole video even if an older configuration limited exports to 60 frames. To test a short clip, use `--frames 60` with the CLI or `--autorun`. Drag the divider between the queue and comparison preview to resize them, or toggle the log below the preview. Picture settings can fit an aspect-preserving bounding box or specify one dimension. Video settings include 23.976, 29.97 and 59.94 fps. Interpolation sets the frame rate from its multiplier.

The Video tab has separate Profile, Level and Tier selectors. Existing settings default to automatic selection. Select a completed queue item to compare the source with the actual encoding profile, resolution and frame rate read from the output file. Both CLI and `--autorun` accept options such as `--encoder libx265 --profile main10 --level 4.1 --tier high --gop 60 --bframes 2`.

- `--profile` accepts `auto`, H.264 `baseline/main/high` or HEVC `main/main10`. HEVC Main is 8-bit. Choose Auto or Main 10 to preserve HDR. Main 10 also supports 10-bit SDR output. Direct HEVC Main 10 HDR10 exports preserve mastering display and content light metadata from the first frame.
- `--level` accepts `auto` or codec-specific levels from 3.0 to 6.2. Excessive output dimensions or frame rates produce an error. HEVC `--tier auto|main|high` selects the bitrate tier. High requires an explicit level of 4.0 or higher.
- `--gop` limits keyframe spacing (1–1000 frames). `--bframes` limits consecutive AVC/HEVC B-frames (0–4, disabled for Baseline). Both accept `auto`. Hardware support depends on the device and driver.
- Automatic settings retain the existing GPU fast paths. Explicit constraints keep RTX Video super resolution and RIFE available and transfer frames through host memory to the selected encoder, including NVENC. This can reduce throughput.

```powershell
# Keep all audio tracks, language tags, embedded subtitles and source frame timing
dotnet run --project src/Dlss5Demo.Cli -c Release -- in.mkv --cpu 1 --encoder libx265 --quality 21 --audio-track all --subtitles 1 --output archive.mkv
# Batch conversion to 24 fps within a 1080p bounding box
dotnet run --project src/Dlss5Demo.Cli -c Release -- D:\Input --output-dir D:\Out --cpu 1 --encoder libx264 --bitrate 4500 --two-pass 1 --fit 1920x1080 --fps 24 --audio aac --audio-bitrate 192
# Select the second audio track in the packaged desktop app
.\Dlss5VideoEnc.exe --autorun in.mkv out.mp4 --cpu 1 --encoder libx264 --audio-track 2 --audio aac --gain -3
```

- With NR, super resolution, interpolation and driver HDR mapping off, decoded frames pass directly through the filters to the encoder. Source timing preserves variable frame intervals for AVC and HEVC in MP4, MKV and MOV. The pipeline retains sample aspect ratio and supported rotation tags, and pads odd dimensions to even sizes. HEVC, AV1 and VP9 support 10-bit HDR. Direct H.264, MPEG-4, GIF or `--hdr sdr` output explicitly tone maps PQ / HLG → linear (`npl=203`) → `mobius:desat=0:param=0.6` (using the `iec61966-2-1` curve tagged as BT.709) from the source matrix / transfer / primaries / range and writes BT.709 limited SDR (or full-range RGBA when NR is enabled). MP4/MOV finalization moves the index to the front.
- `--container mp4|mkv|mov|avi|gif` follows the output extension by default, falling back to MP4. The CLI generates a collision-safe `name_dlss5` beside the input. Use `--preset p1|p3|p5|p7` from fastest to slowest and `--quality 0..51` for quality mode or `--bitrate` for target kbps. Direct two-pass `libx264` and `libx265` reread the input and store only temporary statistics. Use `--two-pass 1` in the CLI or the existing standalone `--two-pass` in the desktop app.
- Audio and subtitle options include `--audio-track default|all|number` (one-based), `--audio copy|aac|mp3|opus|vorbis|flac|ac3|none`, `--audio-bitrate 32..512` (kbps), `--gain -30..30` (dB for re-encoding), and `--subtitles 1`. The default copies one preferred audio track and omits subtitles. Selected tracks share encoding settings and retain language, title and timing offsets. Subtitle copying works best with MKV. GIF omits audio and subtitles.
- Missing requested tracks, incompatible stream copies and unavailable forced hardware encoders or NVDEC fail the item and remove unfinished files. The CLI continues the batch and returns 0 on success, 1 on failure or 130 on Ctrl+C. Finalized cancellation clips remain available separately.

#### Encoding and enhancement

- 🎞️ **Codecs & containers**: `hevc_nvenc` by default on supported RTX systems, plus `h264_nvenc` / `av1_nvenc`, software `libx264` / `libx265` / `libsvtav1` / `libvpx-vp9`, and AMD AMF / Intel QSV backends. Audio can be copied or re-encoded with bitrate and gain controls; two-pass encoding and software fallbacks are supported
- 🧩 **NVDEC hardware decode**: Auto (NVDEC first), forced NVDEC, and CPU software decode, shared by the GUI, CLI and batch entry points. Auto is the default; the CLI uses `--decoder auto|nvdec|cpu` and `--decode-device 0` to pick a CUDA device. NVDEC is reported as confirmed only after the first CUDA hardware surface arrives; the host path is confirmed after a successful readback. On first-frame initialization failure, Auto restarts from the beginning in software; after frames have been delivered it stops instead of mixing the timing history of two backends
- 🌈 **End-to-end HDR**: HDR sources decode through zscale to RGBA16F, NR and history accumulation keep floating-point pixels, VSR uses 10-bit RGB textures and outputs RGBA16F, and the result is converted back to 10-bit RGBA for the encoder. PQ / HLG / AV1 HDR are all verified
- 🔒 **Output protection**: input / output paths are session-only and never persisted; changing the source regenerates the output name, and existing files or folders get `_1`, `_2` suffixes. Core atomically reserves a new filename before encoding and keeps ownership, so concurrent jobs targeting the same path cannot overwrite existing content
- 🖥️ **Live comparison preview**: source and processed frames stay side by side, with live progress, speed, frame counts and logs. The completion state also shows the post-interpolation frame count; generated frames are not played back in the preview

The NVDEC path follows `little-fancy-tool-ava`'s hybrid approach, keeping the compatibility frame interface and HDR color conversion for NR / VSR. The compatibility path still reads hardware frames back, converts color on the CPU and uploads again, while the SDR RIFE combination can connect NVDEC, NR, RTX Video and NVENC through shared GPU memory. **RTX 5070 Ti / driver 617.14 has been verified at 4K/8K for SDR, PQ, HLG and AV1 HDR; NVDEC and software decode produce identical RGBA pixels.** Independent toggle combinations, cancel/restart, software two-pass, and a published-package NVDEC → NR → RTX Video 4K→8K → PQ interpolation run were also verified. See the [NVDEC integration record](docs/NVDEC_DECODING.md) for boundaries, the short-clip matrix and decode-stage CPU timings.

### 🧠 DLSS NR Denoising & Temporal Stability

By default a transcode keeps the NR session's continuous history and estimates motion vectors from the current frame to the previous one with the NVIDIA Optical Flow API. The vectors feed NR and align the output-correction history. NR runs at source resolution by default (before super resolution), so vectors and NR input share the same coordinate system.

Anti-flicker accumulation stores the signed correction "NR output − NR input" and adds it back to the current input. Local color mismatch, motion boundaries, out-of-bounds and invalid pixels, and scene cuts reject stale history; scene cuts also reset NR and optical-flow history. History decay follows the source frame rate, and preview and encoding use the same processed result; HDR uses floating-point corrections.

- ⚡ **CUDA GPU temporal processing** runs grayscale conversion, motion-vector expansion, confidence filtering and correction accumulation on CUDA for SDR and HDR with optical flow enabled. NVOFA estimates the flow. NR and CUDA share RGBA8 or RGBA16F frames, and motion fields and history stay on the GPU. Compatibility decode, SR and encode interfaces still pass host frames. The compatibility path covers disabled optical flow, older hosts and unavailable interop. Use `--gpu-temporal 0` to compare paths with the same settings
- HDR with fine optical flow and continuous history can prepare the next frame while NR and correction history process the current frame, when the required GPU buffers are available. Each stage processes source frames in order. Use `--nr-queue 0` to compare the serial GPU path
- 🎛️ **Independent toggles**: the GUI's "Optical flow motion vectors" and "NR continuous history" are checked by default and persisted. Disabling optical flow keeps static-region accumulation; disabling continuous history resets NR every frame and stops correction accumulation. Core exposes `MotionGuidance`, `ContinuousHistory` and `TemporalStabilization` separately. "Fine motion matching" (`FineMotion` / `--fine-motion 1`) requests a finer grid, is off by default, and falls back automatically when unsupported. To compare against the original zero-motion path use `--temporal 0 --motion-guidance 0`
- 📐 **Model intensity** ranges from 0 to 5× independently for each pass. Each defaults to 1×, and the workbench sliders move in 0.1× steps. Local tone, local structure and skin structure keep the 0–5× range. Intensity above 1× may leave the image unchanged. To amplify the result, adjust output gain separately (0–2×).
- 🔍 **Fallbacks & limits**: when the optical-flow interface is unavailable or does not support the input size, static-region accumulation is used automatically and the actual path is reported in the log. This processing adds transcode time and reduces flicker, but wrong flow and scenes without real depth can still show residual artifacts

The approach follows [Magpie's temporal stabilization](https://github.com/SAOG0721/Magpie/blob/experimental/src/Magpie.Core/DLSSNRTemporal.cpp); see the [NR temporal fix](docs/DLSSNR_TEMPORAL_FIX.md), [GPU temporal report](docs/GPU_TEMPORAL_2026-10-25.md) and [strength & motion fix record](docs/NR_STRENGTH_AND_MOTION.md).

### 🔍 RTX Video Super Resolution

- 🔀 **NR can be disabled independently**: unchecking "Enable DLSS NR" skips NR, optical flow and history accumulation, and does not load the NR host or runtime. RTX Video 2×/4× remains available; with both off the app just transcodes. The toggle is persisted and legacy settings default to on. The CLI and packaged batch entry point accept `--nr 0 --sr 2` (`--nr 1` re-enables NR)
- 🧱 **SDK backend**: the driver D3D11 interface has not been validated as equivalent to the SDK path. On driver 617.14, 1800p/4K inputs silently fall back to ordinary scaling through the driver interface while the SDK handles them correctly, so the SDK backend is retained. See the [driver interface investigation](docs/RTX_VIDEO_DRIVER_INVESTIGATION.md) for experiments and pixel comparisons
- 📦 **Optional runtime components**: 2×/4× require RTX Video SDK 1.1 (or a compatible version), the SDK root in `NV_RTX_VIDEO_SDK`, and `native\vsr_host\build.bat` from the repository root to produce `runtime\vsr_host.dll` and the licensed `runtime\nvngx_vsr.dll`. Without them the Off mode still works, and choosing 2×/4× reports a clear error when a transcode starts
- 🔁 **Processing order**: "NR first (speed priority)" is checked by default and persisted: `source → optical flow / input validation → DLSS NR → history accumulation → (optional) RTX Video 2×/4× → encode`. Unchecking it switches to super resolution → NR, so NR runs at the upscaled resolution for quality-focused comparisons. With super resolution off the order toggle is disabled but its choice is retained
- 🚀 **GPU-resident encoding**: the default NR → VSR → NVENC path keeps the upscaled output in GPU memory, converts it to NV12 through a shared texture and hands it to the encoder, avoiding a full-frame readback and re-upload; previews read back a downscaled image on demand. Compressed video first writes a temporary NUT, then remuxes losslessly and merges audio; the temp file is cleaned on completion or cancellation. This requires the optional `runtime\vsr_encoder.dll` and matching FFmpeg shared libraries — see the [RTX Video SDK setup](tools/RTX_VIDEO_SDK.md). GPU-resident encoding is SDR-only; HDR, software encoding, CPU filters and SR-first configurations use the original frame transport. `--sr-gpu-encode 0` / `UseGpuVsrEncoding` disables it

### ⚡ Frame Interpolation & the GPU Pipeline

The GUI offers **NVIDIA Vulkan optical flow**, **RIFE 4.25 Lite** and **RIFE 4.25** at 2× / 4× / 6×, combinable with NR and RTX Video in any on/off configuration. While enabled, the normal frame-rate setting is suspended and restored afterwards. Interpolation runs after NR / SR and before final output-space filters and encoding. Vulkan prefers linear images to reduce readback cost and probes the original layout when unsupported; avoid downscaling before interpolation.

- 🛰️ **NVIDIA optical flow (`fruc_vulkan`)**: reuses `little-fancy-tool-ava`'s `VK_NV_optical_flow` backend, is off by default, and requires an FFmpeg master build carrying `fruc_vulkan`; the standalone NvOFFRUC SDK is not part of this path. The filter is called in-process through DLLs, while compatibility steps such as decode and muxing still use the FFmpeg EXE. RTX 5070 Ti / 617.14 has been verified at native 3840×2160 and 7680×4320 for SDR / PQ / HLG, plus NR + RTX Video 4K→8K + PQ interpolation. HDR interpolation uses full 16-bit color and outputs HEVC / AV1 10-bit; H.264 / GIF are rejected when HDR is preserved. See the [interpolation validation record](docs/NVIDIA_VULKAN_INTERPOLATION.md)
- 🤖 **RIFE 4.25**: requires Windows 11 24H2+, an NVIDIA GPU, and the NVIDIA TensorRT RTX provider of Windows ML (which may be installed on first use). SDR input / output only, up to 3840×2160. Choose Vulkan for HDR — RIFE never silently drops HDR color information; forcing HDR is skipped and logged when RIFE is selected
- 🧬 **GPU-resident frame pipeline (on by default)**: for SDR, 8-bit YUV420 / NV12, NVDEC, NVENC and no CPU filters, pixels travel `NVDEC → optional NR → optional RTX Video → CUDA RIFE → NVENC`, also supporting super resolution before NR. NR requires optical flow and GPU history processing; VSR stays in a separate process but exchanges frames through shared GPU buffers. Decoding uses a dedicated CUDA stream with five bounded ordered slots, previews read back only a downscaled image, and scene-cut detection reads back only a flag. `--gpu-enhancement 0` disables just the NR / SR GPU handoff for an A/B comparison; `--gpu-frames 0` disables the entire GPU interpolation pipeline. CPU filters, software encoding, software two-pass, unsupported formats or unavailable interop keep the compatibility path. GPU decode color conversion differs slightly from the compatibility swscale path in rounding and chroma resampling — see the [RIFE GPU handoff report](docs/GPU_RIFE_CHAIN_2026-10-25.md)
- ♻️ **Session & tensor reuse**: a single task gate owns the full resource lifecycle. One RIFE session per model and inference size is reused across consecutive jobs without sharing video timing history, and is released on model / size changes, disabling RIFE, failure, cancellation or app shutdown. Applications embedding Core should call `DlssVideoPipeline.ReleaseGpuResources()` on exit. RIFE prepares the image tensor once per input pair — 4×/6× only update each generated frame's time parameter. Static frames, scene cuts and tail frames reuse immutable NV12 data, and redundant scaling is skipped when the output resolution already matches
- 📈 **Counting convention**: source and output frame counts differ — divide 4× output fps by 4 to get the source-frame processing rate. Measurements, quality differences and limits are in the [2026-10-18 GPU pipeline report](docs/INTERPOLATION_GPU_2026-10-18.md) and the [combined performance record](docs/PERFORMANCE_NR_VERSIONS_2026-10-25.md); model provenance and SHA256 hashes are in the [RIFE model notes](docs/RIFE_MODELS.md)

### 🌈 Forced HDR10 Output

Selecting "Force HDR10 / PQ" for an SDR source performs real mapping through NVIDIA driver RTX Video HDR: `SDR decode → NR / super resolution → optional Vulkan interpolation → driver TrueHDR → BT.2020/PQ RGB→YUV → 10-bit encode`. Generated and tail frames are mapped too. HEVC / AV1 / VP9 10-bit are supported; H.264 / GIF are rejected. HDR sources keep the existing PQ / HLG path.

The driver interface needs no RTX Video SDK but requires a TrueHDR-capable NVIDIA RTX GPU / driver and this project's native host. `native\vsr_host\build-hdr.bat` (also run by `build.bat`) produces `runtime\driver_hdr_host.dll`, which the packaging script ships. Unsupported initialization or frame failures raise explicit errors, and the preview keeps showing the SDR frame stage. See the [driver HDR integration record](docs/SMOOTH_MOTION_RTX_HDR.md) for the implementation, color conventions and validation.

### 🎛️ DLSS NR weights, multiple passes and output gain

The default is **one pass of A, built-in weights and 1× gain**. Changes apply to the next queue run. For source builds, run `native\build-host.bat` to update `runtime\dlssnr_host_v2.dll`. Older hosts can still run the default configuration.

- **B model weights** include StrongB-FF7R-1250 and RealPhoto-R7-EMA500 in both the portable ZIP and MSIX. On 310.9.16, choose B or Auto and select a set in the B model weights dropdown. Both sets are for non-commercial use only, as specified in the [OptiScaler-F5 v0.1.42 release notes](https://github.com/janblade/OptiScaler-F5-DLSSNR-Multipass/releases/tag/v0.1.42). The package includes the original README and checksums under `runtime/nr_weights` and the credits in `licenses/OptiScaler-F5-NR-Weights-NOTICE.txt`.
- The workbench stores bundled selections relative to the active runtime so they survive moving a portable folder or updating MSIX. External files keep their absolute paths. You can add `nr_weights/<set>/WEIGHTS_CC_SMALL_FP8.*.diff` under `mods` or the NR directory chosen in Settings, or select a file manually.
- All B passes share the selected weights. A always uses its built-in weights. The host loads NRWD v1 in memory and checks the length and CRC32 of both the base and reconstructed weights. The DLL on disk stays intact. Missing, damaged or incompatible files produce an error. With A only, the workbench ignores saved B weights and an explicit CLI weight argument produces an error.
- **NR passes** can be added, removed and moved up or down. Keep at least one pass or turn NR off. Each pass takes the preceding result and has its own Auto/A/B preset, style, intensity, tone, structure, skin, auto-mask and NGX history. Scene cuts reset all histories. There is no fixed limit. Each pass costs GPU memory and processing time. Legacy second-pass settings load automatically.
- **Output gain** scales the difference between the original NR input and the final pass on the GPU before temporal stabilization. 0× keeps the NR input, 1× keeps the model result, and 1–2× adds a capped correction. Try 1.2× first and check edges for halos and color shifts.

The CLI and app `--autorun` use `--nr-preset` and `--intensity 0..5` for the first pass. Number subsequent passes consecutively from 2 with `--nr-passN auto|a|b|off`. Append `-style 0|1|2`, `-intensity`, `-tone`, `-structure`, `-skin` (each 0–5) or `-mask 0|1` to the numbered flag. A new pass defaults to B. `off` removes that pass and all following passes. `--nr-weights-b` and `--nr-gain 0..2` apply to the whole chain.

```powershell
dotnet run --project src/Dlss5Demo.Cli -c Release -- input.mp4 --output nr.mp4 --nr-preset a --nr-pass2 b --nr-pass2-intensity 0.6 --nr-pass3 a --nr-pass3-style 1 --nr-weights-b "mods/nr_weights/StrongB-FF7R-1250/WEIGHTS_CC_SMALL_FP8.B363EDC9.diff" --nr-gain 1.2
```

### 🗃️ DLSS NR Runtime & Model Preset

The GUI's "NR Version" list recursively discovers `nvngx_dlssnr*.dll` under `runtime\`, the custom runtime directory, and `mods\`. It displays the PE numeric version and a folder label and saves explicit choices as relative-path IDs. When the old built-in `runtime/nvngx_dlssnr.dll` is missing and a usable runtime is available, the GUI switches to Auto. For other missing IDs, it displays "Missing · <old ID>" and requires a new selection before starting a job.

The "NR Model Preset" selects a model within the same DLL. The host receives `0 auto / 1 A (legacy model) / 2 B (lightweight model)` through `dlssnr_set_options`, `dlssnr_init` and `dlssnr_create_feature`. On 310.9.16, A keeps the 310.8 model behavior and Auto selects B. **A** is the default. Legacy `auto` settings migrate to A once on upgrade. A preset change rebuilds the NR session and applies when the queue next starts. The CLI and app `--autorun` use `--nr-preset auto|a|b`.

The "Auto" resolution chain stops at the first hit: `DLSS5_NR_RUNTIME_DLL` → `mods` override → `DLSS5_GPU_SERIES` folder → **root active version `runtime\nvngx_dlssnr.dll`** → generation-matched `nr\` variants (only when the root file is absent) → the lowest version under `nr\`. Generation matching identifies the RTX 20/30/40/50 generation from the NVIDIA adapter with the most VRAM (by PCI device ID range), considers only folders whose names declare support for that generation, and prefers **lower versions** (unknown versions last). With NR disabled no DLL is resolved or loaded.

The host releases all features on a worker thread and calls the runtime’s per-device `NVSDK_NGX_D3D12_Shutdown1` before unloading the DLL when available. If the three-second watchdog expires, completed output stays intact. Restart the app before starting another NR session.

The current `runtime` contains one NR DLL, the 310.9.16 community build. Preset A remains the default after removing the 310.8 DLLs.

| Location | Version & origin | Bytes | SHA-256 |
| :--- | :--- | ---: | :--- |
| `runtime\nr\Community-Patched-310.9.16-RTX20-RTX30-RTX40-Series\nvngx_dlssnr.dll` | 310.9.16.0 community patch, originally labeled RTX 20/30/40 | 276,162,560 | `A8A237A967469C455A84654932B513AB656FBAA1E0C44504B1E1BF0890F902B8` |

`runtime\NR_OPTIONS_README.txt` records the provenance of the original options package. Historical validation reports reference the removed root DLL and `NVIDIA-Original-310.9.16-RTX50-Series-Only/...`. Their measurements apply to the DLLs used at the time.

### ⌨️ Command Line (CLI)

`src/Dlss5Demo.Cli` shares `Dlss5Demo.Core` with the GUI. Positional arguments are inputs (files or folders; folders expand supported video extensions); outputs use `--output` (single input) or `--output-dir` (multiple inputs, defaulting to each source folder) with automatic naming. Every flag takes one value. Switches cover NR strength and temporal options, decode mode, super resolution and order, interpolation backend and multiplier, the GPU pipeline, HDR output, encoder and quality, preview, frame limits, and NR runtime / preset.

```powershell
# NR + 2x super resolution + automatic decode
dotnet run --project src/Dlss5Demo.Cli -c Release -- input.mp4 --output output.mp4 --nr 1 --sr 2 --decoder auto

# Standalone 2x optical-flow interpolation (add --nr 1, --sr 2 to combine NR / SR)
dotnet run --project src/Dlss5Demo.Cli -c Release -- input.mp4 output.mp4 --nr 0 --interpolate 1 --interpolation-multiplier 2

# RIFE 4x interpolation (Lite / Full); compare against the host-frame path
dotnet run --project src/Dlss5Demo.Cli -c Release -- input.mp4 output.mp4 --interpolate 1 --interpolation-backend rife --rife-model lite --interpolation-multiplier 4

# Forced HDR10 with an explicit NR runtime and model preset
dotnet run --project src/Dlss5Demo.Cli -c Release -- input.mp4 output-hdr.mp4 --hdr force --nr-runtime 'runtime/nr/Community-Patched-310.9.16-RTX20-RTX30-RTX40-Series/nvngx_dlssnr.dll' --nr-preset a
```

Other comparison switches: `--gpu-temporal 0`, `--motion-guidance 0`, `--continuous-history 0`, `--temporal 0`, `--fine-motion 1`, `--gpu-frames 0`, `--gpu-enhancement 0`, `--sr-gpu-encode 0`, `--nr-before-sr 0`, `--nr-queue 0`, `--preview 0`, `--frames 180`, `--image-format png|jpg`. When embedding Core in another program, call `RtxVideoWorker.TryServe(args)` first at the entry point and end normal startup when it returns `true`; `TranscodeOptions.VsrWorkerExecutablePath` can point to another executable with that entry point. The desktop app, CLI and test runner are already wired up, so no extra worker installation is needed.

### 🖥️ UI & Runtime Management

“Open folder” reveals the selected source in Explorer. “Open output folder” locates the latest completed file or saved clip for that item. “Reset completed” returns finished items to the waiting state and keeps their existing outputs.

When you cancel a transcode, the workbench stops accepting new frames, drains the encoder and finalizes the clip with the corresponding audio. Wait for the queue item to confirm that the clip was saved before opening it. Cancelling an overwrite saves the clip separately and preserves the last successful export. No clip is created before frames reach the final encoder, including during cache preparation and the analysis pass of software two-pass encoding. Closing the window also waits for finalization.

Window and EXE icons use the same two-tone flat design optimized for small sizes; the vector source and generator are `src/Dlss5Demo.App/Assets/dlss5-video-enc.svg` and `tools\generate-icon.py` (MSIX assets come from `tools\generate-msix-assets.py`, which needs Pillow).

To add an NR version yourself, place the DLL at `runtime\nr\<any name>\nvngx_dlssnr.dll` and click "Refresh". Nested folders and `nvngx_dlssnr_<custom>.dll` names are supported; use the folder name to record the target GPU generation and origin, which also distinguishes original and community builds with the same version. **Only folders whose names contain `RTX20/RTX30/RTX40/RTX50` can be chosen by generation matching in "Auto" mode** (for example `Community-Patched-310.9.16-RTX20-RTX30-RTX40-Series`); when the import script preserves an archive's original folder name (such as `SF-v2`), rename it to add the generation marker. The packaging script ships every NR DLL found under `runtime`.

```powershell
.\tools\import-nr-runtimes.ps1 -ArchivePath 'H:\download\DLSSNR-DLL-Options.zip'
```

## 📊 Feature Matrix

| Category | Capability | Description | Algorithm / Implementation | Main Dependency |
| :--- | :--- | :--- | :--- | :--- |
| Decode | NVDEC / software decode | Auto (NVDEC first), forced NVDEC, CPU; full fallback on first-frame failure | FFmpeg hardware frames + CUDA surface readback, no mixed timing history | FFmpeg / NVDEC |
| Denoise | DLSS NR | A / B / Auto, custom B weights, ordered passes, 0–2× gain | In-process NGX session | `nvngx_dlssnr.dll` / `dlssnr_host_v2.dll` |
| Temporal | Optical flow & history | Motion-aligned corrections, scene-cut reset, CUDA GPU temporal processing | NVIDIA Optical Flow API + NVOFA + D3D12 / CUDA shared buffers | NVOFA / CUDA |
| Super resolution | RTX Video VSR | Off / 2× / 4×, NR-first or SR-first | RTX Video SDK backend + separate worker process + shared GPU textures | `vsr_host.dll` / `nvngx_vsr.dll` / `vsr_encoder.dll` |
| Interpolation | NVIDIA Vulkan optical flow | 2× / 4× / 6×, SDR and 16-bit HDR, 10-bit output | `fruc_vulkan` / `VK_NV_optical_flow`, in-process DLL calls | Custom FFmpeg / Vulkan |
| Interpolation | RIFE 4.25 Lite / 4.25 | 2× / 4× / 6×, SDR only, up to 3840×2160 | ONNX inference + CUDA tensor reuse | Windows ML / TensorRT RTX |
| Pipeline | GPU-resident frames | NVDEC → NR → VSR → RIFE → NVENC end-to-end | Dedicated CUDA stream + 5 bounded slots + shared GPU buffers | CUDA / NVENC |
| HDR | HDR passthrough & forced HDR10 | PQ / HLG / AV1 HDR; SDR → TrueHDR → BT.2020/PQ 10-bit | RGBA16F floating-point path + driver RTX Video HDR | `driver_hdr_host.dll` |
| Encoding | Multi-backend transcode | NVENC / AMF / QSV / software, two-pass, audio, temporary NUT remux | In-process FFmpeg + external EXE for compatibility steps | FFmpeg.AutoGen / FFmpeg shared |
| Runtime | NR version discovery | Recursive scan, relative-path IDs, generation matching, missing-file warning | `NrRuntimeCatalog` + `NrGpuAutoSelect` | .NET BCL |
| UI | Live side-by-side preview | Source / output frames, progress fps, logs, reveal-in-Explorer | Avalonia 12 + FluentAvalonia 3 | Avalonia / FluentAvaloniaUI |
| Command line | `Dlss5Demo.Cli` | Parametric entry point for every processing capability, sharing Core | Positional inputs + flags that all take values | .NET 10 |
| Publishing | ZIP / MSIX | Same self-contained payload, timestamped `dist\` folder or signed MSIX | `tools\package.ps1` / `tools\package-msix.ps1` | Windows SDK BuildTools |

## 🖼️ Screenshots

<img src="docs/img/1.png" width="50%"><img src="docs/img/2.png" width="50%">
<img src="docs/img/3.png" width="50%"><img src="docs/img/4.png" width="50%">

From left to right: main window with the DLSS NR panel and live side-by-side preview; NVIDIA optical-flow interpolation and super-resolution settings; encoding quality with 2× RTX Video; and direct transcoding with NR disabled. The UI is currently available in Chinese only.

## 🧱 Architecture

- **Projects**: `Dlss5Demo.Core` (transcode pipeline, NR / VSR / interpolation, runtime discovery, in-process FFmpeg bindings) + `Dlss5Demo.App` (Avalonia UI, assembly name `Dlss5VideoEnc`) + `Dlss5Demo.Cli` (command-line entry point referencing only Core) + `Dlss5Demo.Tests` (CPU regression and GPU validation console). `native\nr_host` / `native\vsr_host` host the C++ hosts, `packaging\Dlss5VideoEnc.Msix` is the WAP packaging project, and `tools\` holds build, import, validation and packaging scripts
- **UI**: Avalonia 12.1.1 desktop + FluentAvalonia 3.0.2 in a dark workbench layout, Serilog 4 file logging (`logs\app-*.log`), with settings and state persisted to `settings.json`
- **Bounded pipeline**: decode, optical flow / input validation, NR, history accumulation, SR and encoding / preview work on different frames, connected by 3–5 fixed buffer slots. Each stage works in frame order, NR's own history and the correction history each have one state owner, and preview and encoding use the same processed result. Caches are bounded but use more memory than the original single-frame loop
- **Separate SR process**: VSR reads and writes frames through shared memory while the control pipe carries only slot numbers and completion flags, avoiding a shared process-level NGX client with NR and preventing SR driver cleanup from blocking the main app. VSR processes frames synchronously, reusing upload buffers, textures and command allocators; an earlier multi-frame queue did not improve throughput in local measurements and was removed
- **GPU handoff**: on the compatibility path NR uses the host's two-frame submission queue so the next upload overlaps the previous GPU work, with all NGX calls issued in order by a single stage thread. The GPU optical-flow / history path keeps NVOFA, NR and correction history in one stage and waits only on relevant streams / fences across API boundaries. Optical flow uses a dedicated CUDA stream and pinned upload buffers to avoid full-context synchronization
- **Native hosts**: `dlssnr_host_v2.dll` (NR + teardown watchdog), `vsr_host.dll` (RTX Video SDK), `vsr_encoder.dll` (GPU-resident color conversion), `driver_hdr_host.dll` (TrueHDR). Matching FFmpeg EXE and DLLs live in the `runtime\` root, `DLSS5_FFMPEG` still takes priority, and the old `runtime\fruc-ffmpeg` folder was removed
- **Stability & performance**: cancellation or a stage failure stops associated processes, waits for stages to exit and then releases buffers; two-pass GPU resources are released after the frame cache is built; HDR preview converts only the pixels needed for display and reuses pooled buffers; Release builds disable initial tiered compilation so per-pixel hot paths use optimized machine code from the first call. `DLSS5_PROFILE=1` logs average milliseconds per frame per stage (parallel stage times must not be added together as total frame time)
- **Publishing**: `tools\package.ps1` produces a `win-x64` folder and ZIP carrying .NET, FFmpeg, NR / VSR runtimes and RIFE models; `tools\package-msix.ps1` reuses the same payload for MSIX. After staging, all PEs are scanned and only **genuinely malformed** 8-byte Authenticode certificate-directory entries are cleared (valid signatures are untouched, and only staged copies are modified) before `SHA256SUMS.txt` is generated. The MSIX install folder is read-only, so logs, settings and ONNX / TensorRT caches are redirected to `%LOCALAPPDATA%\Dlss5VideoEnc`

## 🛠️ Build

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/) and Windows 10 19041 or later (RIFE requires Windows 11 24H2+)
- An NVIDIA RTX GPU with a recent driver for DLSS NR, RTX Video and RIFE. See [GPU availability](#gpu-availability) for CPU, AMD and Intel options.
- A custom FFmpeg master build with the `fruc_vulkan` filter (`tools\prepare-ffmpeg.ps1` downloads and verifies a pinned version), plus matching FFmpeg shared libraries and license files
- Optional: RTX Video SDK 1.1 (`NV_RTX_VIDEO_SDK`) for 2×/4× super resolution and TrueHDR; VS 2026 and Windows SDK BuildTools (`makeappx.exe` / `signtool.exe`) for MSIX
- PowerShell 5.1 / 7. `tools\*.ps1` contains Chinese comments and strings, so scripts invoked by WinPS 5.1 **must be saved as UTF-8 with BOM**
- Python + Pillow (only needed to regenerate icons / MSIX assets)

### Runtime & Model Preparation

In this private repository, binary runtimes and models are tracked directly under `runtime\` using Git LFS (run `git lfs pull` after cloning):

- Pinned `fruc_vulkan` FFmpeg (`ffmpeg.exe`, `ffprobe.exe` and 7 shared DLLs)
- NVIDIA DLSS NR runtime, native hosts (`dlssnr_host_v2.dll` / `vsr_host.dll` / `nvngx_vsr.dll` / `vsr_encoder.dll` / `driver_hdr_host.dll`) and both community Preset B deltas (`runtime\nr_weights\`)
- RIFE 4.25 Lite / Full ONNX models
- AMD / Intel experimental NR workers, shaders and 269 SHA-256-verified models / HIP kernels (`runtime\experimental-nr\`)

To refresh these assets manually from upstream releases, you can still use the helper scripts below (`Optional-Model-Weights.zip` from [OptiScaler-F5 v0.1.42](https://github.com/janblade/OptiScaler-F5-DLSSNR-Multipass/releases/tag/v0.1.42), SHA-256 `4e3fa7258767ba786345cc7d254ca9cdf3f42c873a00db09e20d4eeffbeeb8ec`):

```powershell
# Pinned FFmpeg EXE and DLLs into the runtime root (or pass -ArchivePath for an already downloaded ZIP)
.\tools\prepare-ffmpeg.ps1
# Two verified RIFE ONNX models into the runtime root
.\tools\prepare-rife-models.ps1
# Optional: VSR and TrueHDR hosts (set NV_RTX_VIDEO_SDK first)
$env:NV_RTX_VIDEO_SDK = 'G:\SDK\RTX_Video_SDK'
native\vsr_host\build.bat
native\vsr_host\build-hdr.bat
```

`build.bat` produces `runtime\vsr_host.dll` and the licensed `runtime\nvngx_vsr.dll`; `build-hdr.bat` produces `runtime\driver_hdr_host.dll`. Place or import the DLSS NR runtime yourself: `tools\import-nr-runtimes.ps1 -ArchivePath <package.zip>`. See "DLSS NR Runtime & Model Preset" above for the current layout.

### Build from Source

```bash
dotnet build Dlss5VideoEnc.sln -c Release
dotnet run --project src/Dlss5Demo.App -c Release
dotnet run --project src/Dlss5Demo.Cli -c Release -- input.mp4 --output output.mp4 --nr 1 --sr 2
```

When `dotnet build` cannot find VS's DesktopBridge targets, the WAP project imports `Msix.NoDesktopBridge.targets`, provides empty targets, skips packaging and emits `NU1503` (NuGet skipping WAP restore) — expected for command-line builds and absent in VS. To actually produce an MSIX use `tools\package-msix.ps1` or VS's `MSBuild.exe`; `dotnet build` cannot replace it for `.wapproj`.

### Debug Run & Regression

```powershell
# VFR, multiple tracks, subtitles, resampling and two-pass conversion (ffmpeg and ffprobe on PATH)
dotnet run --project tests/Dlss5Demo.Tests -c Release -- --direct
# 34 CPU regressions and automatic NR runtime detection
dotnet run --project tests/Dlss5Demo.Tests -c Release
dotnet run --project tests/Dlss5Demo.Tests -c Release -- --detect
# Compare VSR Q1 and Q4 RGB output at 2× and 4× against repeated Q4
dotnet run --project tests/Dlss5Demo.Tests -c Release -- --vsr-effect
# RTX GPU checks: flow direction / units, HDR to SDR session switching
dotnet run --project tests/Dlss5Demo.Tests -c Release -- --gpu
# 310.9.16 passes, weights, gain, cancellation, restart and queue parity with at least 12 frames
dotnet run --project tests/Dlss5Demo.Tests -c Release -- --nr-passes "short.mp4" "mods/nr_weights/StrongB-FF7R-1250/WEIGHTS_CC_SMALL_FP8.B363EDC9.diff"
# Real NR flicker comparison on a fixed input / correction changes over the first 300 frames of three clips
dotnet run --project tests/Dlss5Demo.Tests -c Release -- --gpu-flicker "input.mp4"
dotnet run --project tests/Dlss5Demo.Tests -c Release -- --compare-video "source.mp4" "before.mp4" "after.mp4"
# Per-stage profiling and real pipeline regressions (input needs at least 12 frames)
$env:DLSS5_PROFILE = '1'
dotnet run --project tests/Dlss5Demo.Tests -c Release -- --pipeline "short.mp4"

# Generate an MP4 with audio and check cancellation, decoding and retry (requires ffmpeg and ffprobe on PATH)
dotnet run --project tests/Dlss5Demo.Tests -c Release -- --cancel-output
dotnet run --project tests/Dlss5Demo.Tests -c Release -- --vsr-transport "short.mp4"
dotnet run --project tests/Dlss5Demo.Tests -c Release -- --nr-switch "short.mp4"
# Standalone NR benchmark
dotnet run --project tests/Dlss5Demo.Tests -c Release -- --nr-benchmark "input.mp4"
```

### Publishing & Distribution

```powershell
# ZIP / folder release: carries .NET, FFmpeg, DLSS NR and RTX Video VSR runtimes
.\tools\package.ps1 -FfmpegDirectory G:\Tool\ffmpeg\bin
# One-shot command-line MSIX (makeappx.exe comes from Microsoft.Windows.SDK.BuildTools or the Windows SDK)
pwsh -NoProfile -File .\tools\package-msix.ps1 -FfmpegDirectory G:\Tool\ffmpeg\bin -Version 0.1.0.0
# Create a local test certificate matching the manifest Publisher and sign (valid on this machine only)
pwsh -NoProfile -File .\tools\package-msix.ps1 -FfmpegDirectory G:\Tool\ffmpeg\bin -CreateTestCertificate
```

`package.ps1` writes a timestamped folder under `dist\` containing a self-contained `win-x64` release and a ZIP; add `-NoRestore` if `win-x64` dependencies were already restored. It requires the `fruc_vulkan` filter and verifies RIFE model hashes, FFmpeg shared-library uniqueness and license files. `tools/nr-weights.ps1` verifies pinned SHA-256 hashes for both community weight files, the original README and the checksum list. Packaging copies only those four files and the attribution notice for the weights. Missing files or hash mismatches stop packaging. The MSIX artifact is `dist\Dlss5VideoEnc_<version>_x64.msix`, with layout and payload under `artifacts\msix\`; `-SkipStage` reuses the previous payload, `-PayloadDirectory <dir>` points at another staged payload, and `-MakeAppx` overrides the tool path.

Packaging in VS: open `Dlss5VideoEnc.sln`, select `Release|x64` (or `Debug|x64`), right-click `packaging/Dlss5VideoEnc.Msix` → Build → Deploy; setting it as the startup project enables F5. The solution configures both `Build.0` and `Deploy.0` for this project. During a VS build, `StageMsixPayload` calls `tools\package.ps1` to **clear and rebuild** `artifacts\msix\payload`, runs a self-contained publish, and copies `runtime\`, FFmpeg and licenses, so every build carries the latest code. It uses the system's Windows PowerShell 5.1 by default and does not depend on `pwsh` in PATH. Without a custom `fruc_vulkan` FFmpeg, VS deployment relaxes that check with a warning (local debugging only — interpolation is unavailable); for official packages pass `-p:MsixFfmpegDirectory=<custom FFmpeg folder>` or `-p:MsixRequireFrucVulkan=true`.

Available MSBuild properties: `-p:SkipMsixPayloadStage=true`, `-p:MsixFfmpegDirectory=<dir>`, `-p:MsixRequireFrucVulkan=true`, `-p:MsixPowerShell=pwsh`, `-p:MsixEntryPayloadPrefix=<dir>`. Signing requires the manifest `Publisher` `CN=CF259542-70C0-4852-9523-066A80212473` to match the certificate Subject exactly. `PackageCertificateThumbprint` is a machine-local thumbprint; on another machine reselect the certificate in VS's "Create App Packages" wizard (or override with `-p:PackageCertificateThumbprint=<thumbprint>`). `GenerateTemporaryStoreCertificate` is set to `false` so packaging no longer appends one-off certificates to `Cert:\CurrentUser\My`.

> ⚠️ **Known limits**: an MSIX carries every NVIDIA runtime and the RIFE models, so the full staged payload is about 1.5 GB and the compressed MSIX about 1 GB. The two community weight sets total about 40.9 MiB. Third-party license terms are governed by `docs\licenses\` and `runtime\LICENSE.txt`.

### Packaging Troubleshooting

- **`DEP1700` / missing `build.appxrecipe`**: the solution lacks the WAP project's `Build.0` configuration, so "Build Solution" skips packaging. Build the WAP project on its own and confirm that its Build checkbox is enabled and the active platform is x64 in Configuration Manager
- **`DEP1000` copying a deleted NR DLL**: staging clears and rebuilds the payload each time, but VS incremental deployment reuses the previous `build.appxrecipe` / `AppX` layout manifest. After deleting or moving an `nvngx_dlssnr.dll` under `runtime`, the stale manifest still lists `payload\runtime\nr\<old folder>\nvngx_dlssnr.dll` and deployment fails with `DirectoryNotFoundException (0x80070003)`. Delete the reproducible caches below, then Clean → Rebuild → Deploy in VS. Command-line packaging is unaffected; `tools\package-msix.ps1 -SkipStage` is a quick way to verify that the payload's `runtime\` contains only existing NR DLLs

  ```powershell
  Remove-Item -Recurse -Force -ErrorAction SilentlyContinue `
    'packaging\Dlss5VideoEnc.Msix\bin\x64\Release\AppX',
    'packaging\Dlss5VideoEnc.Msix\bin\x64\Release\Dlss5VideoEnc.Msix.build.appxrecipe',
    'packaging\Dlss5VideoEnc.Msix\obj\x64\Release\PackageLayout',
    'packaging\Dlss5VideoEnc.Msix\obj\x64\Release\Dlss5VideoEnc.Msix.wapproj.FileListAbsolute.txt'
  ```

  After trimming runtimes, the MSIX app's private `settings.json` may also hold an `NrRuntimeId` pointing at a removed subfolder; the UI then shows "Missing · …". Re-select "Auto" or `runtime` (the current default) in the "NR Version" dropdown
- **`0x800700C1` signing failure**: run `signtool sign /fd SHA256 /sha1 <thumbprint> <package>.msix` with `APPXSIP_LOG=1`. The `File has malformed certificate: ...` message identifies the PE file with a malformed Authenticode certificate directory. The removed 310.8.2.0 community SF-v2 DLL had a Security Directory pointing past EOF. `tools\package.ps1` repairs affected staged files automatically. Regenerate the payload if you have an older staged copy
- **PowerShell stage "exited with code 1"**: WinPS 5.1 decodes BOM-less UTF-8 scripts as GBK, producing a syntax error before any line runs. If `artifacts\msix\payload` is unchanged, check that `tools\package.ps1` and `tools\package-msix.ps1` are UTF-8 with BOM
- **Doubled package size / `%3B` garbage paths**: an early version joined several `WapProjPackageFile` item transforms with `;` before calling `GetDirectoryName`, packing every file twice (536 entries / 1.95 GB) and injecting mojibake paths. Now only the first `.exe` item is used and semicolon-containing prefixes raise an error; if the symptom persists, clean the WAP project's `bin\`, `obj\` and `AppPackages\` and rebuild
- **Diagnostic routine**: for MSIX signing failures re-run signtool with `APPXSIP_LOG=1`; `0x800700C1` → malformed PE certificate directory, `0x8007000B` → Publisher and certificate Subject mismatch

## 💖 Dependencies & Credits

### Third-Party Libraries & Components

| Library / Component | Purpose | License |
| :--- | :--- | :--- |
| [Avalonia](https://avaloniaui.net/) | Cross-platform UI framework (12.1.1) | MIT |
| [Avalonia.Desktop](https://avaloniaui.net/) / [Avalonia.Fonts.Inter](https://avaloniaui.net/) | Desktop runtime and Inter font | MIT |
| [FluentAvaloniaUI](https://github.com/amwx/FluentAvalonia) | Fluent Design controls (3.0.2) | MIT |
| [Serilog](https://serilog.net/) / [Serilog.Sinks.File](https://github.com/serilog/serilog-sinks-file) | Structured and file logging | Apache-2.0 |
| [FFmpeg.AutoGen](https://github.com/Ruslan-B/FFmpeg.AutoGen) | .NET bindings for the FFmpeg C API (9.0.1.1) | MIT |
| [Microsoft.Windows.AI.MachineLearning](https://learn.microsoft.com/windows/ai/) | Windows ML / TensorRT RTX provider driving RIFE ONNX inference | See SDK terms |
| [FFmpeg](https://ffmpeg.org/) | Transcoding, muxing and the `fruc_vulkan` filter (EXE + shared libraries shipped with the app, binaries not tracked, fetched by `tools\prepare-ffmpeg.ps1`) | See `runtime\LICENSE.txt` |
| NVIDIA RTX Video SDK 1.1 | RTX Video super resolution and driver TrueHDR (optional, headers / libs checked out locally) | See `docs\licenses\NVIDIA_RTX_Video_SDK_License.pdf` |
| NVIDIA Optical Flow API / NVOFA / CUDA / NVDEC / NVENC | Motion vectors, GPU temporal processing, hardware decode and encode | NVIDIA terms; see `docs\licenses\NVIDIA-Optical-Flow-Headers-LICENSE.txt` |
| [RIFE 4.25](https://github.com/hzwer/Practical-RIFE) | Lite / Full interpolation ONNX models (downloaded on demand and verified) | MIT, see `docs\licenses\RIFE-MIT-LICENSE.txt` |
| [OptiScaler-F5 v0.1.42](https://github.com/janblade/OptiScaler-F5-DLSSNR-Multipass/releases/tag/v0.1.42) | StrongB and RealPhoto community differences for Preset B | Non-commercial use only, see [credits](docs/licenses/OptiScaler-F5-NR-Weights-NOTICE.txt) |
| NVIDIA DLSS NR runtimes & community patches | Denoising models and `nvngx_dlssnr.dll` (placed locally, not tracked) | NVIDIA / respective distribution terms |
| [little-fancy-tool-ava](https://github.com/Johnwikix/LittleFancyToolAva) | Reference implementation for hybrid NVDEC and the `fruc_vulkan` backend | — |
| [Magpie](https://github.com/SAOG0721/Magpie) | Reference for DLSS NR temporal stabilization | — |

## 📄 License

The project's own code is licensed under **MITNC-1.0** (MIT + NO CLAUDE License); see [LICENSE](LICENSE). Third-party terms are in `runtime\LICENSE.txt` and `docs\licenses\` (FFmpeg, NVIDIA RTX Video SDK, NVIDIA Optical Flow Headers, RIFE, etc.). DLSS NR runtimes, RTX Video SDK components, FFmpeg binaries and RIFE / ONNX weights are not tracked in Git and must be obtained separately under their own licenses; the packaging scripts ship the corresponding license files with each release.

## 🗂️ Data Storage

- **Preferences & logs**: packaged / MSIX runs redirect to `%LOCALAPPDATA%\Dlss5VideoEnc` (MSIX maps this to the package's private LocalCache); ZIP and development runs write to the program folder and `runtime\`. `DLSS5_DATA_DIR` overrides the location
- **Settings**: `settings.json` stores the NR toggle, temporal options, model preset, NR runtime ID (a relative path), and window / UI choices. Input / output paths are never persisted or restored from legacy settings
- **Logs**: `logs\app-*.log`, with optional per-stage profiling via `DLSS5_PROFILE=1`; `runtime\*.log` are host logs
- **Caches**: ONNX / TensorRT compilation caches follow the data directory; `runtime\Cache\` and `runtime\*.log` are Git-ignored
- **Runtimes & models**: binary runtimes, FFmpeg shared libraries, host DLLs and all three GPU model sets under `runtime\` are tracked with Git LFS in this private repository (`git lfs pull` restores them on clone, or refresh via "Runtime & Model Preparation"). Moving the entire release folder does not invalidate saved NR runtime IDs

## 📚 Design & Validation Documents

- **Decode & pipeline**: [NVDEC integration record](docs/NVDEC_DECODING.md), [pipeline performance record](docs/PIPELINE_PERFORMANCE.md), [2026-10-18 GPU pipeline report](docs/INTERPOLATION_GPU_2026-10-18.md), [RIFE GPU handoff report](docs/GPU_RIFE_CHAIN_2026-10-25.md)
- **NR & temporal**: [NR temporal fix](docs/DLSSNR_TEMPORAL_FIX.md), [GPU temporal report](docs/GPU_TEMPORAL_2026-10-25.md), [strength & motion fix](docs/NR_STRENGTH_AND_MOTION.md), [NR version benchmark](docs/NR_VERSION_BENCHMARK_2026-10-25.md), [combined performance & NR version selection](docs/PERFORMANCE_NR_VERSIONS_2026-10-25.md)
- **VSR / HDR / interpolation**: [driver interface investigation](docs/RTX_VIDEO_DRIVER_INVESTIGATION.md), [driver HDR integration](docs/SMOOTH_MOTION_RTX_HDR.md), [interpolation validation record](docs/NVIDIA_VULKAN_INTERPOLATION.md)
- **Models & configuration**: [RIFE model notes](docs/RIFE_MODELS.md), [RTX Video SDK setup](tools/RTX_VIDEO_SDK.md), [changelog](docs/changelogs.md)

> Some reproduction commands in the 2026-10-25 validation reports point at removed paths such as `NVIDIA-Original-310.9.16-RTX50-Series-Only/...`; each report notes this under its title. Those measurements apply only to the DLLs available at the time.

---