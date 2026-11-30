# Changelog

All notable changes to LocalTypeless are documented in this file.

The project uses date-based versions in `YYYY.MM.DD[.revision]` format.

## [2026.12.01.2] - 2026-12-01

### 简体中文

- 听写投递失败时显示可复制的转录预览。停留时间可设置，鼠标悬停期间保持显示。
- 为 OpenAI、Anthropic 和 Gemini 兼容服务添加思考强度设置。
- 精简听写详情。识别方式和润色角色分别与耗时一起显示，音频时长精确到 0.1 秒。
- 修复 Qwen3-ASR 在纯底噪中回显热词的问题。Fun-ASR-Nano 的静音标记也会返回空结果。

### English

- Show a copyable transcript preview when dictation cannot insert text. Set its display duration in Settings. It stays visible while hovered.
- Add a reasoning effort setting for services compatible with OpenAI, Anthropic, or Gemini.
- Pair the recognition backend and polishing role with their timings in dictation details. Show audio duration to one decimal place.
- Prevent Qwen3-ASR from transcribing hotwords on background noise. Treat the Fun-ASR-Nano silence marker as an empty result.

## [2026.12.01.1] - 2026-12-01

### 简体中文

- 从 LocalTypeless 自己的模型 Release 下载语音模型和字幕所需组件。
- 修复 GitHub 更新下载。新版启动器启动失败时，更新器会恢复原来的安装。

### English

- Download speech models and subtitle components from the LocalTypeless model release.
- Follow GitHub download redirects during updates and restore the previous installation when the new launcher cannot start the app.

## [2026.12.01] - 2026-12-01

- Renamed OpenTypeless to LocalTypeless and moved offline speech recognition to a native runtime without Python.
- Added a first-run guide for choosing a speech model and optionally setting up AI polishing.
- Added provider presets, a configurable keypress after dictation, and separate proxy settings for downloads and AI requests.
- Added on-demand FFmpeg download and import for subtitle transcription.
- Moved the application, runtime, and third-party notices into `Bin/`, with a lightweight launcher at the package root.

## [2026.11.30.1] - 2026-11-30

### Improved

- Enable IL trimming (`TrimMode=partial`) for single-file self-contained releases, reducing the standalone executable from ~70 MB to ~41 MB while preserving WinUI 3, WinRT, and COM interop stability.

## [2026.11.30] - 2026-11-30

### Added

- Local Windows desktop speech-to-text dictation with a passive bottom status overlay, live audio level meter, and focus-safe text delivery.
- Support for four offline CapsWriter speech recognition engines (Qwen3-ASR, Fun-ASR-Nano, SenseVoice-Small, Paraformer) with DirectML/Vulkan acceleration, CPU fallback, and model package management.
- Global keyboard and mouse chord bindings with left/right modifier distinction and Hold, Toggle, and Hybrid recording gestures.
- Customizable post-processing roles with dedicated shortcuts, spoken prefix triggers, built-in auto-polishing, and an in-place AI prompt generator and optimizer with thinking-mode fallback.
- OpenAI, Anthropic, and Gemini compatible LLM service providers with streaming output, latency/throughput telemetry, token usage counters, and DPAPI-protected credentials.
- Inline vocabulary manager for preferred terms, aliases, and replacement rules shared across dictation, subtitles, and roles.
- Batch audio/video subtitle workspace with FFmpeg decoding, live streaming preview, optional per-file and post-transcription LLM polishing, and SRT/TXT export.
- Dictation history with date browsing and search, usage statistics, system tray integration, login startup management, and English / Simplified Chinese UI localization.
