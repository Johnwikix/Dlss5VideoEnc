# 实验性 NR / Experimental NR

## 一键自签名 MSIX / Local signed MSIX

从仓库根目录运行 `pwsh -File .\tools\package-three-gpu.ps1`。默认直接打包仓库 `runtime\` 中已随库（Git LFS）携带的 NVIDIA、AMD 和 Intel 工作进程、全部模型与定制 FFmpeg，输出单文件自用全内置 MSIX 和公钥 CER 到 `dist\ThreeGPU-版本-时间\`。如需重新从上游归档编译 AMD / Intel 工作进程与下载 FFmpeg，可追加 `-RebuildWorkers`（需要 Visual Studio C++ x64、CMake、PowerShell 7.4+ 等）。仅供本地私有自用，不要重新分发。

The default package bundles the NVIDIA runtime, the two non-commercial B deltas, AND both AMD and Intel workers with their verified models/HIP modules directly inside `runtime\experimental-nr`. No separate `prepare-three-gpu.ps1` or model import step is required before running on supported NVIDIA, AMD (RX 9060/9070), or Intel (Arc 140V/B570/B580) hardware. You can still override external models at runtime via `DLSS5_EXPERIMENTAL_NR_DIR`. Each invocation creates a new code-signing certificate; only its public CER is retained.

### 安装前 / Before installation

在交付目录执行下列验证命令（默认校验 CMS 签名、块映射、三种后端、269 个内置 AMD/Intel 模型与 HIP 内核以及 FFmpeg）。请先通过可信渠道核对公钥证书指纹及包的 SHA256。仅在决定信任自签证书后，由管理员将对应 CER 手工导入本地计算机的「受信任人」存储区，再双击 MSIX 或 `Add-AppxPackage` 安装。无需导入根证书。安装前核对已安装的同名应用和版本，避免意外更新。参考 [Microsoft 说明](https://learn.microsoft.com/windows/msix/package/create-certificate-package-signing)。

```powershell
.\verify-three-gpu.ps1 -Package .\Dlss5VideoEnc_1.1.4.0_x64.msix
```

Check the CER fingerprint and package SHA256 independently before deciding whether to trust it. Installation requires the matching public certificate in Local Machine → Trusted People. No trust changes are made automatically.

### 外置或重建模型 / External override or worker rebuild

如需重新从上游构建工作进程并导入本地归档，可运行 `pwsh -File .\tools\package-three-gpu.ps1 -RebuildWorkers`（配合 `-AmdAssets` / `-IntelAssets` / `-FetchIntelHt`）。若已设置 `DLSS5_EXPERIMENTAL_NR_DIR`，运行时将严格使用该外部目录中的模型，不再静默回退到包内模型。

For local use only, subject to the applicable terms. Public availability does not grant redistribution rights. The `-RebuildWorkers` flow uses the author's [AMD 0.46 Magpie download](https://gofile.io/d/Iyyz2tLc) and two public HT files. Python 3.11+ and NumPy (tested with 1.26.4) are required only during conversion. The worker does not load Python.

```powershell
pwsh -File .\tools\package-three-gpu.ps1 -RebuildWorkers -Version 1.1.4.0 -LocalAssets -AmdAssets 'D:\NR\Magpie-DLSS5-AMD-0.46.zip' -FetchIntelHt
```

在生成的目录内运行下列命令。第一行检查包、CER 和 269 个外置文件并预置到当前用户目录。可以重复执行。只想校验交付目录时加 `-VerifyOnly`。仅在独立核对指纹并按上节手工授信后执行第二行。已安装较旧同发布者版本时将升级，版本相同则保留。脚本不授信、不降级、不覆盖已有的不同资源。

```powershell
pwsh -File .\prepare-three-gpu.ps1
pwsh -File .\prepare-three-gpu.ps1 -Install
```

Run the first command before installation or use `-VerifyOnly` to check the folder without writing data. Only use the second command if you have independently verified and trusted the CER and want to install or upgrade. Existing mismatched files cause a failure. Signed workers load assets from `DLSS5_EXPERIMENTAL_NR_DIR`, then `DLSS5_DATA_DIR\experimental-nr`, then `%LOCALAPPDATA%\Dlss5VideoEnc\experimental-nr` in order of precedence. Set any overrides consistently in both processes. The script checks for conflicting files under the installed package's `LocalCache\Local\Dlss5VideoEnc\experimental-nr` before staging to the default path. The app reads the existing local files through the MSIX merged view. It never writes into the installation.

**Intel 公开来源和复验**　`-FetchIntelHt` 下载 [bdsqlsz 的 HT 网络](https://huggingface.co/bdsqlsz/DLSSNR3.19.16.0/tree/c305bfc0db1bb94bcc8e25b074904b5158d7cbd8/weight_ht)和 [alpindale 公开的独立清单](https://huggingface.co/alpindale/open-dlss5-nr/tree/7d70b9ec8b48ea09ea6c2717ab025b1279d0c985)。离线时以 `-IntelAssets 'D:\NR\ht'` 替换该参数，目录中放前者的 `weight_ht/model.safetensors` 和后者的 `dlss5nr.safetensors`，两个文件直接并排。也可向导入脚本传相同参数。不要使用 CC 网络。AMD 由作者提供的 ZIP 只提取所需数据与 80 个已知内核，不执行其游戏程序。

The converter reads both pinned safetensors without running downloaded code. It checks the input file hashes, reconstructs 153 packed records and matches each SHA256 against the independent HT manifest. It writes 649 logical A tensors following [MLX-DLSS](https://github.com/iamwavecut/MLX-DLSS) and checks the deterministic output digest `7eedc9ab5442f1e82bf6971d493bffaf8ca74760b31c5c1fe0fd01dc2c24ef3f`. The header differs from other exporters. The Intel native loader checks the topology. These checks do not test image quality or device compatibility. The local offline receipt targets this exact exporter, AMD Original and both HIP architectures. For other authorized layouts use the general importer below.

### 导入本地资源 / Import local assets

安装后在交付目录使用 PowerShell 7.4+ 运行。只导入实际拥有且获准使用的资源，可单独指定一种。设置 `-AssetDirectory` 时指向工作台显示的 amd 或 intel 目录的父目录，默认 `%LOCALAPPDATA%\Dlss5VideoEnc\experimental-nr`。同名目标已存在时不会覆盖。对于已经准备好的目录，可省略来源参数并传 `-RequireModels` 检查两家。工作台选择后端后点击「重新检查组件」。安装目录只读，切勿向其中复制模型。

```powershell
.\import-nr-assets.ps1 -AmdAssets 'D:\NR\DLSS5-AMD' -IntelAssets 'D:\NR\work\mlxw\dlssnr-logical.safetensors'
.\import-nr-assets.ps1 -RequireModels
```

For one command including local import, pass the same `-AmdAssets`, `-IntelAssets` and `-RequireModels` to `tools/package-three-gpu.ps1`. For offline archives, pass `-Offline -ArchiveDirectory D:\NR\archives` containing amd.zip, intel.zip, win.zip and ffmpeg.zip, the [pinned BtbN shared build](https://github.com/BtbN/FFmpeg-Builds/releases/tag/autobuild-2026-12-14-12-45) named ffmpeg-N-129980-g60a52807d7-win64-gpl-shared.zip. All archives are SHA256 checked. .NET packages must already be available.

- **AMD** 支持 [0.46 正式版本](https://github.com/lmxxf/dlss5-on-amd-9070xt-porting/tree/6035309877105209af43a6c4f3003656bbfd45aa/Development/releases/0.46) 的 Magpie、OptiScaler 或 REFramework 本地 ZIP，按上游整包 SHA256 匹配，仅导入 Original 数据及内核。也可提供解压的 `native-game-tiled-assets` 或其父目录。检查 187 个 Original 文件、非空和元素宽度，按 [官方内核清单](https://github.com/lmxxf/dlss5-on-amd-9070xt-porting/blob/6035309877105209af43a6c4f3003656bbfd45aa/Development/releases/0.46/HIP-SHA256SUMS) 验证每种已提供架构的 40 个内核。松散目录没有原始 ZIP 的完整性证明。
- **Intel** 需要[上游工作目录](https://github.com/Uzbekunknown/dlss-nr-on-intel/blob/v0.0.8.1/docs/RELEASE-QUICKSTART.md)中已经合法准备好的网络 A 逻辑张量文件，原生解析器检查格式、649 个张量和 A 拓扑。不能用 NVIDIA DLL、网络 B、packed 文件或 AMD 分块文件改名代替。数据校验不会验证硬件兼容性，也不能验证模型来源授权。
- **NVIDIA** 系统保留原有 NR 版本及独立 A/B 预设。两组 B 差分仅限非商业用途，不能用作独立模型。



工作台进入 **DLSS NR → NR 后端**。选择 AMD 或 Intel 后即启用并保存。切回 NVIDIA 恢复原有 NR 开关和增强配置。随包和仓库 `runtime\experimental-nr` 已直接内置工作进程和模型；设置 `DLSS5_EXPERIMENTAL_NR_DIR` 或在数据目录 `experimental-nr` 放入完整资产时可覆盖默认模型。按钮「重新检查组件」检查文件存在性。首次运行才会验证设备、驱动、模型和图形接口。自动选择和旧设置不会启用社区后端。工作进程具有当前用户权限，独立进程用于隔离崩溃，不提供安全沙箱。

Both workers run locally on Windows x64. Select a backend explicitly in the workbench or pass `--nr-backend amd` or `--nr-backend intel`. The NVIDIA switch controls NVIDIA only. A failed experimental job never silently switches to another backend. External executables run with your permissions. Use trusted binaries, shaders and legally obtained assets only. Neither upstream's source license grants rights to the models.

| Backend | API and hardware | Limits |
| --- | --- | --- |
| [lmxxf, MIT](https://github.com/lmxxf/dlss5-on-amd-9070xt-porting/tree/6035309877105209af43a6c4f3003656bbfd45aa) | C ABI v1, D3D12 and HIP 7. RX 9070 series (gfx1201, upstream tested XT), RX 9060 series (gfx1200, upstream kernels, unverified). | Width ≤ 2560, height ≤ 1080, area ≤ 1920 × 1080. Original network, one evaluation. No external motion input or requested temporal history. |
| [Uzbekunknown, Apache-2.0](https://github.com/Uzbekunknown/dlss-nr-on-intel/tree/v0.0.8.1) | Native C image pipeline and Vulkan XMX. Arc 140V (Lunar Lake, upstream tested), B570 / B580 (upstream community reports). | Area ≤ 3840 × 2160 is a host-side cap. Start at 720p. Uses upstream live defaults and its own history, reset on the first frame. |

混合显卡下 Intel 子进程设置 `XMX_DEVICE=140V`，按设备名优先选核显。没有匹配时由 libxmx 选设备，适配器只接受 Intel 140V、B570 或 B580。140T、UHD 和名称不匹配的设备不会通过。AMD 选择首个匹配的 Radeon 9060 / 9070 适配器。上表列出上游依据，不能据此认定本应用已在目标 GPU 实机通过。实际尺寸上限还受显存、驱动和模型约束。

## 本地构建 / Build locally

在仓库根目录使用 x64 Visual Studio C++ 开发环境、Windows SDK、CMake、PowerShell 7 和系统 tar.exe。下方按需选择一个后端。归档只需下载一次，脚本离线校验 SHA256 后编译。构建时使用新的专用输出目录。请勿将游戏代理、注入器、游戏配置或其他 DLL 放入运行目录。

For standalone workers, use an x64 Visual Studio Developer PowerShell with MSVC, a Windows SDK, CMake, PowerShell 7 and Windows tar.exe. Run from the repository root. Use a fresh private output directory. Run only the block for your GPU after setting the shared variables. The build script verifies pinned source and release archive hashes before extraction. On the target machine install the x64 Visual C++ runtime and a current GPU driver.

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

`DLSS5_EXPERIMENTAL_NR_DIR` 可选指向外部包含 `amd` 或 `intel` 子目录的根目录（设为空目录时不会回退到内置模型）。未设置时优先使用应用数据目录下已完整准备的 `experimental-nr`，否则自动使用随程序内置的 `runtime\experimental-nr`。

```powershell
dotnet run --project src/Dlss5Demo.Cli -- .\clip.mp4 --nr-backend amd --encoder libx264 --frames 12 --output .\amd.mp4
dotnet run --project src/Dlss5Demo.App -- --autorun .\input.png .\intel.png --nr-backend intel
dotnet run --project tests/Dlss5Demo.Tests -- --experimental-nr
pwsh -File .\tools\test-three-gpu.ps1 -Package 'dist\ThreeGPU-1.1.4.0-AllInOne\Dlss5VideoEnc_1.1.4.0_x64.msix' -Nvidia
```

最后一条在 NVIDIA 测试机上检查全内置 MSIX，覆盖内置 Intel 模型校验、A/B 转码、补帧，以及内置 AMD/Intel 模型在非对应显卡上的设备提示和 `DLSS5_EXPERIMENTAL_NR_DIR` 空目录拦截。AMD 或 Intel 测试机可去掉 `-Nvidia` 并传入 `-TestDevice amd` 或 `-TestDevice intel`，此时指定设备必须完成实际视频处理。Use `-TestDevice` to require real processing on the selected device. A skipped device is not a successful inference test.

只接收 SDR 图片或偶数宽高的 SDR 视频。先软件解码，再交换同尺寸 RGBA8 帧，后续缩放、编码与音轨处理沿用 Core。透明 PNG 恢复源 alpha。不能同时使用 `--cpu 1`、`--nr 0`、NVDEC、强制 HDR、两遍编码、超分、补帧或 NVIDIA NR 专属参数。不会使用 NVIDIA 光流、CUDA 时域修正或用户的 A/B 差分。每个源一个工作进程，等待启动、单帧响应或排空超时为 120 秒。失败时清理未完成输出，取消遵循工作台已有可播放片段规则。

SDR only. The worker receives RGBA8 frames over local pipes, with one session per source. No file names or output handles are sent over the protocol. CPU transfers and synchronous GPU readback add overhead. Output, history, color handling and performance can differ from NVIDIA. The integration test uses an isolated synthetic worker to exercise transport, failure, cancellation, frame count, audio and transparency. It cannot verify inference. On each target GPU compare a still and a clip with motion and scene cuts against NR off. Verify actual image differences, color, frame order, audio sync and repeatability after cancellation before production use.
