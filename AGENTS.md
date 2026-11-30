# OpenTypeless Development Notebook

本文件是项目开发索引，记录长期架构边界、核心不变量、构建方式以及版本发布规范。开始工作前先阅读；架构、长期约束或风险认知变化时同步更新。删除过程性结论和过期实现细节，保持可快速通读。本文件纳入 Git 追踪，仅记录项目自身的公开工程约束，不得包含私人规则、凭据或本地环境信息。

## 工作约束

- 默认使用中文沟通；代码、标识符、注释、提交信息及对外发布文本使用英文或按受众要求保持专业中性。
- 修改前阅读完整相关调用链、`git status --short`、当前 diff 和目标文件；不得覆盖用户改动或做无关重构。
- 局部功能和 bugfix 优先精简、优化现有路径；除非现有边界无法承载，不得增加模块、大型状态机或与问题无关的逻辑。
- 保持 .NET 10 / C# nullable 启用状态、WinUI 3 原生控件规范与既有代码风格；编译不得引入新警告。
- 每次修改后编译验证，确认改动通过编译；替换并重启 `artifacts/OpenTypeless/OpenTypeless.exe` 供用户测试，除非用户明确要求不要启动或前台环境不允许。
- 默认以人工功能验证为主。仅在用户明确要求自动测试或无人值守验证时运行自动化测试、UI 自动化或 Windows Sandbox 验证；临时测试产物放入忽略目录并及时清理。
- 未经用户明确要求不得提交。每个已完成且验证通过的独立功能单独提交，不混入版本推进；普通功能不得修改 `Directory.Build.props` 中的 `<Version>` 或创建 Tag。
- 所有可见文字使用 `.resx` 资源键，`en-US`（默认）与 `zh-CN` 键集合及复合格式占位符必须一致，修改文案后运行 `pwsh -File ./tests/show-localization.ps1` 校验。
- 设置页沿用 Glance 的结构规范：页面标题与副标题 + 卡片外粗体分组标题 + `SettingsPageRegistry` 统一注册设置行与折叠子项；同类操作沿用一致的控件布局与语气，中英文同步。
- 新增或替换图标前核对 Fluent 官方图标码位与语义，仅使用准确传递操作含义的图标。
- 严禁在日志、异常信息或仓库中记录用户语音转写正文、按键序列、剪贴板内容、自定义提示词或 API 凭据。

## 技术栈

- Windows x64 桌面应用，.NET 10 (`net10.0-windows10.0.26100.0`)、WinUI 3（`Microsoft.WindowsAppSDK.WinUI`、`Microsoft.WindowsAppSDK.DWrite`）、Win32 原生互操作；最低 Windows 10 2004 (`10.0.19041.0`)。
- 单文件自包含发布（`PublishSingleFile=true`、`SelfContained=true`、`WindowsAppSDKSelfContained=true`、`PublishTrimmed=true`、`TrimMode=partial`），内嵌编译后的 XAML/PRI、中英文资源、WinUI 与 .NET 运行时及便携 C++ CRT。
- 数据存储：SQLite（`Microsoft.Data.Sqlite`）用于听写历史与统计，JSON 用于配置与热词，Windows 当前用户 DPAPI（`System.Security.Cryptography.ProtectedData`）保护模型服务凭据。
- 音频采集与媒体解码：`NAudio.Wasapi` 采集麦克风音频，外部便携 `ffmpeg.exe` / `ffprobe.exe` 解码音视频文件，`Downloader` 负责模型包分段下载与校验。
- 本地语音识别运行时：`src/SpeechWorker` 基于便携嵌入式 CPython，通过进程管道与主程序通信，支持四套 CapsWriter 离线识别引擎：
  - **Qwen3-ASR**（1.7B Q5_K / Q4_K 及本地导入的兼容 0.6B 权重）：ONNX 编码器（DirectML/CPU）+ GGUF 解码器（Vulkan/CPU）；文件字幕额外使用 **Qwen3-ForcedAligner-0.6B** 独立进程对齐时间戳。
  - **Fun-ASR-Nano**：ONNX 编码器 + CTC + GGUF 解码器，支持热词与时间戳。
  - **SenseVoice-Small**：ONNX + CTC，支持语言选择、文本规范化、热词与时间戳。
  - **Paraformer**：`sherpa-onnx` CPU 识别与原生时间戳，配套 CT-Transformer 标点模型。
