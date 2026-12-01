# LocalTypeless Development Notebook

本文件是项目开发索引，记录长期架构边界、核心不变量、构建方式以及版本发布规范。开始工作前先阅读；架构、长期约束或风险认知变化时同步更新。删除过程性结论和过期实现细节，保持可快速通读。本文件纳入 Git 追踪，仅记录项目自身的公开工程约束，不得包含私人规则、凭据或本地环境信息。

## 工作约束

- 默认使用中文沟通；代码、标识符、注释、提交信息及对外发布文本使用英文或按受众要求保持专业中性。
- 修改前阅读完整相关调用链、`git status --short`、当前 diff 和目标文件；不得覆盖用户改动或做无关重构。
- 局部功能和 bugfix 优先精简、优化现有路径；除非现有边界无法承载，不得增加模块、大型状态机或与问题无关的逻辑。
- 保持 .NET 10 / C# nullable 启用状态、WinUI 3 原生控件规范与既有代码风格；编译不得引入新警告。
- 每次修改后编译验证，确认改动通过编译；替换并重启 `artifacts/LocalTypeless/LocalTypeless.exe` 供用户测试，除非用户明确要求不要启动或前台环境不允许。
- 默认以人工功能验证为主。仅在用户明确要求自动测试或无人值守验证时运行自动化测试、UI 自动化或 Windows Sandbox 验证；临时测试产物放入忽略目录并及时清理。
- 未经用户明确要求不得提交。每个已完成且验证通过的独立功能单独提交，不混入版本推进；普通功能不得修改 `Directory.Build.props` 中的 `<Version>` 或创建 Tag。
- 所有可见文字使用 `.resx` 资源键，`en-US`（默认）与 `zh-CN` 键集合及复合格式占位符必须一致，修改文案后运行 `pwsh -File ./tests/show-localization.ps1` 校验。
- UI 文案必须简短克制，只写用户关心的核心用途或操作结果；禁止使用“A、B、C 与 D”式列功能排比句，禁止在界面中堆砌内部实现细节（如回退机制、环境变量 `PATH`、存储路径、协议/代理实现方式等）或冗余废话。
- 设置页沿用 Glance 的结构规范：页面标题与副标题 + 卡片外粗体分组标题 + `SettingsPageRegistry` 统一注册设置行与折叠子项；同类操作沿用一致的控件布局与语气，中英文同步。
- 新增或替换图标前核对 Fluent 官方图标码位与语义，仅使用准确传递操作含义的图标。
- 严禁在日志、异常信息或仓库中记录用户语音转写正文、按键序列、剪贴板内容、自定义提示词或 API 凭据。

## 技术栈

- Windows x64 桌面应用，.NET 10 (`net10.0-windows10.0.26100.0`)、WinUI 3（`Microsoft.WindowsAppSDK.WinUI`、`Microsoft.WindowsAppSDK.DWrite`）、Win32 原生互操作；最低 Windows 10 2004 (`10.0.19041.0`)。
- 安装根目录的 **`LocalTypeless.exe`** 是原生启动器（`asInvoker`），将启动参数传给 `Bin/LocalTypeless.exe`。应用、各宿主和随包分发的运行时与界面资源都在 `Bin/`（`PublishSingleFile=false`、`SelfContained=true`、`WindowsAppSDKSelfContained=true`）：
  - **`Bin/LocalTypeless.exe`**：WinUI 3 主进程、系统托盘、状态浮层、录音采集、LLM 后处理以及子进程监督保活。
  - **`Bin/LocalTypeless.InputHost.exe`**（自提权 `runas`，用户拒绝 UAC 时以普通权限继续服务）：独立全局键鼠 Hook 进程，经按用户与会话隔离的命名管道与主进程通信，支持 500 ms 双向心跳保活，断连或父进程退出时立即卸载 Hook 并退出。
  - **`Bin/LocalTypeless.SpeechHost.exe`**：独立原生语音识别与强制对齐宿主，采用二进制 `float32` PCM 帧管道通信。
  - **`Bin/LocalTypeless.LlamaHost.exe`**（纯 C++）：独立 GGUF Vulkan/CPU 解码与对齐宿主，隔离 Vulkan 与 DirectML / .NET 进程上下文，经二进制管道由 `SpeechHost` 调用。
