# 变更记录

## 2026-12-20

本次修复 HDR 源转为 SDR 时高光与高饱和色彩发灰、关闭 DLSS NR 直转时因预览缩放与 FFmpeg 全量日志导致的严重降速，以及关闭 NR 直转 HDR→SDR 时 FFmpeg 报错导致 GUI 闪退的问题。

- HDR→SDR 统一使用显式色彩参数的滤镜链：按源矩阵 / 传递函数 / 原色 / 范围（PQ 或 HLG、BT.2020、limited / full，并将 FFmpeg 探测返回的 `unknown` / `unspecified` 视为缺失并回退默认值）以 BT.2408 基准 `npl=203` 线性化，经 `tonemap=mobius:desat=0:param=0.6` 与 `iec61966-2-1` 编码曲线（输出回标 BT.709）映射，避免 `tonemap=hable:desat=2` 把高光与高饱和颜色拉成灰白，同时收紧暗部并提高高光对比（`10 → 203 nit` 对比度较 `mobius:desat=0` + `bt709` 提升约 19%）。NR 关闭时输出 limited `yuv420p`，NR 开启时直接输出 full-range `rgba`，不再经过 `yuv420p → rgba` 的有损往返。
- `CreateBufferSource` 显式传入源帧的 `colorspace` 与 `range`（且解码器在 `EnsureGraph` 前先调用 `ApplyColorTags`），修复 NVDEC 解码的 `p010le` full-range（`pc`）画面在自动插入 `swscale` 转为 `zscale` 支持的平面格式时被误压为 limited（`tv`），导致黑位抬高（`16 → 25`）、对比度下降发灰的问题。
- HDR 源输出 SDR 时显式写入 BT.709 / limited 色彩标记，覆盖 RawVideoEncoder 与 VSR / RIFE GPU 封装回写路径。
- 接管 FFmpeg 日志回调并转交 `PipelineLog`，并在回调入口按 `av_log_get_level()` 过滤级别：既避免 WinExe 进程没有有效 stderr 时写 stderr 触发 UCRT 无效参数终止进程，也消除自定义回调每片输出数千行 debug/verbose 日志的开销（错误日志仍正常记录）。
- 优化无 NR 直转路径的 `PreviewScaler`，为 `SwsContext` 启用 `SWS_POINT` 与多线程（`threads=0`），修复默认单线程高质量缩放导致关闭 NR 反而慢于开启 NR 的问题。
- 验证：37 项基础回归通过；`Dlss5Demo.App` 与 `Dlss5Demo.Cli` Release 构建 0 警告 0 错误。在 RTX 5070 Ti（1920×1080 10-bit PQ HDR10 HEVC、120 帧、`hevc_nvenc`、预览开启）上，关闭 NR 直转 HDR→SDR 从 21.4 fps（5.6s）提升到 85.6 fps（1.4s，4.0×），快于开启 NR 的 65.9 fps（1.8s）；保留 HDR 直转从 15.7 fps（7.7s）提升到 144.6 fps（0.8s，9.2×）；FFmpeg 刷屏日志从 6,357 行降为 0 行；`broken.mp4` 仍正常记录 `moov atom not found` 错误且不崩溃。HDR→SDR 输出均标为 BT.709 `tv` `yuv420p`，亮度均值从过曝发白的 232.6 恢复为 129.5、平均饱和度从 6.5 恢复为 97.4（NVDEC）/ 103.0（CPU 解码）。PQ / HLG 合成片及 2× VSR 转 SDR 均通过。

## 2026-12-17

全内置自签名 MSIX 现已直接包含 NVIDIA、AMD 与 Intel 三家工作进程及全部模型，并配置 Git LFS 跟踪 `runtime/` 运行库与模型以便跨机器克隆使用。