- 远程 LLM 后处理与提示词生成：支持 **OpenAI**、**Anthropic**、**Gemini** 三种兼容协议，支持流式输出、首字延迟/吞吐统计、Token 用量累计以及思考模式自动降级。
- 开源许可证：GNU General Public License v3.0（见根目录 `LICENSE`）；第三方运行时与模型许可集中于 `licenses/` 和 `src/SpeechWorker/licenses/`。

## 架构索引

| 模块 | 职责 | 入口 |
| --- | --- | --- |
| `OpenTypeless.Core` | 配置持久化、DPAPI 凭据、历史与统计、角色路由、提示词生成、热词规则、本地化、自动更新与 LLM 协议客户端 | `src/Core/AppSettings.cs`, `RolePipeline.cs`, `ProviderClient.cs`, `PromptGenerator.cs`, `AppUpdater.cs`, `L10n.cs` |
| `OpenTypeless.Speech` | 模型目录管理与校验、分段下载、WASAPI 录音、FFmpeg 解码、识别调度、时间戳缓冲与 SRT 导出 | `src/Speech/SpeechModelStore.cs`, `ConfigurableSpeechRecognizer.cs`, `FileTranscription.cs`, `MicrophoneRecorder.cs` |
| `SpeechWorker` | 便携 Python 推理服务、四引擎适配与独立进程强制对齐 | `src/SpeechWorker/server.py`, `worker.py`, `core.py`, `subtitle_alignment.py` |
| `OpenTypeless` (App) | WinUI 3 主窗口、导航与设置注册、全局输入绑定、状态浮层、选区读取与文本投递、系统托盘 | `src/App/App.xaml.cs`, `MainWindow.xaml.cs`, `SettingsPageRegistry.cs`, `src/App/Desktop/`, `src/App/Editors/` |
| 构建与发布脚本 | 便携发布、SpeechRuntime 组装、FFmpeg 构建、含运行时的便携 Release 打包 | `scripts/build.ps1`, `scripts/release.ps1`, `scripts/build-speech-runtime.ps1`, `scripts/build-ffmpeg.sh` |

运行链路：

1. 全局输入 Hook（`NativeHotkeys`）按已配置绑定监听键鼠组合，区分左右 Ctrl/Alt/Shift，支持长按说话、点击切换与两者均可三种手势；长按判定默认 `150 ms`。
2. 录音启动时捕获前台目标窗口与控件身份（`TargetSnapshot`），显示底部被动状态浮层（`StatusOverlay`），音量指示跟随实际采集电平；`Escape` 取消当前会话。
3. 录音结束后优先按专用快捷键匹配角色，其次按最长句首触发词匹配已启用自定义角色，最后按自动润色开关决定是否进入内置润色角色；普通听写默认直接投递本地转写结果。
4. 角色仅读取提示词实际引用的上下文变量（`{{input}}`、`{{selection}}`、`{{clipboard}}`、`{{hotword}}`），单次听写最多调用一次 LLM 请求。
5. 结果就绪后核对原输入目标；焦点一致时按自动/模拟按键/剪贴板粘贴策略投递，焦点变化或异常时将结果保留在听写面板供随时复制恢复。
6. 字幕工作区通过 FFmpeg 解码队列文件，流式输出本地识别结果与时间戳；支持按文件开启识别时或识别后追加 LLM 润色，并支持单文件与批量导出 SRT/TXT。

常用入口：

- 导航与页面：`src/App/MainWindow.Navigation.cs`, `DictationView.xaml.cs`, `SubtitleView.xaml.cs`, `SettingsView.cs`, `SpeechSettingsView.cs`
- 编辑对话框：`src/App/Editors/RoleEditor.cs`, `ProviderEditor.cs`, `VocabularyEditor.cs`, `EditorControls.cs`
- 桌面交互：`src/App/Desktop/NativeHotkeys.cs`, `StatusOverlay.cs`, `LayeredOverlaySurface.cs`, `SelectionAutomation.cs`, `ClipboardPaste.cs`, `NativeInput.cs`, `NativeTray.cs`, `LoginStartup.cs`
- 本地化资源：`src/Core/Resources/{Core,Desktop,Editor,Settings,SpeechOptions}{,.zh-CN}.resx`

## 核心不变量

### 异步、状态与资源

