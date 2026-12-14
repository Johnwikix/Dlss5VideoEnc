# 实验性 NR / Experimental NR

工作台进入 **DLSS NR → NR 后端**。选择 AMD 或 Intel 后即启用并保存。切回 NVIDIA 恢复原有 NR 开关和增强配置。按钮「重新检查组件」检查文件存在性。首次运行才会验证设备、驱动、模型和图形接口。自动选择和旧设置不会启用社区后端。只使用可信的工作进程与获准使用的权重，本项目不提供模型提取、下载或再分发。工作进程具有当前用户权限，独立进程用于隔离崩溃，不提供安全沙箱。

Both workers run locally on Windows x64. Select a backend explicitly in the workbench or pass `--nr-backend amd` or `--nr-backend intel`. The NVIDIA switch controls NVIDIA only. A failed experimental job never silently switches to another backend. External executables run with your permissions. Use trusted binaries, shaders and legally obtained assets only. Neither upstream's source license grants rights to the models.

| Backend | API and hardware | Limits |
| --- | --- | --- |
| [lmxxf, MIT](https://github.com/lmxxf/dlss5-on-amd-9070xt-porting/tree/6035309877105209af43a6c4f3003656bbfd45aa) | C ABI v1, D3D12 and HIP 7. RX 9070 series (gfx1201, upstream tested XT), RX 9060 series (gfx1200, upstream kernels, unverified). | Width ≤ 2560, height ≤ 1080, area ≤ 1920 × 1080. Original network, one evaluation. No external motion input or requested temporal history. |
| [Uzbekunknown, Apache-2.0](https://github.com/Uzbekunknown/dlss-nr-on-intel/tree/v0.0.8.1) | Native C image pipeline and Vulkan XMX. Arc 140V (Lunar Lake, upstream tested), B570 / B580 (upstream community reports). | Area ≤ 3840 × 2160 is a host-side cap. Start at 720p. Uses upstream live defaults and its own history, reset on the first frame. |

混合显卡下 Intel 子进程设置 `XMX_DEVICE=140V`，按设备名优先选核显。没有匹配时由 libxmx 选设备，适配器只接受 Intel 140V、B570 或 B580。140T、UHD 和名称不匹配的设备不会通过。AMD 选择首个匹配的 Radeon 9060 / 9070 适配器。上表列出上游依据，不能据此认定本应用已在目标 GPU 实机通过。实际尺寸上限还受显存、驱动和模型约束。

## 本地构建 / Build locally

在仓库根目录使用 x64 Visual Studio C++ 开发环境、Windows SDK、CMake、PowerShell 7 和系统 tar.exe。下方按需选择一个后端。归档只需下载一次，脚本离线校验 SHA256 后编译。构建时使用新的专用输出目录。请勿将游戏代理、注入器、游戏配置或其他 DLL 放入运行目录。

Use an x64 Visual Studio Developer PowerShell with MSVC, a Windows SDK, CMake, PowerShell 7 and Windows tar.exe. Run from the repository root. Use a fresh private output directory. Run only the block for your GPU after setting the shared variables. The build script verifies pinned source and release archive hashes before extraction. On the target machine install the x64 Visual C++ runtime and a current GPU driver.

```powershell
$src = "$PWD\artifacts\nr-source"
$out = "$PWD\artifacts\nr-build"
New-Item -ItemType Directory -Force $src | Out-Null
$env:DLSS5_EXPERIMENTAL_NR_DIR = "$env:LOCALAPPDATA\Dlss5VideoEnc\experimental-nr"
New-Item -ItemType Directory -Force $env:DLSS5_EXPERIMENTAL_NR_DIR | Out-Null
```

### AMD

```powershell
Invoke-WebRequest https://codeload.github.com/lmxxf/dlss5-on-amd-9070xt-porting/zip/6035309877105209af43a6c4f3003656bbfd45aa -OutFile "$src\amd.zip"
.\tools\build-experimental-nr.ps1 -Backend amd -ArchiveDirectory $src -OutputRoot $out
Copy-Item "$out\amd" $env:DLSS5_EXPERIMENTAL_NR_DIR -Recurse
```

- 编译产物包括 `amd\nr-worker.exe`、`LmxxfNrRuntime.dll`、`shaders\` 和 LICENSE。另需含 `amdhip64_7.dll` 的驱动。
- Supply the complete compatible original network assets under `amd\native-game-tiled-assets\` including the `block0-ffn.f16` or `.f32` tensors, all remaining weights and noise data. Supply the corresponding `HIP\SHA256SUMS` and architecture-specific HIP kernels under that directory. The manifest and kernel files must match. See the [upstream build recipes](https://github.com/lmxxf/dlss5-on-amd-9070xt-porting/blob/6035309877105209af43a6c4f3003656bbfd45aa/README.md). The build does not supply these assets.

### Intel

```powershell
Invoke-WebRequest https://codeload.github.com/Uzbekunknown/dlss-nr-on-intel/zip/v0.0.8.1 -OutFile "$src\intel.zip"
Invoke-WebRequest https://github.com/Uzbekunknown/dlss-nr-on-intel/releases/download/v0.0.8.1/dlss-nr-windows-0.0.8.1-x64.zip -OutFile "$src\win.zip"
.\tools\build-experimental-nr.ps1 -Backend intel -ArchiveDirectory $src -OutputRoot $out
Copy-Item "$out\intel" $env:DLSS5_EXPERIMENTAL_NR_DIR -Recurse
```

- 输出包含 `intel\nr-worker.exe`、`libxmx.dll`、SPIR-V 和上游许可文件。另需 Intel Vulkan XMX 驱动。
- Supply the compatible network A tensor file at `intel\mlxw\dlssnr-logical.safetensors`. The worker calls the [upstream image API](https://github.com/Uzbekunknown/dlss-nr-on-intel/blob/v0.0.8.1/src/gpu/test_image_c.c) directly. No proxy DLL, game, network service or Python runtime is used.

## 使用和验收 / Usage and verification

`DLSS5_EXPERIMENTAL_NR_DIR` 指向包含 `amd` 或 `intel` 子目录的根目录。上面设置的环境变量仅在当前 PowerShell 及其子进程有效。未设置时使用应用数据目录下的 `experimental-nr`，可在工作台复制实际路径。应用发布包不含这些可选组件。

```powershell
dotnet run --project src/Dlss5Demo.Cli -- .\clip.mp4 --nr-backend amd --encoder libx264 --frames 12 --output .\amd.mp4
dotnet run --project src/Dlss5Demo.App -- --autorun .\input.png .\intel.png --nr-backend intel
dotnet run --project tests/Dlss5Demo.Tests -- --experimental-nr
```

只接收 SDR 图片或偶数宽高的 SDR 视频。先软件解码，再交换同尺寸 RGBA8 帧，后续缩放、编码与音轨处理沿用 Core。透明 PNG 恢复源 alpha。不能同时使用 `--cpu 1`、`--nr 0`、NVDEC、强制 HDR、两遍编码、超分、补帧或 NVIDIA NR 专属参数。不会使用 NVIDIA 光流、CUDA 时域修正或用户的 A/B 差分。每个源一个工作进程，等待启动、单帧响应或排空超时为 120 秒。失败时清理未完成输出，取消遵循工作台已有可播放片段规则。

SDR only. The worker receives RGBA8 frames over local pipes, with one session per source. No file names or output handles are sent over the protocol. CPU transfers and synchronous GPU readback add overhead. Output, history, color handling and performance can differ from NVIDIA. The integration test uses an isolated synthetic worker to exercise transport, failure, cancellation, frame count, audio and transparency. It cannot verify inference. On each target GPU compare a still and a clip with motion and scene cuts against NR off. Verify actual image differences, color, frame order, audio sync and repeatability after cancellation before production use.