- `runtime/` 补全固定版本 `fruc_vulkan` FFmpeg（含 EXE 与匹配共享库）、`runtime/nr_weights/` 两组非商业社区 B 权重以及 `runtime/experimental-nr/` 下的 AMD / Intel 工作进程、着色器与 269 个经 `tools/nr-original.sha256` 校验的模型和 HIP 内核。
- `ExperimentalNr` 支持按「显式环境变量 `DLSS5_EXPERIMENTAL_NR_DIR` → 用户数据目录完整模型 → 包内 / 开发仓库内置目录 `runtime/experimental-nr`」自动解析，保留外部覆盖优先级与空覆盖目录拦截语义，不再强制依赖前置脚本复制模型。
- `tools/package.ps1`、`tools/package-msix.ps1`、`tools/package-three-gpu.ps1`、`tools/verify-three-gpu.ps1` 与 `tools/test-three-gpu.ps1` 升级为默认打包并逐项校验内置三家工作进程与全部 269 个模型/内核（仍可用 `-RebuildWorkers` 重新拉取编译或 `-SkipExperimentalNr` 跳过实验后端）。
- 新增 `.gitattributes` Git LFS 规则并调整 `.gitignore`，在本地仓库跟踪 `runtime/` 二进制运行库与模型大文件，同时继续忽略 `runtime/*.log`、`runtime/*.pdb`、`runtime/Cache/`、`dist/` 与 `artifacts/`。
- 验证通过：36 项基础回归、`--experimental-nr` 合成工作进程测试、Windows PowerShell 5.1 下 `tools/package.ps1` 出包，以及 892.9 MB 全内置自签名 MSIX（`dist/ThreeGPU-1.1.4.0-AllInOne/Dlss5VideoEnc_1.1.4.0_x64.msix`）的块映射签名校验与实机解包测试（内置 Intel 模型检查、CPU/NVIDIA 转码与 A/B 预设、空覆盖目录拦截）。

## 2026-12-14

本地自签名 MSIX 现可配套准备三种 GPU 的 NR 资源，安装前即可离线验证和预置，默认转码和 NVIDIA 增强选择保持不变。

- 新增本机自用的离线资源目录和准备脚本，逐项检查 269 个文件，保护已有用户文件，支持显式安装或升级，不自动授信。
- 支持从固定版本的两份公开 HT 数据转换 Intel 逻辑网络 A，核对所有 153 段摘要和 649 个张量。修复 AMD 0.46 Windows ZIP 反斜杠路径的导入，并遵循 `DLSS5_DATA_DIR`。
- 修复工作进程退出时偶尔漏读最后一条诊断的问题，让已装全模型但缺少对应 GPU 的用户看到具体设备错误。

- 打包命令编译 AMD 和 Intel 工作进程，自签并导出公钥，核对签名、块映射、三种后端及 FFmpeg 一致性，不安装应用或信任证书。支持离线归档和独立交付目录。
- AMD 和 Intel 模型外置，支持导入已有合法数据，校验 AMD 0.46 整包及 HIP 内核和 Intel 逻辑张量结构。已签名的工作进程与用户模型目录分开。
- 修复 FFmpeg 旧下载地址失效和包内共享库版本不一致。更新固定版本和 SHA256，确保进程内加载的六个共享库与命令行工具匹配。

- 工作台在「DLSS NR → NR 后端」保存选择并检查外部组件。CLI 和 `--autorun` 通过 `--nr-backend amd|intel` 显式启用。AMD 面向 RX 9060 / 9070，Intel 优先 Arc 140V，也允许 B570 / B580。
- 实验后端通过独立进程处理 SDR 视频和图片，仅单遍软件解码。超时、异常退出或设备不匹配时报告失败，原版发布包不携带这些后端和模型。见[依赖与验证范围](experimental-nr.md)。
- 工作台默认收起左侧导航，可在同一窗口内配置编码、查看队列与对照预览，并始终处理完整视频。
- 移除工作台的「仅前 60 帧」选项，旧配置即使勾选过也不会截断输出。CLI 和 `--autorun` 仍可通过 `--frames` 显式限制源帧数。
- 调整五个设置页签的标题留白和高度，避免选中线遮住中文字符底部。
- 设置分为视频、音频、画面、增强和 DLSS NR 五页。队列与预览可拖动分隔条调整大小，日志可折叠。短视频完成后显示最终帧数与处理速度。选中已完成的队列项可对照源信息和从输出文件回读的实际编码规格。
- 工作台、CLI 和 `--autorun` 新增 H.264 与 HEVC 的 Profile、Level、HEVC Tier、关键帧间隔与 B 帧上限。旧设置保持自动，手动指定时检查格式、位深、输出尺寸和帧率的兼容性。
- 新增常用分数帧率及 25、50、120 fps，自定义等比边界、指定宽度或高度和 RTX Video 超分 Q1–Q4。
- 手动指定编码限制时，超分或 RIFE 增强结果通过主机内存送入所选编码器。保持自动则沿用原有 GPU 快速路径。
- HEVC Main 10 直转 HDR10 时，保留源视频首帧中携带的母版显示与内容亮度静态元数据。
- 修复异步探测媒体时其他写入者可能抢占待输出文件名的问题，失败或取消时仍清理未完成的文件。

