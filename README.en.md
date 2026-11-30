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

- Multiple local speech pipelines including `Qwen3-ASR`, with native DirectML / Vulkan GPU acceleration
- Flexible shortcut bindings with Hold, Toggle, and other trigger modes
- Polished recording status overlay with flexible text delivery modes
- Auto-polishing and custom AI roles with built-in AI prompt generation and refinement
- Native OpenAI, Anthropic, and Gemini streaming with network optimizations for minimal latency
- Centralized vocabulary and replacement rules seamlessly applied across dictation, roles, and subtitles
- Built-in offline batch audio/video subtitle workspace with forced alignment, optional LLM polishing, and SRT / TXT export
- **Fully native multi-process architecture with zero Python runtime dependency**
- **Optimized low-memory footprint for idle processes, with input hooks and speech inference completely isolated**
- **Ready to use without installation — download resources on demand, portable by design, with manual and automatic updates**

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