- UI 线程不得执行模型加载、音频解码、文件哈希校验、网络请求或阻塞式 I/O。
- 状态浮层渲染首帧后再显示，并全程保持前台编辑器焦点（无激活分层窗口）；关闭或退场后不残留像素。
- 识别引擎在听写与文件字幕任务间复用；模型预加载开关与任务后释放策略独立控制，新任务开始时取消待执行的空闲释放。
- Qwen 强制对齐器必须在独立子进程中运行，默认空闲 10 秒后释放，禁止在主识别进程内卸载对齐器后再继续 DirectML 推理。
- 切换界面语言或重建视图后必须正确刷新本地化选项与已保存状态；首次启动先解析已保存语言或系统首选语言再构建界面。
- 系统会话解锁或电源恢复后必须重置按键按住状态；低级 Hook 回调必须保持极短执行时间，空闲时等待原生消息队列。

### 角色、提示词与文本投递

- 角色提示词通过独立系统消息传递规则，通过结构化用户消息传递数据；仅在提示词包含对应 `{{variable}}` 时才采集 `selection` / `clipboard` / `hotword`。
- 角色编辑器内置的提示词生成与优化功能启用协议对应的思考参数，失败时静默回退至非思考请求；元提示词明确变量会在运行时直接替换为实际正文，禁止用反引号包裹占位符，优化模式保留原结构做最小增量改动。
- 选区读取优先原生接口与 UIA，回退剪贴板复制路径时必须先备份并在读取后恢复；粘贴后策略（还原、清空、保留）须保护用户在粘贴期间新复制的内容。
- 所有本地数据、配置、统计、DPAPI 凭据、日志和模型路径均从可执行文件所在目录解析，默认位于同级 `Resources/` 目录。
- 自动更新通过 GitHub Releases API 检查 `vYYYY.MM.DD[.N]`，严格校验下载域名、文件大小与 SHA-256（优先读取 Release Asset `digest`，回退至 `SHA256SUMS.txt`），通过后台脚本等待退出后原子替换 `OpenTypeless.exe` 并在失败时回滚，全程保留同级 `Resources/` 目录。

### 依赖、配置与可移植性

- 模型权重、音视频素材、用户凭据、日志与构建产物禁止提交到 Git。
- Windows 开机启动以实际 Windows 登录计划任务为唯一事实来源。
- 窗口默认采用亚克力材质，关闭按钮默认最小化到系统托盘。

### IL 裁剪风险、补全规则与回退策略

- 发布默认启用 `PublishTrimmed=true` 与 `TrimMode=partial`（裁剪 .NET BCL 及标记为可裁剪的 SDK 程序集，保留项目自身与未标注的第三方程序集），同时显式保持 `BuiltInComInteropSupport=true`（供 `NAudio.Wasapi`、`LoginStartup`、UIA 与 CoreAudio COM 互操作使用）和 `JsonSerializerIsReflectionEnabledByDefault=true`。
- 已知必须保留的裁剪根：
  - `src/App/OpenTypeless.csproj` 中通过 `<TrimmerRootAssembly>` 保留 `Microsoft.WinUI`、`WinRT.Runtime`、`Microsoft.InteractiveExperiences.Projection`，避免 WinUI 3 XAML 解析期抛出 `COMException 0x80004005`。
  - `src/App/TrimmerRoots.xml` 通过 `<TrimmerRootDescriptor>` 完整保留 `System.Runtime.InteropServices.ComTypes.*` 全部方法，防止 COM 虚表槽位被裁剪移位导致 `LoginStartup` 等 `dynamic`/COM 调用触发 `0xc0000005` 访问冲突。
- 后续新增 NuGet 依赖、反射调用、COM/WinRT 互操作、`dynamic`、XAML `MarkupExtension` 或新的序列化类型时：
  - 先检查 `dotnet publish` 输出的 `IL2xxx` / `IL3xxx` 裁剪警告；
  - 若运行期出现 `MissingMethodException`、`TypeLoadException`、`NotSupportedException`、`COMException 0x80004005` 或 COM 访问冲突，优先在 `src/App/TrimmerRoots.xml` 精确添加 `<type fullname="..." preserve="all" />`，或在 `src/App/OpenTypeless.csproj` 追加 `<TrimmerRootAssembly>`；
  - **发布前强制沙盒回归**：凡涉及依赖升级、发布配置、COM/WinRT 调用、序列化或新增页面/弹窗的改动，发版前使用 `windows-sandbox-automation` 将新发布的单文件 `OpenTypeless.exe` 推送至 Windows Sandbox，遍历全部主页面、设置页（验证录音设备列表与开机启动开关正常就绪）及编辑弹窗，并确认 `Resources/Config/diagnostics.log` 零错误记录。