## 2026-12-13

没有 RTX 的电脑现在可以直接使用 CPU 完成批量视频转码，保留可变帧率、多语言音轨和兼容字幕，RTX 工作台也改进了 NR 控制和取消收尾。

- CLI 和 `--autorun` 可用 `--cpu 1` 跳过显卡探测。未识别 RTX 或缺少 NR 宿主时，默认软件解码并用 libx265 编码。工作台和 CLI 扩展了 MXF、MTS、M2TS、MPEG、VOB 等输入格式。CLI 单文件默认在源目录安全命名。
- 关闭增强后，解码帧直接送入滤镜，保留源时间戳、像素宽高比和兼容的旋转标记，奇数尺寸补边。支持 HDR 转 BT.709 SDR、MP4/MOV 索引前置。软件两遍直转不再缓存整段 RGBA，修复 x265 统计文件冲突和 AV1 预设失效。
- 工作台和命令行支持默认、全部或指定音轨，可复制内嵌字幕。修复音频交错、采样格式、重采样和编码帧长处理，保留轨道语言和音画时差。旧设置仍复制一条首选音轨并默认关闭字幕。
- 失败后清理该项未完成的输出。CLI 可以继续处理下一项，取消返回 130。新增 `--direct` 集成回归。

- 在「NR 处理顺序」中添加、上移、下移或删除任意一遍。每遍独立设置预设、风格、强度、色调、结构、皮肤结构和自动掩码，单独维护历史。默认仍为 A 单遍，旧版第二遍设置自动加载。遍数受可用显存限制。
- CLI 与 `--autorun` 从 `--nr-pass2` 开始连续编号，支持 `--nr-pass3` 等后续遍次。源码构建需要同步更新 `dlssnr_host_v2.dll`。
- 工作台检测 NVDEC、NVENC、QSV、AMF、光流、RTX Video 超分、驱动 HDR 和补帧。按编码格式禁用不支持的硬件后端，硬件编码不可用时回退到 CPU。缺少 NR 时保留视频转码入口。
- 修复了驱动 HDR 映射后仍按 8 位编码的问题。强制 HDR 需要当前编码器支持 10 位输出。新增 `--vsr-effect` 对比 2× 和 4× 超分的像素变化，`--detect` 增加设备与功能列表。
- 取消或关窗时等待写帧线程退出，再排空编码器、按视频时长收尾音轨并写入文件尾，避免生成缺少索引的 MP4。
- 队列会标明「已取消 · 已保留片段」，可通过「打开输出目录」定位。覆盖重跑时取消会另存片段，保留上次成功的文件。最终编码尚未开始时不保留空文件。
- 每遍默认强度为 1×，滑块步长为 0.1×。旧设置中仍保存的 1–5× 强度可直接加载。
- CLI 和 `--autorun` 的 `--nr-passN-intensity` 支持 0–5×。输出增强仍为 0–2×，默认 1×。
- 在 RTX 5070 Ti 上用 512×288 合成帧验证时，A 单遍和 A→B 双遍各自的 1× 与 5× 输出像素一致。需要放大画面变化时可调节「输出增强」。

## 2026-12-12

DLSS NR 310.9.16 现在可以直接选择随包提供的 StrongB 和 RealPhoto 权重、独立设置第二遍处理，并调节最终画面的增强幅度。

- 便携 ZIP 和 MSIX 随附 StrongB-FF7R-1250 和 RealPhoto-R7-EMA500，两套社区权重均仅限非商业用途。打包时校验两份差分和原始说明、校验清单的 SHA-256，保留来源与署名，排除其他本地权重。
- 工作台按相对路径保存随包权重，移动便携目录或升级 MSIX 后仍能找到上次选中的文件。外部权重继续使用原路径。工作台、CLI 和 `--autorun` 均在内存中校验并应用 NRWD v1 文件，保留磁盘上的原始 DLL。
- 第二遍可选 A 或 B，风格、模型强度、局部参数、自动掩码和 NGX 历史独立。切镜同时重置两遍，队列开始后保持本批次配置。
- 新增 0–2×「输出增强」，在 GPU 上调整最终 NR 修正量并限制过大的增量。默认仍为 A 单遍、内置权重和 1× 输出增强。工作台的模型强度改为 0–1×，旧设置高于 1× 时按 1× 显示和使用。CLI 第一遍强度保留原有 0–5× 范围。
- 修复 310.9.16 在部分驱动上释放设备时可能卡住的问题。宿主在卸载 DLL 之前调用运行库提供的设备关闭接口，保留 3 秒清理看门狗。
- 在 RTX 5070 Ti、驱动 617.14 上验证了 StrongB 和 RealPhoto 加载、双遍顺序、取消重跑、SDR / HDR 队列一致性，以及 PQ 和 HLG 输出的音轨与色彩标记。