- 数据存储：SQLite（`Microsoft.Data.Sqlite`）用于听写历史与统计，JSON 用于配置与热词，Windows 当前用户 DPAPI（`System.Security.Cryptography.ProtectedData`）保护模型服务凭据。`Resources/` 目录不随发行包分发，仅在运行期存放用户下载的 `Models/` 与自动生成的 `Config/` 和日志。
- 音频采集与媒体解码：`NAudio.Wasapi` 采集麦克风音频，FFmpeg 纳入 `Resources/FFmpeg/` 独立管理（不随发行包携带，可从官方 Windows 构建源一键下载或复用系统 `PATH`），`Downloader` 负责模型包分段下载与校验。
- 全原生本地语音识别运行时：通过 C# P/Invoke 调用 `Bin/` 中的原生 DLL（`onnxruntime.dll`、`DirectML.dll`、`llama.dll`、`ggml*.dll`、`sherpa-onnx-c-api.dll`），支持四套离线识别引擎：
  - **Qwen3-ASR**（1.7B Q5_K / Q4_K 及本地导入的兼容 0.6B 权重）：ONNX 编码器（DirectML/CPU）+ GGUF 解码器（Vulkan/CPU，异常自动降级 CPU）；文件字幕额外使用 `LocalTypeless.SpeechHost.exe --aligner-worker` 独立进程运行 **Qwen3-ForcedAligner-0.6B** 对齐时间戳。
  - **Fun-ASR-Nano**：ONNX 编码器 + CTC + GGUF 解码器，支持热词与 Needleman-Wunsch 时间戳对齐。
  - **SenseVoice-Small**：ONNX + CTC + 纯 C# SentencePiece 词表解析，支持语言选择、文本规范化与时间戳。
  - **Paraformer**：`sherpa-onnx` C API CPU 识别与原生时间戳，配套 CT-Transformer 标点模型（复用同一份 DirectML 版 `onnxruntime.dll`）。
- 远程 LLM 后处理与提示词生成：支持 **OpenAI**、**Anthropic**、**Gemini** 三种兼容协议，支持流式输出、首字延迟/吞吐统计、Token 用量累计以及思考模式自动降级。
- 开源许可证：GNU General Public License v3.0（见根目录 `LICENSE`）。第三方运行时与模型许可集中于 `licenses/`，构建时复制到 `Bin/Licenses/`。

## 架构索引

| 模块 | 职责 | 入口 |
| --- | --- | --- |
| `LocalTypeless.Core` | 配置持久化、DPAPI 凭据、历史与统计、角色路由、提示词生成、热词规则、本地化、自动更新、InputHost 管道协议与 LLM 客户端 | `src/Core/AppSettings.cs`, `RolePipeline.cs`, `ProviderClient.cs`, `AppUpdater.cs`, `InputHostProtocol.cs`, `L10n.cs` |
| `LocalTypeless.Speech` | 模型目录管理与校验、分段下载、WASAPI 录音、FFmpeg 解码、纯 C# 字幕对齐与四套全原生推理引擎 | `src/Speech/SpeechModelStore.cs`, `ConfigurableSpeechRecognizer.cs`, `src/Speech/Native/` |
| `LocalTypeless.SpeechHost` | 普通权限独立语音推理与 `--aligner-worker` 强制对齐宿主进程 | `src/SpeechHost/Program.cs` |
| `LocalTypeless.InputHost` | 自提权全局键鼠 Hook、快捷键序列注册与手势判定，经命名管道向主进程发送录音和复制动作 | `src/InputHost/Program.cs`, `src/InputHost/InputHookEngine.cs`, `src/InputHost/RecordingGesture.cs` |
| `LocalTypeless` (App) | 普通权限 WinUI 3 主窗口、导航与设置注册、InputHost 保活监督、状态浮层、选区读取与文本投递、系统托盘 | `src/App/Program.cs`, `MainWindow.xaml.cs`, `src/App/Desktop/InputHostSupervisor.cs`, `src/App/Desktop/NativeHotkeys.cs` |
| 构建与发布 | 原生启动器、自包含应用、原生运行库组装、FFmpeg 构建、便携打包及 GitHub Actions 发布 | `src/Launcher/main.cpp`, `scripts/build.ps1`, `scripts/release.ps1`, `scripts/build-native-runtime.ps1`, `scripts/build-ffmpeg.sh`, `scripts/publish-release.ps1`, `.github/workflows/` |

