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
When you need polishing, translation, or selection-based editing, invoke custom AI roles with dedicated shortcuts or spoken prefixes — results return directly to your cursor.
</p>

<p align="center">
Includes a batch audio and video subtitle workspace with streaming preview, optional LLM polishing, and SRT / TXT export.
</p>

## Workflow Overview

```mermaid
flowchart LR
    A["Global Hotkey / Mouse Button"] --> B["WASAPI Capture + Passive Status Overlay"]
    B --> C["Local Offline ASR<br/>Qwen3-ASR / Fun-ASR-Nano / SenseVoice / Paraformer"]
    C --> D["Vocabulary Correction"]
    D --> E{"Role Routing"}
    E -->|"Direct Dictation"| F["Focus-Safe Text Delivery<br/>Native / Keystrokes / Clipboard"]
    E -->|"Dedicated Key / Prefix / Auto-Polish"| G["LLM Role Processing<br/>OpenAI / Anthropic / Gemini"]
    G --> F

    H["Audio / Video Queue"] --> I["FFmpeg Decode + Local ASR & Alignment"]
    I --> J["Optional LLM Subtitle Polishing"]
    J --> K["Export SRT / TXT"]
```

## Highlights

- **Fully Local Speech Recognition**: Supports four CapsWriter offline recognition engines with DirectML / Vulkan GPU acceleration, automatic CPU fallback, and in-app model package downloading and importing.
- **Flexible Global Input Bindings**: Single keys, multi-key chords, mouse middle/side buttons, and keyboard-mouse combinations with left/right Ctrl, Alt, and Shift distinction across Hold, Toggle, and Hybrid gestures.
- **Focus-Preserving Status Overlay & Safe Delivery**: A non-activating layered status overlay displays recording state and live microphone level without stealing focus; supports automatic, simulated keystrokes, and clipboard paste with clipboard restoration protection.
- **Customizable Post-Processing Roles**: Built-in auto-polishing plus unlimited custom roles triggered by dedicated shortcuts or spoken prefixes, reading only the context variables referenced in the prompt. Includes an in-place **AI Prompt Generator & Optimizer** with thinking-mode support and silent fallback.
- **Multi-Protocol LLM Services**: Native support for **OpenAI**, **Anthropic**, and **Google Gemini** compatible endpoints with streaming output, latency/throughput metrics, token usage counters, and Windows DPAPI credential encryption.
- **Inline Vocabulary Manager**: Manage preferred terms, aliases, and ordered replacement rules in one list, shared across dictation, subtitles, and role prompts.
- **Offline Subtitle Workspace**: Queue audio and video files for FFmpeg decoding and streaming timestamped transcription, add optional LLM polishing during or after transcription, and export SRT or TXT individually or in bulk.
- **Native WinUI 3 & Built-in Auto-Update**: Light/Dark/System themes, Mica/Acrylic backdrops, English and Simplified Chinese localization, searchable dictation history and statistics, and SHA-256 verified binary updates that preserve your local `Resources/` folder.

## Local Speech Engines

| Engine | Architecture | Acceleration | Timestamps & Alignment |
| --- | --- | --- | --- |
| **Qwen3-ASR** (Default) | ONNX encoder + GGUF decoder (1.7B Q5_K / Q4_K, local 0.6B import) | DirectML / Vulkan / CPU | Isolated `Qwen3-ForcedAligner-0.6B` process |
| **Fun-ASR-Nano** | ONNX encoder + CTC + GGUF decoder | DirectML / Vulkan / CPU | CTC hotwords and native timestamps |
| **SenseVoice-Small** | ONNX + CTC | DirectML / CPU | Language selection, ITN, hotwords, and timestamps |
| **Paraformer** | `sherpa-onnx` + CT-Transformer punctuation | CPU | Native timestamps and automatic punctuation |

## Gestures & Context Variables

### Recording Gestures

| Mode | Start Recording | Stop Recording |
| --- | --- | --- |
| **Hold** | Hold the bound chord for the hold threshold (default `150 ms`) | Release any key; shorter taps pass through normally |
| **Toggle** | Tap and release the bound chord | Tap the same chord again |
| **Hybrid** | Press the full chord to start immediately | Release after holding to stop; release quickly to keep recording and tap again to stop |

### Role Prompt Variables

Context is only captured when its placeholder appears in the role's prompt template:

| Variable | Description |
| --- | --- |
| `{{input}}` | Speech transcript (with the spoken prefix stripped when triggered by prefix) |
| `{{selection}}` | Currently selected text in the target application |
| `{{clipboard}}` | Current text on the system clipboard |
| `{{hotword}}` | Enabled preferred terms from your vocabulary (JSON array) |

## Usage & Updates

- **Download**: Grab `OpenTypeless-<version>-win-x64.zip` from [Releases](https://github.com/ElluIFX/OpenTypeless/releases).
- **Binary-Only Releases**: GitHub Releases distribute the standalone `OpenTypeless.exe` binary and `LICENSE` **without** the `Resources/` directory (speech models, Python runtime, and FFmpeg).
  - When upgrading an existing installation, replace `OpenTypeless.exe` or use **About → Software updates**; your local `Resources/` folder (models, settings, encrypted credentials, and history) remains untouched.
  - To assemble a complete portable directory from source (including `SpeechRuntime`, FFmpeg, and default models), use the build script below.
- **Requirements**: Windows 10 2004 (`10.0.19041`) or Windows 11 x64.

## Building from Source

Requires .NET 10 SDK and PowerShell 7:

```powershell
# Publish standalone Release x64 binary (outputs to artifacts/.build/bundle/OpenTypeless.exe)
dotnet publish src/App/OpenTypeless.csproj -c Release -r win-x64 --disable-build-servers -p:Platform=x64 -p:PublishProfile=win-x64

# Assemble full portable runtime directory (SpeechRuntime, FFmpeg, default models, licenses) and launch
pwsh -File ./scripts/build.ps1

# Verify en-US / zh-CN localization resource parity
pwsh -File ./tests/show-localization.ps1

# Build binary-only release archive and SHA256SUMS.txt
pwsh -File ./scripts/release.ps1 -ExpectedTag v2026.11.30
```

## License

Released under the [GNU General Public License v3.0](LICENSE). Bug reports and feature requests are welcome at [Issues](https://github.com/ElluIFX/OpenTypeless/issues).

> When reporting an issue, open the log folder from **About → Diagnostics** and attach the relevant diagnostic log. Transcripts and credentials are never written to logs, though reviewing files before sharing is always recommended.
