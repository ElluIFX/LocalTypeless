<p align="center">
  <img src="src/App/Assets/Square150x150Logo.scale-200.png" width="112" height="112" alt="LocalTypeless">
</p>

<h1 align="center">LocalTypeless</h1>

<p align="center"><b>Offline AI-enhanced speech input and subtitling with customizable roles for Windows</b></p>

<p align="center">
  <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D4?style=flat-square" alt="Platform">
  <img src="https://img.shields.io/badge/Runtime-.NET%2010%20%C2%B7%20WinUI%203-512BD4?style=flat-square" alt="Runtime">
  <img src="https://img.shields.io/badge/Inference-100%25%20Native%20%C2%B7%20Zero%20Python-2EA44F?style=flat-square" alt="Native Inference">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPL--3.0-blue?style=flat-square" alt="GPL-3.0"></a>
</p>

<p align="center">
  <a href="README.md">中文</a> · <b>English</b>
</p>

<p align="center">
  <a href="https://github.com/ElluIFX/LocalTypeless/releases">Download</a>
  ·
  <a href="CHANGELOG.md">Changelog</a>
  ·
  <a href="https://github.com/ElluIFX/LocalTypeless/issues">Issues</a>
  ·
  <a href="LICENSE">License</a>
</p>

---

<p align="center">
  A 100% native Windows x64 multi-process portable application with zero Python runtime dependency. Speech recognition runs completely offline on your machine, combining global dictation, context-aware AI roles, and batch media subtitling in one lightweight workflow.
</p>

<p align="center">
  <img src="images/screenshot-dictation.png" alt="LocalTypeless Dictation" style="max-width: 92%; border-radius: 8px;">
</p>

## Capabilities

| Area | Details |
| --- | --- |
| **Native Offline Speech** | Four native inference engines (**Qwen3-ASR**, **Fun-ASR-Nano**, **SenseVoice-Small**, and **Paraformer**) with DirectML / Vulkan GPU acceleration, automatic CPU fallback, verified model downloads, and isolated forced alignment. |
| **Global Input & Delivery** | Bind single keys, chords, or mouse side buttons with left/right modifier distinction across Hold, Toggle, and Hybrid modes; focus-preserving bottom status overlay with live audio meter, automatic / keystroke / clipboard-restoring text delivery, and optional post-delivery send key. |
| **Custom Roles & Low-Latency LLM** | Built-in auto-polishing and custom post-processing roles via dedicated shortcuts or spoken prefixes, reading selection, clipboard, and vocabulary context on demand; includes an in-place AI prompt generator, native OpenAI / Anthropic / Gemini streaming over HTTP/2 keep-alive with DNS caching, and DPAPI credential encryption. |
| **Vocabulary & Subtitles** | Centralized preferred terms, aliases, and ordered replacement rules shared across dictation, subtitles, and roles; bundled portable FFmpeg powers batch audio/video transcription with streaming timeline preview, optional LLM polishing, and SRT / TXT export. |
| **Native UI & Network Controls** | Built on WinUI 3 with a unified Fluent palette, Light/Dark themes, Mica/Acrylic backdrops, English/Chinese localization, and trimmed idle memory footprint for non-inference processes; separate proxy modes (Direct / System / Custom HTTP) for model downloads and LLM requests, plus SHA-256 verified auto-updates. |

## Native Multi-Process Architecture

Built on .NET 10, WinUI 3, and a pure C++ native decoder host with zero Python runtime dependency. All native speech libraries (ONNX Runtime, DirectML, llama.cpp, sherpa-onnx) and portable FFmpeg ship beside four cooperating processes separated by privilege and execution context:

| Process | Privilege | Responsibility |
| --- | --- | --- |
| `LocalTypeless.exe` | Normal (`asInvoker`) | WinUI 3 main window, system tray, focus-preserving status overlay, WASAPI audio capture, LLM post-processing, and child process supervision |
| `LocalTypeless.InputHost.exe` | Auto-elevating (`runas`, falls back to normal privilege if UAC is declined) | Dedicated global keyboard and mouse hook host communicating over a user/session-isolated named pipe with 500 ms heartbeat keepalive |
| `LocalTypeless.SpeechHost.exe` | Normal | Isolated native speech recognition and forced-alignment coordinator (including `--aligner-worker`) receiving `float32` PCM frames over named pipes |
| `LocalTypeless.LlamaHost.exe` | Normal (pure C++) | Standalone GGUF Vulkan / CPU decoder and aligner host isolating Vulkan from DirectML and .NET process contexts |

User-downloaded models (`Resources/Models/`), configuration, SQLite history and statistics, DPAPI credentials (`Resources/Config/`), and diagnostic logs all live inside the adjacent `Resources/` directory, keeping the installation portable and preserved across auto-updates.

## Screenshots

<table>
  <tr>
    <td align="center" width="50%">
      <img src="images/screenshot-speech.png" alt="Local Speech Recognition" style="border-radius: 6px;"><br>
      <sub><b>Speech Recognition</b> · Four native engines, GPU acceleration, and model packs</sub>
    </td>
    <td align="center" width="50%">
      <img src="images/screenshot-roles.png" alt="Post-Processing Roles" style="border-radius: 6px;"><br>
      <sub><b>Post-Processing Roles</b> · Auto-polishing, custom roles, and prompt generator</sub>
    </td>
  </tr>
  <tr>
    <td align="center" colspan="2">
      <img src="images/screenshot-subtitles.png" alt="Subtitle Generation" style="max-width: 78%; border-radius: 6px;"><br>
      <sub><b>Subtitle Generation</b> · Offline batch transcription, LLM polishing, and SRT / TXT export</sub>
    </td>
  </tr>
</table>

## Download & Requirements

- **System Requirements**: Windows 10 2004 (`10.0.19041.0`) or Windows 11 (x64).
- **Portable Release**: Download `LocalTypeless-<version>-win-x64.zip` (with `SHA256SUMS.txt`) from [Releases](https://github.com/ElluIFX/LocalTypeless/releases), extract it to any folder, and launch `LocalTypeless.exe`. The adjacent `Resources/` directory is created automatically on first run.

## Acknowledgments & License

- Local offline speech recognition engines, model packaging, and forced-alignment support are built on [CapsWriter-Offline](https://github.com/HaujetZhao/CapsWriter-Offline).
- Released under the [GNU General Public License v3.0](LICENSE); third-party runtime and model notices are bundled in `Licenses/`. Bug reports and feature requests are welcome at [Issues](https://github.com/ElluIFX/LocalTypeless/issues).