运行链路：

1. `InputHost` 注册全局快捷键并监听键鼠组合，区分左右 Ctrl/Alt/Shift，支持长按说话、点击切换与两者均可三种手势。长按判定默认 `150 ms`。启用双击复制后，两次默认快捷键短按的间隔上限为 `400 ms`，复制最近一次听写的最终文本。主进程通过 `NativeHotkeys` 同步配置并接收动作。
2. 长按与均可模式在快捷键按下时启动采集。确认手势后捕获前台目标窗口与控件身份（`TargetSnapshot`），显示底部被动状态浮层（`StatusOverlay`）。取消待确认的手势时释放暂存音频。`Escape` 取消当前会话。
3. 录音结束后优先按专用快捷键匹配角色，其次按最长句首触发词匹配已启用自定义角色，最后按自动润色开关决定是否进入内置润色角色；普通听写默认直接投递本地转写结果。
4. 角色仅读取提示词实际引用的上下文变量（`{{input}}`、`{{selection}}`、`{{clipboard}}`、`{{hotword}}`），单次听写最多调用一次 LLM 请求。
5. 自动、模拟按键和剪贴板粘贴模式核对原输入目标后投递。强制模拟按键向当前焦点发送单行文本，多行结果以剪贴板文本投递。听写结果保留在主页供复制。
6. 字幕工作区通过 FFmpeg 解码队列文件，流式输出本地识别结果与时间戳；支持按文件开启识别时或识别后追加 LLM 润色，并支持单文件与批量导出 SRT/TXT。
7. 实时转录通过 WASAPI 采集电脑音频和麦克风，按 QPC 时间戳混合音源。连续语音分段保留边界重叠音频，合并可确认的重复文字，按独立时间区间导出。实时会话独占识别器和浮窗。字幕润色按段更新定稿正文，保留段落编号与时间戳。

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
- 角色编辑器内置的提示词生成与优化使用所选服务的思考强度。默认档位省略思考参数。启用思考后收到 HTTP 400 或 422 时，使用服务默认档位重试一次。元提示词明确变量会在运行时直接替换为实际正文，禁止用反引号包裹占位符。优化模式保留原结构做最小增量改动。
- 选区读取优先原生接口与 UIA，回退剪贴板复制路径时必须先备份并在读取后恢复；粘贴后策略（还原、清空、保留）须保护用户在粘贴期间新复制的内容。
- 模型、配置、统计、DPAPI 凭据和日志保存在安装根目录的 `Resources/`。Windows 登录计划任务运行外层启动器。
- 自动更新通过 GitHub Releases API 检查 `vYYYY.MM.DD[.N]`，校验下载域名、文件大小与 SHA-256（优先读取 Release Asset `digest`，回退至 `SHA256SUMS.txt`）。应用退出后，更新器替换 `Bin/`、启动器和根目录的 `LICENSE`，失败时回滚。用户的 `Resources/` 保留在原位。

### 依赖、配置与可移植性

- 模型权重、音视频素材、用户凭据、日志与构建产物禁止提交到 Git。
- 可自动下载的模型包集中发布在 `models` Release。该 Release 不标记为 Latest，资产名称、大小和 SHA-256 与 `SpeechModelStore` 一致。
- Windows 开机启动以实际 Windows 登录计划任务为唯一事实来源。
- 窗口默认采用亚克力材质，关闭按钮默认最小化到系统托盘。

### 多进程打包与沙盒回归规则

