<p align="center">
  <img src="src/App/Assets/Square150x150Logo.scale-200.png" width="128" height="128" alt="OpenTypeless">
</p>

<h1 align="center"><b>OpenTypeless</b></h1>

<p align="center"><b>面向 Windows 的本地语音听写、AI 角色后处理与离线字幕工具</b></p>

<p align="center">
  <b>中文</b>
  ·
  <a href="README.en.md">English</a>
</p>

<p align="center">
  <a href="https://github.com/ElluIFX/OpenTypeless/releases">下载</a>
  ·
  <a href="CHANGELOG.md">更新日志</a>
  ·
  <a href="https://github.com/ElluIFX/OpenTypeless/issues">反馈问题</a>
  ·
  <a href="LICENSE">GPL-3.0</a>
</p>

---

<p align="center">
在 Windows 任意输入框中按下快捷键即可说话转字，识别过程完全在本机离线完成，无需将录音上传到云端
</p>

<p align="center">
需要润色、翻译或按选区改写时，可通过专用快捷键或句首触发词直接调用自定义 AI 角色，结果自动回到原光标位置
</p>

<p align="center">
内置批量音视频字幕工作区，支持流式预览、可选 LLM 润色以及 SRT / TXT 一键导出
</p>

## 工作流总览

```mermaid
flowchart LR
    A["全局快捷键 / 鼠标侧键"] --> B["WASAPI 录音 + 底部无焦点状态浮层"]
    B --> C["本地离线语音识别<br/>Qwen3-ASR / Fun-ASR-Nano / SenseVoice / Paraformer"]
    C --> D["热词本纠正"]
    D --> E{"角色路由"}
    E -->|"普通听写"| F["焦点安全投递<br/>原生控件 / 模拟按键 / 剪贴板粘贴"]
    E -->|"专用键 / 句首触发词 / 自动润色"| G["LLM 角色处理<br/>OpenAI / Anthropic / Gemini"]
    G --> F

    H["音视频文件队列"] --> I["FFmpeg 解码 + 本地识别与时间戳"]
    I --> J["可选 LLM 字幕润色"]
    J --> K["导出 SRT / TXT"]
```

## 软件特色

- **纯本地离线语音识别**：支持四套 CapsWriter 离线识别引擎，优先利用 DirectML / Vulkan GPU 加速，不可用时自动回退 CPU，可在设置页直接下载、导入与管理模型包。
- **灵活的全局输入绑定**：支持单键、多键组合、鼠标中键/侧键及键鼠组合，区分左右 Ctrl / Alt / Shift，提供长按说话、点击切换与两者均可三种手势。
- **安静可靠的无焦点浮层与投递**：录音与识别期间在屏幕底部显示抗锯齿状态浮层与实时音量指示，不抢占当前编辑器焦点；支持自动、模拟按键与剪贴板粘贴三种投递策略，并保护剪贴板原有内容。
- **可定制的后处理角色系统**：支持内置自动润色与任意自定义角色，可绑定独立快捷键或句首触发词，按需读取选区、剪贴板与热词上下文；角色编辑器内置 **AI 提示词生成与优化**（支持模型思考模式及静默回退）。
- **多协议 LLM 服务管理**：原生兼容 **OpenAI**、**Anthropic** 与 **Google Gemini** 协议，支持流式响应、首字延迟/吞吐统计与 Token 用量累计，API 凭据使用 Windows 当前用户 DPAPI 加密保存。
- **热词本与替换规则**：在单页内直接管理专有首选词、别名与有序替换规则，同步生效于实时听写、文件字幕与角色上下文。
- **离线音视频字幕工作区**：拖入或批量添加音视频文件，通过 FFmpeg 解码并流式预览带时间戳的字幕，支持在识别时或识别后追加 LLM 润色，并支持单文件与批量导出 SRT / TXT。
- **原生 WinUI 3 与自动更新**：支持浅色/深色/跟随系统主题与云母/亚克力材质、中英文界面切换、听写历史检索与统计，以及保留 `Resources` 目录的内置自动更新。

