<p align="center">
  <img src="src/App/Assets/Square150x150Logo.scale-200.png" width="112" height="112" alt="OpenTypeless">
</p>

<h1 align="center">OpenTypeless</h1>

<p align="center"><b>支持角色自定义的本地 AI 增强语音识别工具</b></p>

<p align="center">
  <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D4?style=flat-square" alt="Platform">
  <img src="https://img.shields.io/badge/Runtime-.NET%2010%20%C2%B7%20WinUI%203-512BD4?style=flat-square" alt="Runtime">
  <img src="https://img.shields.io/badge/Inference-100%25%20Native%20%C2%B7%20Zero%20Python-2EA44F?style=flat-square" alt="Native Inference">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPL--3.0-blue?style=flat-square" alt="GPL-3.0"></a>
</p>

<p align="center">
  <b>中文</b> · <a href="README.en.md">English</a>
</p>

<p align="center">
  <a href="https://github.com/ElluIFX/OpenTypeless/releases">下载版本</a>
  ·
  <a href="CHANGELOG.md">更新日志</a>
  ·
  <a href="https://github.com/ElluIFX/OpenTypeless/issues">反馈问题</a>
  ·
  <a href="LICENSE">开源许可</a>
</p>

---

<p align="center">
  纯原生 Windows x64 多进程便携工具，语音识别全程在本地离线完成；结合全局输入监听、按需采集上下文的自定义 AI 角色与音视频字幕工作区，将听写、改写与转写融入同一套工作流。
</p>

<p align="center">
  <img src="docs/screenshot-dictation.png" alt="OpenTypeless 听写主界面" style="max-width: 92%; border-radius: 8px;">
</p>

## 核心功能

| 模块 | 能力说明 |
| --- | --- |
| **本地语音识别** | 集成 **Qwen3-ASR**、**Fun-ASR-Nano**、**SenseVoice-Small** 与 **Paraformer** 四套全原生推理引擎，支持 DirectML / Vulkan GPU 加速与 CPU 自动回退，内置模型包下载校验与强制对齐。 |
| **全局绑定与投递** | 支持单键、组合键与鼠标侧键（区分左右修饰键），提供长按说话、点击切换与两者均可三种手势；底部无焦点状态浮层实时显示音量，支持自动、模拟按键及剪贴板还原保护投递。 |
| **自定义角色与 LLM** | 内置自动润色与自定义角色，支持专用快捷键与句首触发词，按需读取选区、剪贴板与热词上下文；提供内置 AI 提示词生成与优化，原生接入 OpenAI、Anthropic 与 Gemini 流式输出及 DPAPI 凭据加密。 |
| **热词本与离线字幕** | 集中管理专有首选词、别名与有序替换规则，同步作用于听写、字幕与角色处理；内置基于便携 FFmpeg 的批量音视频转写工作区，支持流式时间轴预览、可选 LLM 润色与 SRT / TXT 导出。 |
| **原生界面与更新** | 基于 WinUI 3 构建，支持浅色 / 深色主题、云母 / 亚克力材质、中英文界面、可检索历史统计，以及带 SHA-256 校验与回滚保护的自动更新。 |

## 原生多进程架构

应用基于 .NET 10 与 WinUI 3 构建，零 Python 运行时依赖。全部原生语音推理库（ONNX Runtime、DirectML、llama.cpp、sherpa-onnx）与便携 FFmpeg 随程序目录分发，并按权限与职责拆分为三个协作进程：

| 进程 | 运行权限 | 职责 |
| --- | --- | --- |
| `OpenTypeless.exe` | 普通权限（`asInvoker`） | WinUI 3 主界面、系统托盘、无焦点状态浮层、WASAPI 录音采集、LLM 后处理与子进程保活监督 |
| `OpenTypeless.InputHost.exe` | 自动提权（`runas`，UAC 拒绝时自动降级为普通权限） | 独立全局键鼠 Hook 宿主，经用户与会话隔离的命名管道通信，维持 500 ms 双向心跳 |
| `OpenTypeless.SpeechHost.exe` | 普通权限 | 独立原生语音识别与强制对齐宿主（含 `--aligner-worker`），通过 `float32` PCM 帧管道传输音频 |

所有用户下载的模型（`Resources/Models/`）、配置、SQLite 历史统计、DPAPI 凭据（`Resources/Config/`）与运行日志均存放在程序同级 `Resources/` 目录中，绿色便携并在自动更新时完整保留。

## 界面预览

<table>
  <tr>
    <td align="center" width="50%">
      <img src="docs/screenshot-speech.png" alt="本地语音识别设置" style="border-radius: 6px;"><br>
      <sub><b>本地语音识别</b> · 四套原生引擎、GPU 加速与模型管理</sub>
    </td>
    <td align="center" width="50%">
      <img src="docs/screenshot-roles.png" alt="后处理角色" style="border-radius: 6px;"><br>
      <sub><b>后处理角色</b> · 自动润色、自定义角色与提示词生成</sub>
    </td>
  </tr>
  <tr>
    <td align="center" colspan="2">
      <img src="docs/screenshot-subtitles.png" alt="字幕文件生成" style="max-width: 78%; border-radius: 6px;"><br>
      <sub><b>字幕文件生成</b> · 离线批量音视频转写、LLM 润色与 SRT / TXT 导出</sub>
    </td>
  </tr>
</table>

## 下载与系统要求

- **系统要求**：Windows 10 2004（`10.0.19041.0`）或 Windows 11（x64）。
- **便携版本**：从 [Releases](https://github.com/ElluIFX/OpenTypeless/releases) 下载 `OpenTypeless-<version>-win-x64.zip`（附带 `SHA256SUMS.txt` 校验摘要），解压后直接运行 `OpenTypeless.exe`，首次启动时自动创建同级 `Resources/` 数据目录。

## 致谢与许可

- 本地离线语音识别引擎、模型封装与强制对齐方案基于开源项目 [CapsWriter-Offline](https://github.com/HaujetZhao/CapsWriter-Offline)，特此致谢。
- 遵循 [GNU General Public License v3.0](LICENSE) 开源，第三方运行时与模型许可集中随附于发行包 `Licenses/` 目录。需求与问题反馈请提交至 [Issues](https://github.com/ElluIFX/OpenTypeless/issues)。
