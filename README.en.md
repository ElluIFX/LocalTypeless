<p align="center">
  <img src="src/App/Assets/Square150x150Logo.scale-200.png" width="128" height="128" alt="OpenTypeless">
</p>

<h1 align="center"><b>OpenTypeless</b></h1>

<p align="center"><b>Local offline speech dictation, AI post-processing roles, and subtitle generation for Windows</b></p>

<p align="center">
  <a href="README.md">中文</a>
  ·
  <b>English</b>
</p>

<p align="center">
  <a href="https://github.com/ElluIFX/OpenTypeless/releases">Download</a>
  ·
  <a href="CHANGELOG.md">Changelog</a>
  ·
  <a href="https://github.com/ElluIFX/OpenTypeless/issues">Issues</a>
  ·
  <a href="LICENSE">GPL-3.0</a>
</p>

---

<p align="center">
Trigger speech dictation from any text input on Windows with global keyboard or mouse shortcuts. Speech recognition runs completely offline on your machine.
</p>

<p align="center">
Invoke custom AI roles with dedicated shortcuts or spoken prefixes for polishing, translation, or selection-based editing — results return directly to your cursor.
</p>

<p align="center">
Includes an offline batch audio and video subtitle workspace with streaming preview, optional LLM polishing, and SRT / TXT export.
</p>

<p align="center">
  <img src="docs/screenshot-dictation.png" alt="OpenTypeless Dictation" style="max-width: 92%; border-radius: 8px;">
</p>

## Highlights

- **Fully Local Speech Recognition**: Supports Qwen3-ASR, Fun-ASR-Nano, SenseVoice-Small, and Paraformer with DirectML / Vulkan GPU acceleration, automatic CPU fallback, and built-in model management.
- **Flexible Global Input Bindings**: Bind single keys, chords, or mouse side buttons with left/right modifier distinction across Hold, Toggle, and Hybrid modes.
- **Focus-Preserving Status Overlay & Safe Delivery**: Passive bottom status overlay with live audio meter; supports automatic, keystroke, and clipboard delivery with clipboard restoration.
- **Customizable Post-Processing Roles & Prompt Generation**: Built-in auto-polishing and custom roles with on-demand selection, clipboard, and vocabulary context, plus an in-place AI prompt generator.
- **Multi-Protocol LLM Services**: Native OpenAI, Anthropic, and Google Gemini support with streaming output, latency/throughput metrics, token counters, and DPAPI credential encryption.
- **Vocabulary & Replacement Rules**: Manage preferred terms, aliases, and ordered replacement rules shared across live dictation, file subtitles, and role prompts.
- **Offline Subtitle Generation**: Batch audio and video transcription with streaming timestamp preview, optional LLM polishing, and SRT / TXT export.
- **Native WinUI 3 & Auto-Update**: Light/Dark themes, Mica/Acrylic backdrops, English/Chinese UI, searchable history, and SHA-256 verified updates preserving `Resources/`.

## Screenshots

<table>
  <tr>
    <td align="center" width="50%">
      <img src="docs/screenshot-speech.png" alt="Local Speech Recognition" style="border-radius: 6px;"><br>
      <sub><b>Speech Recognition</b> · Four offline engines, GPU acceleration, and model packs</sub>
    </td>
    <td align="center" width="50%">
      <img src="docs/screenshot-roles.png" alt="Post-Processing Roles" style="border-radius: 6px;"><br>
      <sub><b>Post-Processing Roles</b> · Auto-polishing, custom roles, and prompt generator</sub>
    </td>
  </tr>
  <tr>
    <td align="center" colspan="2">
      <img src="docs/screenshot-subtitles.png" alt="Subtitle Generation" style="max-width: 78%; border-radius: 6px;"><br>
      <sub><b>Subtitle Generation</b> · Offline batch transcription, LLM polishing, and SRT / TXT export</sub>
    </td>
  </tr>
</table>

## Acknowledgments

Local offline speech recognition engines, model packaging, and forced-alignment support are built on [CapsWriter-Offline](https://github.com/HaujetZhao/CapsWriter-Offline).

## Download & License

Download the standalone Windows 10 2004 / Windows 11 (x64) build from [Releases](https://github.com/ElluIFX/OpenTypeless/releases).

Released under the [GNU General Public License v3.0](LICENSE). Bug reports and feature requests are welcome at [Issues](https://github.com/ElluIFX/OpenTypeless/issues).
