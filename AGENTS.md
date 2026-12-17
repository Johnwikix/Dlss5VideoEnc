# 项目约定

DLSS5 Video Enc（`Dlss5VideoEnc.sln`）是 Windows 视频转码与图片增强应用，使用 Avalonia、FluentAvalonia 和 .NET 10，发布目标为 `win-x64`。工作台和 CLI 共用 Core 的进程内 FFmpeg 管线，按所选配置启用 DLSS NR、RTX Video 超分、HDR 和补帧。

## 项目结构

- `src/Dlss5Demo.App` 包含 Avalonia 工作台、设置页和 `--autorun` 入口。`src/Dlss5Demo.Cli` 提供命令行入口。解码、增强、编码、封装和运行库解析共用 `src/Dlss5Demo.Core`，避免在各入口重复实现。
- `native/nr_host` 和 `native/vsr_host` 包含原生宿主。`runtime/` 存放本地运行库、FFmpeg 共享库、NVIDIA/AMD/Intel NR 模型与 RIFE 模型，在私有仓库中通过 Git LFS 跟踪（`runtime/*.log`、`runtime/*.pdb` 和 `runtime/Cache/` 仍忽略）；拉取或更新环境可执行 `git lfs pull` 或按 [README](README.md) 准备。
- `tests/Dlss5Demo.Tests` 是可直接运行的回归与集成测试入口。`tools/package.ps1` 构建自包含的发布负载，`tools/package-msix.ps1` 和 VS 的 WAP 工程复用该负载生成 MSIX。

## 转码管线与资源生命周期

- `DlssVideoPipeline.PipelineGate` 覆盖处理和清理。NGX 宿主是进程级单例，下一项开始前应等上一项退出并完成宿主、解码器和编码器回收。取消请求与任务结束是两个状态，关闭窗口和重跑时都要处理在途工作。
- `BoundedFramePipeline` 按帧序交接有限数量的缓冲区，编码阶段用完后才能归还。改动 CUDA、NVDEC、VSR 或补帧路径时，核对 GPU/CPU 缓冲区所有权和同步点，保留适用的回退路径。帧循环复用缓冲区，避免逐帧分配大对象、同步读回或向 UI 线程逐帧投递任务。
- 调整解码、补帧、HDR 或封装时，验证正常 EOF 和帧数上限、时间戳、音轨、像素格式与 HDR 色彩元数据。补帧后的输出帧数与进度统计的源帧数分别核对。保留首帧初始化与处理中途错误各自的既有行为。
- 工作台批次开始时快照转码选项，队列项只记录最近一次成功发布的结果。输出默认写在源文件同目录，沿用 `OutputFileNames` 的冲突处理。启用覆盖时先写同卷临时文件，成功后再替换该项上次的同格式结果。失败、取消和重置后仍能在资源管理器中打开已有结果所在的文件夹。

## 设置与界面

- 共享设置由 `AppSession` 持有，`AppSettingsStore` 使用 `AppSettingsContext` 源生成序列化。新增工作台设置时同步默认值和 `WorkbenchView` 的 `ApplySettings`、`CaptureInto`。修改持久化字段或枚举索引时验证旧 `settings.json` 的加载和迁移。
- NR 版本按路径 ID 持久化。调整运行库布局、发现或迁移时，一并核对 `DemoPaths`、`NrRuntimeCatalog` 和 `NrRuntimeMigration` 所涉及的入口，保留显式选择和用户目录的语义。NR 运行库版本与 A/B 模型预设分别处理。
- 工作台和设置页常驻，切页应保留队列、预览与在途任务。绑定集合、控件状态与预览画面在 Avalonia UI 线程更新，后台处理通过现有进度与预览缓冲区交接。
- 沿用 `Views/Themes/CommonStyles.axaml` 与现有 Fluent 控件。新增控件核对浅色、深色和跟随系统主题，以及最小窗口尺寸下的截断、键盘焦点和禁用状态。面向用户的行为或构建说明有变化时，同步相关中文、英文 README。

## 构建、发布与验证

- 常规回归入口是 `tests/Dlss5Demo.Tests`，无参数运行基础检查。按改动选择 `--detect`、`--gpu`、`--decode-counts`、`--pipeline` 等集成入口，参数以测试程序和 [README](README.md) 为准。构建验证可用 `dotnet build` 的 `--artifacts-path` 将输出和中间文件放进本次验证目录。
- 优先用合成媒体、小样本、CLI、`--autorun` 和离屏检查复现。涉及工作台交互、显示观感或播放兼容性时，按任务增加对应的实机检查。报告中写明验证入口、素材和实际覆盖的路径。性能数据注明显卡、驱动、输入规格和计时边界。
- 修改打包、运行库布局或原生依赖时，用 `tools/package.ps1` 的 `-OutputRoot` 在独立目录验证 Release 发布负载，并核对 DLL、模型、FFmpeg 与许可证。正式发布使用含 `fruc_vulkan` 的匹配 FFmpeg 构建。MSIX 组包和签名由 `tools/package-msix.ps1` 或带 DesktopBridge 的 VS MSBuild 验证，普通 `dotnet build` 只覆盖命令行可构建的项目。
- MSIX 安装目录为只读。设置、日志、缓存等可写数据沿用 `DemoPaths`，验证时可用 `DLSS5_DATA_DIR` 隔离数据，`DLSS5_RUNTIME_DIR` 指向所需运行库。测试构建和执行各入口时检查工作目录与临时目录，避免测试输出落到用户媒体、设置或现有发布目录。

## 测试脚本与产物

- 临时脚本、探针工程、回读画面、临时报告和发布验证产物放在 `artifacts/` 的本次验证目录，不加入 Git。正式工程、受版本控制的测试和发布脚本使用可复现的依赖，避免引用临时目录里的文件。

## 测试产物清理

- 在已忽略的 `artifacts/` 下为每次测试、诊断或发布验证使用独立临时目录，集中存放构建输出、中间文件、测试发布包、临时数据、日志、跟踪文件和转储。重跑时清理已被替代的产物，多轮验证期间只保留仍需比对的产物。
- 开始新一轮验证前，检查 `artifacts/` 是否有前几轮中断或失败留下的临时目录。确认属于已结束的测试、已无占用且无留存需求后，删除这些目录，避免磁盘占用跨轮次持续增长。
- 记录验证结果并提取需要留存的证据后，结束本次启动的测试进程，在任务结束前清理本次生成的可重建产物及对应临时目录。测试失败或取消时也要清理。
- 清理前确认路径、归属和占用情况。保留测试源码、用户数据、正式发行包、用于常规部署的 `artifacts/msix/payload` 以及已引用或约定留存的证据，并注明需保留或仍被占用的产物路径。

## 功能变更记录

- 新功能、行为或默认值变更，以及面向用户的修复，记在 `docs/changelogs.md` 顶部对应日期。日期标题后先用一句话概括本轮主要变化及其对用户的影响，再用列表记录细节。必要时补充兼容性和验证结果。纯文档、注释和格式调整可省略。

## 默认代码质量与审查标准

- 沿真实入口检查正确性和兼容性，按改动覆盖空态、失败、取消、重试和并发。明确状态来源、资源所有权和清理责任。清理应可重复执行，保留最早的有效错误。
- 按职责拆分代码，复用既有入口与实现。优先修复可测的热点和卡顿，评估分配、显存占用、GPU/CPU 拷贝和 UI 阻塞。性能结论以测量为依据。
- 审查按严重性列出有明确代码位置、触发条件和影响的问题，说明已执行的验证和未覆盖的范围。仅请求审查时交付审查结果，代码修改按当次任务范围执行。