## 2026-12-07

本次更新修复了工作台打开输出目录时的卡顿，加快了保留精细光流和预览的 4K HDR 转码，支持重跑已结束的队列项，并将随附的 NR 运行库精简为 310.9.16。

- 「打开输出目录」通过工作台启动时准备好的后台线程，使用资源管理器打开最近一次成功结果所在的文件夹。转码结束后，点击按钮无需临时创建线程，也无需等待资源管理器完成加载。实机复测覆盖了 NGX 清理超时后打开目录、重置队列和移除输出后再次打开父目录。
- 保留 HDR 精细光流和连续历史时，下一帧光流准备可与当前帧的 NR 和历史累积重叠，两段均按源帧顺序处理。RTX 5070 Ti 上同构建 96 帧对照由串行 14.4 提升至 18.0 fps。全片 663 帧达到 18.4 fps，生成 663 对预览，视频与 AAC 音频的编码包哈希和时间戳与原工作台输出一致。
- HDR 的 RGBA16F 灰度、运动验证、切镜判定和连续历史可通过 CUDA 与 D3D12 共享缓冲执行。HDR 输入、输出与预览的通道转换使用等值查表，保留原有舍入和取样规则。
- RTX 5070 Ti / 617.14 实测同一 4K60 PQ 素材保留 NR A、`grid=1` 精细光流、连续历史与预览，96 帧由 4.3 提至 13.3 fps，解码后像素和时间戳一致。全片 663 帧达到 12.9 fps，保留 10-bit BT.2020/PQ 与 663 对预览。全片视频和 AAC 音频的编码包哈希及时间戳与原工作台输出一致。
- 工作台新增「重置已完成」，把已结束的队列项恢复为待处理，并保留上次成功生成的文件。「覆盖上次输出」默认关闭，勾选后仅在重跑成功时替换该项上次的同格式结果。
- 移除工作台的输出路径和「另存为」。结果保存到各自源文件的同目录，遇到同名文件时默认追加序号。图片转码使用实际预留的文件名，避免并发命名冲突时写错路径。
- 移除 `runtime/` 和可重建缓存中的 7 份 310.8.2.0 DLL，合计约 1.08 GiB，保留 `dist/` 的历史发行包。随附的 NR 运行库为 310.9.16，默认预设为 A。旧配置选中的 `runtime/nvngx_dlssnr.dll` 缺失且有可用运行库时，工作台回到「自动」。
- 31 项基础回归通过。工作台转码验证了重置、同目录输出、同名避让、覆盖和目标被占用时保留原结果。Windows x64 本地发布负载仅包含 310.9.16。RTX 5070 Ti 上，310.9.16 的 A 预设与 310.8.2.0 输出逐字节一致。对照进程在驱动卸载时达到超时，测试进程和临时产物已清理。
- 扩充 `AGENTS.md`，记录本项目的转码管线、设置、构建发布、测试和代码审查约定，保留原有测试产物清理条款。

## 2026-11-15