## 本地语音识别引擎

| 引擎 | 推理架构 | 硬件加速 | 时间戳与字幕对齐 |
| --- | --- | --- | --- |
| **Qwen3-ASR**（默认） | ONNX 编码器 + GGUF 解码器（1.7B Q5_K / Q4_K，支持本地导入 0.6B） | DirectML / Vulkan / CPU | 独立进程 `Qwen3-ForcedAligner-0.6B` 对齐 |
| **Fun-ASR-Nano** | ONNX 编码器 + CTC + GGUF 解码器 | DirectML / Vulkan / CPU | 支持 CTC 热词与原生时间戳 |
| **SenseVoice-Small** | ONNX + CTC | DirectML / CPU | 支持语言选择、文本规范化、热词与时间戳 |
| **Paraformer** | `sherpa-onnx` + CT-Transformer 标点模型 | CPU | 原生时间戳与自动标点 |

## 全局手势与上下文变量

### 录制手势

| 交互模式 | 开始录音 | 结束录音 |
| --- | --- | --- |
| **长按说话（Hold）** | 按住绑定组合达到长按判定时长（默认 `150 ms`） | 松开任一按键；短于判定时长时原按键照常生效 |
| **点击切换（Toggle）** | 短按并松开绑定组合 | 再次短按同一组合 |
| **两者均可（Hybrid）** | 按下完整组合立即开始录音 | 长按松开直接结束；短按松开保持录音，再次点击结束 |

### 角色提示词变量

OpenTypeless 仅在角色提示词中实际出现对应变量时才采集相应上下文：

| 变量 | 说明 |
| --- | --- |
| `{{input}}` | 本次语音转写正文（若通过句首触发词进入角色，已自动去除触发词） |
| `{{selection}}` | 触发听写时原应用中的选中文本 |
| `{{clipboard}}` | 触发听写时系统剪贴板中的文本 |
| `{{hotword}}` | 热词本中已启用的首选词列表（JSON 数组） |

## 使用与更新

- **下载程序**：从 [Releases](https://github.com/ElluIFX/OpenTypeless/releases) 下载 `OpenTypeless-<version>-win-x64.zip` 并解压运行。
- **关于发行包内容**：GitHub Releases 仅分发轻量的单文件二进制程序 `OpenTypeless.exe` 与 `LICENSE`，**不包含**体积较大的 `Resources/` 目录（模型权重、Python 语音运行时与 FFmpeg）。
  - 升级现有目录时，直接替换 `OpenTypeless.exe` 或使用「关于 → 软件更新」内置自动更新即可，同级 `Resources/` 中的模型、配置、凭据与历史记录会完整保留。
  - 首次从源码构建完整便携运行环境（含 `SpeechRuntime`、FFmpeg 与默认模型），请参考下方构建命令。
- **系统要求**：Windows 10 2004 (`10.0.19041`) 或 Windows 11 x64。

## 从源码构建

需要 .NET 10 SDK 与 PowerShell 7：

```powershell
# 仅编译单文件 Release x64 二进制（输出至 artifacts/.build/bundle/OpenTypeless.exe）
dotnet publish src/App/OpenTypeless.csproj -c Release -r win-x64 --disable-build-servers -p:Platform=x64 -p:PublishProfile=win-x64

# 组装完整便携运行目录（含 SpeechRuntime、FFmpeg、默认模型与许可）并启动
pwsh -File ./scripts/build.ps1

# 校验中英文资源键一致性
pwsh -File ./tests/show-localization.ps1

# 生成纯二进制 Release 压缩包与 SHA256SUMS.txt
pwsh -File ./scripts/release.ps1 -ExpectedTag v2026.11.30
```

## 开源许可

遵循 [GNU General Public License v3.0](LICENSE) 开源。功能建议与问题反馈请提交至 [Issues](https://github.com/ElluIFX/OpenTypeless/issues)。

> 提交问题时，可在「关于 → 诊断日志」打开日志目录附带相关诊断信息；日志默认不记录转写正文与凭据，提交前仍建议自行核对。
