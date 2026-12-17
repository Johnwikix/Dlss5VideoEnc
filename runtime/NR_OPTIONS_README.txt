DLSSNR DLL 可选包（310.8 系列）

本包提供三种互斥的 nvngx_dlssnr.dll。每次只选择并安装其中一种。

版本选择

- NVIDIA-Original：NVIDIA 官方原版。
- Community-RTX40-RTX50：RTX 40/50 系列社区兼容版。
- SF-v2：新增的 FP16 兼容版本，适用于 RTX 20/30 系列。
  在 RTX 20/30 系列上虽可运行，但性能较低，主要适合图片和视频场景，请合理预期实际表现。
  SF-v2 为来源压缩包的版本标识，DLL 文件版本为 310.8.SF.0。

安装或切换

1. 从系统托盘完全退出 Magpie。
2. 备份 Magpie.exe 旁当前使用的 nvngx_dlssnr.dll。
3. 从上述三个目录中选择一个，将其中的 nvngx_dlssnr.dll 复制到 Magpie.exe 旁，覆盖同名文件。
4. 保持 DLL 文件名不变，重新启动 Magpie 并启用效果组。

不要把三个目录一起复制到 Magpie，也不要尝试同时安装多个同名 DLL。
如果初始化失败或运行异常，完全退出 Magpie，恢复备份，或换用另一个选项。
本包只用于切换 DLL，不是完整的 Magpie 安装包。

文件校验

NVIDIA-Original/nvngx_dlssnr.dll
  文件版本: 310.8.0.0
  字节数: 165840496
  SHA-256: E16BCF15E16E13F527491CDF7845B2FE6521A738D8F7C9C721866A8496E1FC8E

Community-RTX40-RTX50/nvngx_dlssnr.dll
  文件版本: 310.8.0.0
  字节数: 165840496
  SHA-256: 984BEE0F775C277D5829B8FD6775D53A7B0F75396C852B3AAF06A18375F81014

SF-v2/nvngx_dlssnr.dll
  文件版本: 310.8.SF.0
  字节数: 165830144
  SHA-256: 6EB209E764F39872625DEBD6ABAF45E2BB6322F6F270F781F70C059AE30B3927

------------------------------------------------------------

DLSSNR DLL Options (310.8 series)

This package contains three mutually exclusive nvngx_dlssnr.dll choices.
Select and install only one at a time.

Choosing a version

- NVIDIA-Original: the original official NVIDIA version.
- Community-RTX40-RTX50: the community compatibility version for RTX 40/50-series GPUs.
- SF-v2: an additional FP16-compatible version for RTX 20/30-series GPUs.
  It can run on RTX 20/30-series GPUs, but performance is limited. It is mainly suited to image and video use, so keep expectations realistic.
  SF-v2 is the version label of the source archive; the DLL file version is 310.8.SF.0.

Installation or switching

1. Fully exit Magpie from the system tray.
2. Back up the nvngx_dlssnr.dll currently located beside Magpie.exe.
3. Choose one of the three directories above. Copy its nvngx_dlssnr.dll beside Magpie.exe, replacing the existing file.
4. Keep the DLL filename unchanged, restart Magpie and enable your effect group.

Do not copy all three directories into Magpie or attempt to install multiple same-name DLLs together.
If initialization fails or behavior is incorrect, fully exit Magpie and restore your backup or select another choice.
This is a DLL-switching package, not a complete Magpie installation.

File verification

NVIDIA-Original/nvngx_dlssnr.dll
  File version: 310.8.0.0
  Bytes: 165840496
  SHA-256: E16BCF15E16E13F527491CDF7845B2FE6521A738D8F7C9C721866A8496E1FC8E

Community-RTX40-RTX50/nvngx_dlssnr.dll
  File version: 310.8.0.0
  Bytes: 165840496
  SHA-256: 984BEE0F775C277D5829B8FD6775D53A7B0F75396C852B3AAF06A18375F81014

SF-v2/nvngx_dlssnr.dll
  File version: 310.8.SF.0
  Bytes: 165830144
  SHA-256: 6EB209E764F39872625DEBD6ABAF45E2BB6322F6F270F781F70C059AE30B3927
