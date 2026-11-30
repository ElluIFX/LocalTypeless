<p align="center">
  <img src="src/App/Assets/Square150x150Logo.scale-200.png" width="128" height="128" alt="LocalTypeless">
</p>

<h1 align="center"><b>LocalTypeless</b></h1>

<p align="center"><b>Offline speech recognition with AI polishing — press, speak, and watch words appear</b></p>

<p align="center">
  <a href="README.md">中文</a>
  ·
  <b>English</b>
</p>

<p align="center">
  <a href="https://github.com/ElluIFX/LocalTypeless/releases">Download</a>
  ·
  <a href="CHANGELOG.md">Changelog</a>
  ·
  <a href="https://github.com/ElluIFX/LocalTypeless/issues">Issues</a>
  ·
  <a href="LICENSE">GPL-3.0</a>
</p>

---

<p align="center">
Voice input should stay quiet, fast, and under your control. LocalTypeless combines offline speech recognition with on-demand AI post-processing in one place.
</p>

<p align="center">
Hold a shortcut to speak and release for instant local transcription; use a spoken prefix or dedicated shortcut to trigger a custom AI role.
</p>

<p align="center">
100% native inference with zero Python dependencies — <b>local dictation as ready as your keyboard, completely free</b>.
</p>

<p align="center">
  <img src="images/screenshot-dictation.png" alt="LocalTypeless Main Window" style="max-width: 90%; border-radius: 8px;">
</p>

## Highlights

- Four built-in local speech engines (Qwen3-ASR, Fun-ASR-Nano, SenseVoice-Small, Paraformer) with DirectML / Vulkan GPU acceleration and automatic CPU fallback
- Bind single keys, chords, or mouse side buttons with left/right modifier distinction across Hold, Toggle, and Hybrid modes
- Focus-preserving status overlay with live audio meter, automatic / keystroke / clipboard-restoring text delivery, and optional post-delivery send key
- Built-in auto-polishing and custom AI roles loading selection, clipboard, and vocabulary context on demand, with an in-place AI prompt generator
- Native OpenAI, Anthropic, and Gemini streaming over HTTP/2 keep-alive with DNS caching, plus separate Direct / System / Custom HTTP proxy settings for model downloads and LLM calls
- Centralized vocabulary and ordered replacement rules shared across dictation, roles, and subtitles
- Offline batch audio/video subtitle workspace with on-demand official FFmpeg download into `Resources/FFmpeg/` (or automatic reuse from `PATH`), forced alignment, optional LLM polishing, and SRT / TXT export
- **Fully native multi-process architecture with zero Python runtime dependency, isolating input hooks, speech inference, and GGUF decoding**
- **Low idle memory footprint for non-inference processes; main app runs as normal privilege while only the input host elevates on demand**
- **Portable `Resources/` layout keeping models, settings, history, and DPAPI-encrypted credentials intact across SHA-256 verified updates**

## Usage

Download `LocalTypeless-<version>-win-x64.zip` from [Releases](https://github.com/ElluIFX/LocalTypeless/releases), extract it anywhere, and launch `LocalTypeless.exe`.

### Screenshots

<p align="center">
  <img src="images/screenshot-speech.png" alt="Local Speech Recognition" width="48%" style="border-radius: 6px;">
  &nbsp;
  <img src="images/screenshot-roles.png" alt="Post-Processing Roles" width="48%" style="border-radius: 6px;">
</p>

<p align="center">
  <img src="images/screenshot-subtitles.png" alt="Subtitle Generation" width="80%" style="border-radius: 6px;">
</p>

## Acknowledgments & Development

Local offline speech engines, model packaging, and forced-alignment support are built on [CapsWriter-Offline](https://github.com/HaujetZhao/CapsWriter-Offline).

Released under the [GNU General Public License v3.0](LICENSE); third-party runtime and model notices are bundled in `Bin/Licenses/`. Feature requests and bug reports are welcome at [Issues](https://github.com/ElluIFX/LocalTypeless/issues).