- 界面按 Fluent（FluentAvalonia）重构：`MainWindow` 改为 `FAAppWindow` + `FANavigationView` 外壳，左侧导航分「工作台 / 设置」两页并常驻（工作台持有队列、预览位图与在途管线，切页不重建）。新增 `Views/Themes/CommonStyles.axaml` 设计令牌（页边距、卡片内边距、圆角、字号、等宽字体）、`Controls/ToolPageHeader` 与 `Controls/StatusPill`；页面统一使用 `ToolCard`、`FieldLabel`、`Caption`，颜色全部走 Fluent 主题资源。工作台重新排布为「页头 → 队列 → 左参数 / 右预览 → 执行栏」，执行栏固定在页面底部，日志改为等宽不折行 + 横向滚动。
- 新增外观设置：跟随系统 / 浅色 / 深色，即时生效并写入 `settings.json` 的 `ThemeIndex`（默认深色，与历史版本一致）；三套主题用同一套样式，未新增平行配色。
- 设置页新增「DLSS NR 运行库目录」卡片（Core 新增 `NrRuntimeLocations` / `NrRuntimeMigration`）：可打开、更改（含迁移确认、字节级进度与取消）、迁移内置运行库、恢复默认。迁移逐个复制并比对 SHA-256 后才删除源文件；内容相同只保留一份，同名不同内容改名保留两份，只读目录下保留源文件并在结果中说明；取消时删除未完成副本。切换目录先校验可写并落盘再迁移，避免「文件搬走但设置仍指旧目录」的半成品状态。
- 版本发现与「自动」解析纳入用户目录：`NrRuntimeCatalog.Discover` 增加 `custom/` 前缀条目（与 `runtime/` 同布局，等值去重），`DemoPaths` 自动链插入「设置页目录 → 内置 runtime」，未配置时行为不变。迁移会改变 `runtime/` ↔ `custom/` 前缀，设置页负责把保存的 `NrRuntimeId` 重映射到新 ID，并通知工作台重拉版本列表。
- 回归：新增 3 项纯文件系统检查（用户目录发现与去重、迁移移动/去重/冲突改名、同目录拒绝），`dotnet run --project tests/Dlss5Demo.Tests -c Debug` 共 31 项通过；`dotnet build Dlss5VideoEnc.sln` 0 错误（仅 WAP 的预期 NU1503）。真实启动实测：写入 `NrRuntimeDirectory` 后日志出现 `NR 使用设置页指定的运行库目录：…`，工作台版本列表出现「用户目录（激活版）」；设置页显示自定义目录、已发现数量与大小。
- 修复主题单选错位：`IsCheckedChanged` 在旧选项被取消勾选时同样触发，原实现未判断 `IsChecked`，导致旧选项把主题改回上一个选择（选「浅色」仍是「跟随系统」、选「深色」仍是「浅色」）。现在只处理 `IsChecked == true` 的选项，并用真实单选组时序实测：light→1/Light、dark→2/Dark、system→0/系统变体。同时把「跟随系统」收归 `AppSession`（`FluentAvaloniaTheme.PreferSystemTheme="False"` + `PlatformSettings.ColorValuesChanged`），避免系统主题变化反过来覆盖用户显式选择的浅色/深色。三档实测：跟随系统=深色（当前系统）、浅色=浅色、深色=深色。
- 修复导航汉堡按钮错位：FluentAvalonia 3.0.2 的 `TogglePaneButton` 模板把 16px 图标放进 24px 宽的内容区并右移 12px，图标实际落在 24..40，既溢出 24×32 的悬停背景，也和菜单项图标列（16..32）错开。改为在 `CommonStyles.axaml` 里重写该按钮模板：悬停背景 40×32 与菜单项同起点（x=4），三线图标 16×16 居中于 x=24，与「工作台 / 设置」图标、标题栏应用图标同一条竖向轴线。实测 `:pointerover` 仍能拿到主题背景（`Transparent → #0fffffff`），收起/展开导航不依赖被替换的模板部件，深浅两套主题均正常。
- NR 版本下拉改为固定单行 + 尾部省略（`NoWrap` + `CharacterEllipsis`，完整路径仍由 ToolTip 提供），长版本名不再把下拉框撑成两三行高。
- 文档：README 的「DLSS NR 运行库与模型预设」「界面与运行库管理」两节补充设置页目录、自动解析顺序与迁移规则。

## 2026-11-14

