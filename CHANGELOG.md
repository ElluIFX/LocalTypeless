# Changelog

All notable changes to LocalTypeless are documented in this file.

The project uses date-based versions in `YYYY.MM.DD[.revision]` format.

## [2026.12.03] - 2026-12-03

### 简体中文

- 听写和实时字幕浮窗在键盘焦点所在的屏幕显示，按该屏 DPI 缩放并置顶，保留原窗口的输入焦点。
- 修复长按录音模式下 Caps Lock 等快捷键的短按行为。
- 角色卡的 LLM 标签采用对应服务的图标颜色，快捷键标签使用独立配色。
- 首选词和替换规则支持独立翻页、选择每页数量及 CSV 导入导出。
- 修复短促噪声触发 Qwen3-ASR 将热词提示列表当作转录结果的问题。

### English

- Show dictation and live caption overlays on the display with keyboard focus. Scale them for that display, keep them on top, and preserve input focus.
- Restore normal tap behavior for Caps Lock and other recording shortcuts in hold mode.
- Match LLM badges on role cards to their service icons and give shortcut badges a distinct color.
- Add independent pagination, adjustable page sizes, and CSV import and export for preferred terms and replacement rules.
- Fix Qwen3-ASR returning the hotword prompt as a transcript after brief noise.

## [2026.12.02.1] - 2026-12-02

### 简体中文

- 新增实时转录工作区，支持电脑音频、麦克风或混合输入。可选择分段预设、切换时间戳显示，随时导出 TXT 或 SRT。
- 实时字幕浮窗支持自动隐藏，可调节停留时间和显示样式。LLM 字幕润色提供五档节奏，默认保留原文语言，也可翻译成指定语言。
- 长按和混合录音模式从按下快捷键时开始预录。长按模式保留短按的系统操作，点击模式保留长按的修饰键行为。
- 新增强制模拟按键，粘贴快捷键可选 Ctrl+V 或 Shift+Insert。自动输入模式也可配置剪贴板选项，角色处理结果会保留换行。
- 可双击录制键复制最近一次听写的最终结果，复制成功后显示提示。
- 角色和 LLM 服务可从列表复制。自定义角色与 LLM 服务的图标按名称配色，相邻项目使用不同颜色。
- 更新内置自动润色提示词，改善口误修正、有效信息保留和编号列表排版。
- 将「听写」页更名为「主页」，录音与输入各自拥有独立的设置分组。

### English

- Add a live transcription workspace for system audio, microphone input, or a mix of both. Choose a segmentation preset, toggle timestamps, and export TXT or SRT at any time.
- Add an auto-hiding live caption overlay with adjustable duration and appearance. LLM caption polishing has five pace presets and keeps the original language by default, with optional translation into a target language.
- Start recording as soon as the shortcut is pressed in hold and hybrid modes. Preserve normal taps in hold mode and held modifier keys in toggle mode.
- Add forced keystroke delivery and a choice of Ctrl+V or Shift+Insert for pasting. Show clipboard options in automatic delivery mode and preserve line breaks in role output.
- Double-tap the recording shortcut to copy the final text from the latest dictation and see a confirmation.
- Duplicate roles and LLM services from their lists. Color custom role and service icons by name and give adjacent items different colors.
- Update the built-in dictation polishing prompt to improve handling of self-corrections, retention of meaningful details, and numbered lists.
- Rename Dictation to Home and give recording and text input their own settings sections.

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