- **极端情况快速回退**：若出现难以定位的裁剪兼容性故障需要紧急止损，将 `src/App/OpenTypeless.csproj` 中的 `<PublishTrimmed>true</PublishTrimmed>` 改回 `false` 即可无损恢复为未裁剪自包含发布（无需改动业务代码，保留或移除 `TrimmerRoot*` 项均无副作用）。

## 构建、调试与验证

常用命令：

```powershell
# 完整便携构建（含可执行文件、SpeechRuntime、FFmpeg、默认模型与许可）并启动
pwsh -File ./scripts/build.ps1

# 仅编译单文件 Release x64 可执行文件（不重新组装 Resources）
dotnet publish src/App/OpenTypeless.csproj -c Release -r win-x64 --disable-build-servers -p:Platform=x64 -p:PublishProfile=win-x64

# 校验中英文资源键与格式参数一致性
pwsh -File ./tests/show-localization.ps1

# 生成含 SpeechRuntime、FFmpeg 与 Licenses（不含 Models 与 Config）的版本发布包及 SHA256SUMS.txt
pwsh -File ./scripts/release.ps1 -ExpectedTag vYYYY.MM.DD
```

- 构建临时目录位于 `artifacts/.build`，本地完整运行目录位于 `artifacts/OpenTypeless`，正式发布产物位于 `artifacts/release`。
- 诊断日志位于 `artifacts/OpenTypeless/Resources/Config`（按大小轮转），严禁写入敏感输入内容。

高风险修改的最小回归范围：

- 全局绑定：单键、组合键、鼠标侧键、左右修饰键区分、三种交互模式、冲突检测以及解锁/唤醒后的按键状态重置。
- 听写与投递：状态浮层首帧与焦点保持、原生控件与 Chromium/Electron 编辑器投递、焦点切换后的结果恢复、剪贴板还原保护。
- 角色与 LLM：专用快捷键/句首触发词/自动润色路由、三协议（OpenAI/Anthropic/Gemini）流式输出与用量统计、提示词生成与优化（含思考回退）。
- 本地识别与字幕：四引擎听写与时间戳、独立对齐器释放、多文件队列失败隔离、识别后追加 LLM 润色、SRT/TXT 导出。

## Git 与 Release

日常开发：

1. 开始前确认工作区和相关调用链；完成后执行 `git diff --check` 与资源键校验。
2. 一个验证完成的功能对应一个 `feat:`/`fix:`/`refactor:`/`build:`/`docs:`/`chore:` 等提交；用户未要求时不提交。
3. UI 资源、本地化键与文档必须在对应功能提交中同步完成，不拖到发布阶段。

正式发布：

1. 仅在用户明确要求时推进。版本采用日期格式 `YYYY.MM.DD[.N]`，同步更新 `Directory.Build.props` 中的 `<Version>`、`CHANGELOG.md` 和 `.github/release-notes/vVERSION.md`，单独提交 `chore(release): VERSION`。
2. Release note 只写本版本用户可感知变更；不堆砌通用模板章节。
3. Tag 前运行 `pwsh -File ./scripts/release.ps1 -ExpectedTag vVERSION`，确认工作区干净、版本与 Tag 一致、资源校验通过，并生成含 `OpenTypeless.exe`、`LICENSE` 及 `Resources/{SpeechRuntime,FFmpeg,Licenses}`（不含 `Models` 与 `Config`）的便携发行包与 `SHA256SUMS.txt`。
4. 推送 `main`，在 Release 提交上创建 annotated Tag `vVERSION` 并推送。Tag 不移动、不复用，发布失败后使用新修订版本 `YYYY.MM.DD.N`。
5. 通过 `gh release create` 发布 GitHub Release 并上传 `artifacts/release/` 中的版本资产与 `SHA256SUMS.txt`，公开前核对标题、正文、Tag、资产列表与哈希摘要。
6. 发布后确认 Release URL、Tag 指向、`main` 同步与本地工作区干净。
