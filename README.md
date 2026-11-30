<p align="center">
  <img src="src/App/Assets/Square150x150Logo.scale-200.png" width="128" height="128" alt="LocalTypeless">
</p>

<h1 align="center"><b>LocalTypeless</b></h1>

<p align="center"><b>支持 AI 润色的离线语音识别，按下，说话，文字即刻显现</b></p>

<p align="center">
  <b>中文</b>
  ·
  <a href="README.en.md">English</a>
</p>

<p align="center">
  <a href="https://github.com/ElluIFX/LocalTypeless/releases">下载</a>
  ·
  <a href="CHANGELOG.md">更新日志</a>
  ·
  <a href="https://github.com/ElluIFX/LocalTypeless/issues">反馈问题</a>
  ·
  <a href="LICENSE">GPL-3.0</a>
</p>

---

<p align="center">
语音输入应当安静、迅速且完全掌控在自己手里，LocalTypeless 将离线语音识别与按需触发的 AI 后处理融为一体
</p>

<p align="center">
按下快捷键说话，松手即完成本地转写；说出口头触发词或使用专用快捷键，自动进入对应的 AI 角色处理
</p>

<p align="center">
全原生推理、零 Python 依赖，<b>让本地语音听写像键盘输入一样随时可用，且无需付费</b>
</p>

<p align="center">
  <img src="images/screenshot-dictation.png" alt="LocalTypeless 主界面" style="max-width: 90%; border-radius: 8px;">
</p>

## 软件特色

- 集成 `Qwen3-ASR` 等多种前沿本地语音模型，支持原生 DirectML / Vulkan GPU 加速
- 支持任意设置快捷键，提供长按说话、点击切换等多种触发模式
- 美观的录音状态悬浮窗，支持多种方式的结果发送
- 支持自动润色与自定义 AI 角色，内置 AI 提示词生成与优化
- 原生接入 OpenAI、Anthropic 与 Gemini 流式输出，并进行网络连接优化以最小化延迟
- 集中维护热词本与替换规则，无感作用于听写、角色与字幕转写
- 内置离线批量音视频字幕工作区，支持强制对齐、可选 LLM 润色与 SRT / TXT 导出
- **全原生多进程架构，零 Python 运行时依赖**
- **非推理进程深度优化常驻内存，输入监听与语音推理完全隔离**
- **无需安装即可使用，资源按需下载，绿色便携并支持手动与自动更新**

## 使用

从 [Releases](https://github.com/ElluIFX/LocalTypeless/releases) 下载 `LocalTypeless-<version>-win-x64.zip`，解压后直接运行 `LocalTypeless.exe`。

### 界面预览

<p align="center">
  <img src="images/screenshot-speech.png" alt="本地语音识别设置" width="48%" style="border-radius: 6px;">
  &nbsp;
  <img src="images/screenshot-roles.png" alt="后处理角色" width="48%" style="border-radius: 6px;">
</p>

<p align="center">
  <img src="images/screenshot-subtitles.png" alt="字幕文件生成" width="80%" style="border-radius: 6px;">
</p>

## 致谢与开发

本地离线语音识别引擎、模型封装与强制对齐方案基于开源项目 [CapsWriter-Offline](https://github.com/HaujetZhao/CapsWriter-Offline)，特此致谢。

遵循 [GNU General Public License v3.0](LICENSE) 开源，第三方组件与模型许可随附于发行包 `Bin/Licenses/` 目录。功能建议与问题反馈请提交至 [Issues](https://github.com/ElluIFX/LocalTypeless/issues)。