- WinUI 主进程、`InputHost` 和 `SpeechHost` 共享 `Bin/` 中未裁剪的自包含 .NET 10 与 WinUI 3 运行时，保持 `BuiltInComInteropSupport=true` 与 `JsonSerializerIsReflectionEnabledByDefault=true`。
- **发布前强制沙盒回归**：凡涉及依赖升级、发布配置、COM/WinRT 调用、序列化、多进程监督或新增页面/弹窗的改动，在推送版本 Tag 前使用 `windows-sandbox-automation` 测试从便携 ZIP 解压的目录。验证普通权限启动、`InputHost` 自动拉起并连接管道、各主页面和设置页就绪、退出后无孤儿进程，并检查 `Resources/Config/diagnostics.log` 无错误记录。完成后关闭沙盒。

## 构建、调试与验证

常用命令：

```powershell
# 组装完整便携目录并通过外层启动器运行
pwsh -File ./scripts/build.ps1

# 编译 Release x64 应用与托管依赖
dotnet publish src/App/LocalTypeless.csproj -c Release -r win-x64 --disable-build-servers -p:Platform=x64 -p:PublishProfile=win-x64

# 校验中英文资源键与格式参数一致性
pwsh -File ./tests/show-localization.ps1

# 使用云端同一份原生语音运行库生成便携发布包与 SHA256SUMS.txt
pwsh -File ./scripts/release.ps1 -ExpectedTag vYYYY.MM.DD -DownloadNativeRuntime
```

- 构建临时目录位于 `artifacts/.build`，本地完整运行目录位于 `artifacts/LocalTypeless`，正式发布产物位于 `artifacts/release`。
- 诊断日志位于 `artifacts/LocalTypeless/Resources/Config`（按大小轮转），严禁写入敏感输入内容。
- `.github/workflows/ci.yml` 在 `main` 推送、PR 或手动运行时使用 `windows-2025` 构建 x64 便携包，将 ZIP 和 `SHA256SUMS.txt` 上传为 `LocalTypeless-win-x64` 工作流产物。`release.ps1 -DownloadNativeRuntime` 校验固定发行包的 SHA-256，按清单取用原生语音 DLL，并从当前源码编译应用和各宿主。原生语音运行库升级时同步更新下载地址和固定摘要。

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

### 正式发布

1. 仅在用户明确要求时推进。版本采用日期格式 `YYYY.MM.DD[.N]`，同步更新 `Directory.Build.props` 中的 `<Version>`、`CHANGELOG.md` 和 `.github/release-notes/vVERSION.md`，单独提交 `chore(release): VERSION`。
2. `CHANGELOG.md` 的新增版本条目同时提供简体中文和英文，两种语言记录同一组变更。Release note 只写本版本用户可感知变更。
3. 推送 Tag 前运行 `pwsh -File ./scripts/release.ps1 -ExpectedTag vVERSION -DownloadNativeRuntime`。确认工作区干净、版本与 Tag 一致，完成适用的沙盒回归。发行包包含 `LocalTypeless.exe`、`Bin/` 和 `LICENSE`，第三方许可位于 `Bin/Licenses/`，`Resources/` 在运行时创建。
4. 推送 `main`，在发布提交上创建并推送 annotated Tag `vVERSION`。推送版本 Tag 会触发 `.github/workflows/release.yml`，由 CI 生成正式资产。
5. 发布作业核对远端 Tag 与 `main` 上的发布提交，按 `.github/release-notes/vVERSION.md` 创建草稿并上传云端 ZIP 和 `SHA256SUMS.txt`。校验标题、正文、资产大小和 GitHub SHA-256 摘要后，工作流自动公开为 Latest。
6. 遇到临时下载或上传失败时，在 Actions 重跑失败的作业。重跑发布作业沿用同一次构建的资产，补齐草稿中缺失的文件。若需修改源码、说明或资产，使用新的修订版本 `YYYY.MM.DD.N`。现有 Tag 保持原位，已发布的资产永久固定。
7. 发布后确认 Actions 成功、Release URL 和远端资产、Tag 指向、`main` 同步与工作区状态。正式发行以本次 CI 产物为准。