- README 改版：参照 `little-fancy-tool-ava` 的双语版式重写 `README.md`，新增逐节对应的 `README.en.md`，首行互链；结构统一为「居中 Hero + 徽章 → 下载与安装 → 核心功能 → 功能矩阵 → 软件截图 → 技术架构 → 构建（含打包排错）→ 依赖与致谢 → 许可证 → 数据存储 → 设计与验证文档」。原有 382 行技术内容按主题重组，12 个本地文档链接全部保留；新增 `docs/img/1..4.png` 四张界面截图（取自被 Git 忽略的 `build/`，原先无法在 README 引用）。顺带修复旧版 MSIX 命令段缺失代码块起始标记的问题，并把许可证说明中的 `licenses\` 更正为实际存在的 `docs\licenses\`。
- 精简 DLSS NR 运行库：RTX 50 实测可运行面向 RTX 20/30 的社区补丁版，移除 50 系专用与 NVIDIA 原版 DLL。`runtime` 现只保留两个社区版：根目录激活位 310.8.2.0（版本串 `310.8.SF.0`，SF-v2，SHA-256 `6EB209E764F39872625DEBD6ABAF45E2BB6322F6F270F781F70C059AE30B3927`，165,830,144 字节）与 `runtime\nr\Community-Patched-310.9.16-RTX20-RTX30-RTX40-Series` 的 310.9.16.0（SHA-256 `A8A237A967469C455A84654932B513AB656FBAA1E0C44504B1E1BF0890F902B8`，276,162,560 字节）；`download\50x` 解压副本一并删除。`runtime` + `download` 净释放约 729 MiB。当时的恢复来源为 `H:\download\DLSSNR-DLL-Options.zip`（50 专用原版、310.9.16 社区版）与 `download\50.zip`（310.8.0.0 原版）；历史构建副本的后续清理见下一条。版本列表仍由目录递归发现、无版本白名单，故选择逻辑无需改动；同步更新 `DemoPaths.cs` 注释与 README 的运行库章节。历史文档中指向 `NVIDIA-Original-310.9.16-RTX50-Series-Only/...` 的复现命令已失效，已在各文档标题下标注。
- 二次清理构建产物：按 SHA-256 精确匹配删除 `dist/`、`.qa/`、`artifacts/`、`build/`、`src/**/bin`、`packaging/**/bin|obj` 中 54 份旧版 `nvngx_dlssnr.dll` 副本（310.8.0.0 NVIDIA 原版 21 份、310.8.0 社区 RTX 40/50 版 16 份、310.9.16 RTX 50 专用原版 17 份，逻辑合计约 9.93 GiB），并删除 `download\50.zip`（104 MiB），合计释放约 10.0 GiB；空目录一并清理。保留两个社区版及其 PE 证书目录修补副本共 35 份，生产代码无硬编码路径、选择逻辑不变。此后 310.8.0.0 原版与 310.8.0 社区 40/50 版不再有本地备份，如需须重新下载；50 专用原版仍可从 `H:\download\DLSSNR-DLL-Options.zip` 恢复。历史构建包不再自带可用的根目录激活位 DLL，需要时重新执行发布脚本生成。
- 修复精简运行库后的 VS MSIX 部署 `DEP1000`：旧 `build.appxrecipe` / `AppX` 布局清单仍引用已删的 `Community-Patched-310.8.0-RTX40-RTX50-Series\nvngx_dlssnr.dll`，部署阶段从 `artifacts\msix\payload` 复制该源报 `DirectoryNotFoundException (0x80070003)`。清理 WAP 的 `AppX`、`build.appxrecipe`、`obj\...\PackageLayout`、`FileListAbsolute.txt`、`*.layout.resfiles*` 与命令行旧布局 `artifacts\msix\layout` 后，用 `tools\package-msix.ps1 -SkipStage` 端到端验证：278 文件 / 594.7 MB，包内仅两个社区版 NR DLL、无旧路径；临时验证包已删除。README 的 MSIX 章节新增该排错步骤。另：精简运行库会让 MSIX 应用私有 `settings.json` 的 `NrRuntimeId` 指向失效子目录、界面显示「已缺失 · …」，本次已改为 `runtime/nvngx_dlssnr.dll` 并备份原文件。
- 新增 MSIX 发布：`packaging/Dlss5VideoEnc.Msix`（WAP 工程、清单、6 个磁贴图标）与 `tools/package-msix.ps1`（MakeAppx 命令行出包 + 可选测试证书签名）。两条路径共用 `tools/package.ps1` 的完整发布负载，注入 `Dlss5Demo.App\` 子目录并保留 `runtime\` 层级；`package.ps1` 新增 `-OutputName` / `-ReuseOutputDirectory` / `-NoZip`，默认时间戳目录 + ZIP 行为不变。
- 适配 MSIX 只读安装目录：`DemoPaths` 通过包标识检测，把 Serilog 日志、`settings.json`、原生宿主日志及 ONNX / TensorRT 缓存重定向到 `%LOCALAPPDATA%\Dlss5VideoEnc`（可由 `DLSS5_DATA_DIR` 覆盖）；ZIP / 开发运行路径保持不变。日志目录不可写不再阻断启动。
- WAP 工程在解决方案中补齐 `Build.0` 并配套 `Msix.NoDesktopBridge.targets`：VS 部署必需 `Build.0`（否则报 DEP1700 缺 `build.appxrecipe`），而检测不到 DesktopBridge targets 时由空目标接管，使 `dotnet build Dlss5VideoEnc.sln` 仍能成功（命令行会出现一条预期内的 NU1503 还原提示）。
- 修复 VS 部署时舞台命令「"powershell.exe" ... 已退出，代码为 1」：根因是 `tools/package.ps1` / `package-msix.ps1` 为 UTF-8 **无 BOM**，Windows PowerShell 5.1 按 GBK 解码产生 6 / 7 处语法错误，脚本一行都未执行（现象是 `artifacts/msix/payload` 时间戳与内容完全不变）。两脚本改为 UTF-8 with BOM；并把 `OutputRoot.TrimEnd(char[])` 换成纯字符串 `-replace '[\\/]+$', ''`，消除 5.1 的方法重载风险。用真正的 WinPS 5.1 端到端复现：退出码 0、中文警告正常、产出含 FFmpeg / 5 份许可证的完整负载。PowerShell 7 默认按 UTF-8 读无 BOM 脚本，所以此前命令行验证未暴露该问题。
- 修复 VS「未能对 … 签名 / Done Adding Additional Store」：`APPXSIP_LOG=1` 实测得到 `SignedCode::Sign returned error: 0x800700C1`，根因是 `runtime\nr\Community-SF-v2-310.8-RTX20-RTX30-Series\nvngx_dlssnr.dll` 的 PE Security Directory 指向文件末尾之外（偏移 165830144 = 文件长度、长度 10352），AppxSip 为包内 PE 生成代码完整性目录时拒绝签名。`tools/package.ps1` 新增 PE 扫描，只清除确实损坏的 8 字节证书目录项（合法签名不动、只改负载副本、`runtime\` 源文件不变），且在生成 `SHA256SUMS.txt` 前执行。
- 修复 WAP 入口负载前缀推导：原来把多个 `Filename=Dlss5VideoEnc` 项的 `TargetPath` 用 `;` 连接后传给 `GetDirectoryName`，产生含分号的垃圾前缀，导致入口工程托管负载没被移除、又注入一批 `%3B` 乱码路径，包内每个文件出现两份（536 条目 / 1.95 GB）。现在只取首个 `.exe` 项并对含分号前缀直接报错；正常包为 281 条目 / 约 1 GB。`GenerateTemporaryStoreCertificate` 改为 `false`（已显式指定指纹）。
- `tools/package-msix.ps1` 新增 `-PayloadDirectory`，测试证书选择过滤有效期与私钥，避免本机 2100 余张同 Subject 测试证书中挑到过期证书。端到端验证：修复后的负载经 MakeAppx 出包（990.8 MB），`signtool sign /fd SHA256 /sha1 …` 与 `verify /pa` 均成功（此前同一操作报 `0x800700C1`）。
- 修复 VS 部署链路：`tools/package.ps1` 的 `-ReuseOutputDirectory` 改为直接删除并重建目录（原管道 `Remove-Item` 绑定失败），移除 `Path.GetRelativePath` 以兼容 Windows PowerShell 5.1，新增 `-AllowGenericFfmpeg` 供 MSIX 本地调试；WAP 舞台默认改用系统自带 `powershell.exe`，并按显式 `MsixFfmpegDirectory` / `MsixRequireFrucVulkan` 决定是否严格校验 `fruc_vulkan`。
- NR 模型默认改为 A（旧模型），覆盖 GUI、Core、CLI/autorun 及无效值回退。旧版保存的自动档首次升级迁移为 A；B 和后续主动选择的自动档保持。配置源生成序列化回归覆盖缺字段、一次迁移、显式 Auto/B 与重复加载。
- 修复 MP4 编辑列表排除存储样本时的“解码提前结束”误报：容器帧数仅作进度估算，处理至正常 EOF 或显式帧数上限，编码和最终进度采用实际解码帧数。主机、VSR 编码、双遍和 CUDA RIFE 路径共用该规则，解码错误和零帧输入仍失败。原片登记 2100 帧、实际可播放 2099 帧，软件解码与 NVDEC 均完整输出 2099 帧。
- 增加 NR 模型预设选择与持久化：自动／A 旧模型／B 轻量模型，GUI、CLI 和 autorun 均将预设传到原生 Feature 创建及光流资源重建。310.9.16 的 A 使用旧模型，自动与 B 使用轻量模型；310.8 只有旧模型。CLI 参数为 `--nr-preset auto|a|b`。
- 回归命令：`dotnet run --project tests/Dlss5Demo.Tests -c Release -- --decode-counts [原片路径] --nr-presets runtime/nvngx_dlssnr.dll runtime/nr/NVIDIA-Original-310.9.16-RTX50-Series-Only/nvngx_dlssnr.dll`。覆盖 MP4 编辑列表、B 帧排空、两种解码器、帧数限制及 NR A/B 模型和资源重建。（第二个 DLL 已随本次精简移除，复现时请替换为现存社区版。）

## 2026-10-25

- RIFE 组合新增 NVDEC → NR/VSR 共享显存 → RIFE → NVENC，支持 NR/SR 两种顺序；VSR 独立进程只交换句柄和状态，减少中间整帧回读/上传。解码采用独立 CUDA 流；不兼容配置自动沿用主机传输，可用 `--gpu-enhancement 0` 对照。性能口径、画质差异和限制见 [RIFE 显存衔接报告](GPU_RIFE_CHAIN_2026-10-25.md)。
- 选片旁增加“打开目录”，输出路径旁增加目录按钮，支持选中已有文件及打开待生成输出的父目录；通过 Unicode Shell API 处理中文、空格、逗号等路径。
- 直接替换窗口和 EXE 图标为双色扁平播放标记，提供 SVG 源及独立栅格化的 16–256 px ICO。
- SDR NR 的灰度、运动矢量展开/验证与修正量历史迁移到 CUDA，NVOFA 继续负责光流估计，NR 通过共享显存接收运动与交还输出。RTX 5070 Ti 上同一 310.9.16 DLL 的 1080p NR 50.39→117.33 源 fps，4K NR 13.79→35.29；八组输出共 2,130 帧逐像素一致。HDR/旧宿主保留兼容路径，详见 [GPU 管线报告](GPU_TEMPORAL_2026-10-25.md)。
- 完成 310.8.0/310.9.16 交替三轮对照：独立 NR 的新版更快，原 CPU 管线中多数完整组合收益有限；版本差异与管线改进分别记录，见 [NR 版本测试](NR_VERSION_BENCHMARK_2026-10-25.md)。
- NR 版本选择器递归扫描发布目录中的 DLL，显示文件版本与路径标签；支持刷新、稳定路径保存、文件缺失提示，GUI/CLI/autorun 使用所选路径。打包脚本自动携带所有 NR 版本，并提供 ZIP 导入工具。
- 保留默认 310.8.0.0，导入 310.9.16.0 原版及社区版。RTX 5070 Ti 已验证原版短片处理及旧版→新版→旧版同进程切换；未验证其他显卡上的社区版。
- RIFE 复用帧对图像张量与上传缓存，移除兼容路径额外的像素转换推理会话，延迟分配主机帧；静帧/切镜/尾帧共享只读 NV12。GPU 与带滤镜路径可复用同尺寸网络；同尺寸输出不再触发多余缩放和主机回退。
- 14 组组合短片矩阵中，兼容路径典型提升约 6–11%；已有 GPU 直通路径基本持平。像素、音频、取消重启、双遍和真实 NR 切换通过，口径与限制见 [验证记录](PERFORMANCE_NR_VERSIONS_2026-10-25.md)。

## 2026-10-18

- 移除多余的 `runtime/fruc-ffmpeg`，统一 FFmpeg 依赖到 runtime，修复进程内 NVIDIA Vulkan 光流设备绑定并优先线性图像；保留 16 位 HDR。
- 接入 RIFE Lite/Full、模型 SHA256 校验、界面/CLI 选择与 SDR 守卫；模型直接放 runtime，不提交权重和测试产物。
- 增加 NVDEC → CUDA RIFE → NVENC 显存管线与 NR/RTX Video 组合的生成帧直编，复用单一模型会话并完善取消、音轨、尾帧和资源释放。1080p 4× RIFE Lite 83.25→116.88 输出 fps；NR+SR+RIFE 20.53→28.17，边界与画质见验证报告。
- Release、真实 GPU/光流/HDR、RIFE/组合管线、取消重启、桌面 UI 与自包含包烟测通过。修正旧烟测输出到 `.qa`，原始证据不进入 Git。
