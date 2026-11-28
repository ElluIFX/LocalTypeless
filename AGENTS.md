# OpenTypeless development record

## Product and interaction decisions

The primary task is inserting local speech recognition results into the original focused text field. Each recording belongs to the binding that started it. Escape cancels the active session. Recording captures the target identity. A focus change leaves the completed text available in the dashboard. The passive status window appears near the bottom of the primary monitor's work area. Its meter follows captured audio. Its label identifies recognition, role processing, cancellation or delivery.

Typeless documents toggle dictation, filler removal, final self-corrections and list formatting. Wispr Flow documents cancellation and hands-free entry. The editing prompt is independently written from these observable behaviors. Each role uses the context variables specified in the PRD. [Typeless](https://www.typeless.com/help/quickstart/dictate), [Typeless editing](https://www.typeless.com/), [Wispr Flow](https://docs.wisprflow.ai/articles/6391241694-use-flow-hands-free).

Three independent design reviews covered dictation, desktop delivery and offline speech. A second review resolved shortcut conflicts, focus changes, clipboard access and subtitle progress. The main binding defaults to Ctrl+Alt+Space. Each binding owns its keyboard/mouse chord and hold, toggle or hybrid gesture. A scoped matcher observes changes for configured inputs. Check an explicit shortcut role first, then the longest enabled spoken prefix, then polishing, then the default role. Local raw text is available on first launch. A role makes one provider request. Read only context requested by the selected prompt. Keep the latest result in process memory for recovery.

## Interface and localization

The window has separate destinations for dictation, roles and providers, vocabulary, subtitles, speech recognition, general settings and about. Speech recognition owns the model, decoder parameters, model files and actual inference backend. General settings owns appearance, language, input devices, text delivery, shortcuts and application lifecycle. A binding owns its keyboard or mouse chord and recording mode. The hybrid threshold defaults to 350 ms. Closing defaults to hiding the window in the notification area. Read the Windows login task as the source of truth for startup.

Keep English and Simplified Chinese resource keys and composite format arguments in sync. OpenTypeless.Core provides the shared ResourceManager lookup for WinUI, native menu labels, dialogs, errors and first-run roles. On startup the app resolves the stored language or Windows preferences before constructing the views. Persisted names, prompts, trigger phrases and vocabulary belong to the user. Glance's SettingsWindow grouping, bilingual lookup, native acrylic, session-resume handling and package verification informed these choices.

Use Glance's settings registry, App.xaml and SettingsWindow as the reference for separating settings by function, consistent action layouts, short secondary descriptions and dedicated about content. Reuse WinUI control styles and stretch dialog and expander content to the form width. Provide Light, Dark and High Contrast rendering. Use strong headings with a font matched to the UI language. A passive surface preserves the foreground editor, uses device-independent geometry and renders a complete first frame before showing. Glance's settings rebuild, backdrop and focus fixes are recorded in commits `a70c201`, `44ed582`, `49fe183`, `cdf74d8` and `eac0253`.

## Engineering boundaries

- `src/Core` owns settings, current-user DPAPI credentials, counters, role routing, vocabulary, localization and compatible provider protocols.
- `src/Speech` owns model installation and integrity, microphone samples, media decoding, recognition scheduling, timestamped results and SRT. `src/SpeechWorker` runs the four CapsWriter engines with portable Python and communicates with the application over process pipes. Qwen file subtitles require the separate ForcedAligner. Fun and SenseVoice provide CTC timestamps. Paraformer uses its native timestamps and CT-Transformer punctuation.
- `src/App` owns WinUI, global chord matching, session state, the passive overlay and delivery to the original focused control. Never log captured speech, key sequences, clipboard contents, prompts or credentials. Reset held-key state after session unlock or power resume. Keep the hook callback short and wait on the native message queue when idle.
- Keep models, audio, credentials and build outputs outside Git. Run application and functional checks in Windows Sandbox. Use a private guest clipboard for editor tests. Preserve the user's host desktop.

## Build and verification

Build with `dotnet build OpenTypeless.slnx -c Debug`. PowerShell 7 `./scripts/publish.ps1` produces the x64 executable and its adjacent `Resources` directory as well as the ZIP. The executable embeds the compiled XAML, PRI, English/Chinese resources, WinUI and .NET. Its first launch extracts a private runtime cache. Resolve writable paths from the executable's directory. `Resources/Config` holds settings, statistics, current-user protected credentials and rotating diagnostic logs.

The bundled weights are Qwen3-ASR-1.7B Q5_K and Qwen3-ForcedAligner-0.6B. The assembler verifies the six weight files before including them and preserves local configuration and supplementary models when replacing an installation. `scripts/build-speech-runtime.ps1` takes the CapsWriter 2.6 installation and a pinned CPython embeddable distribution. Rebuild the local media tools with MinGW-w64 and NASM using `scripts/build-ffmpeg.sh`. The publish script accepts `-ModelsDirectory`, `-FFmpegPath` and `-CapsWriterPath`.

## Verification policy

One successful manual check or regression check in Windows Sandbox is sufficient to accept a function or feature. The `tests/` directory may hold manually invoked helpers and batch scripts for operating the application, inspecting results or collecting evidence. Only add or run unit tests, automated test suites or recurring test runs when the user explicitly requests them. Use the published executable for UI work and keep the host desktop available to its user. The acceptance criteria are in [PRD.md](PRD.md) and [验收标准.md](验收标准.md).

## Coverage

- Real Mandarin audio exercised Qwen3-ASR-1.7B Q5_K and Q4_K, Fun-ASR-Nano, SenseVoice and Paraformer with punctuation. Qwen's separate aligner produced media timestamps. The compatible third-party Qwen3-ASR-0.6B import also produced three timed cues in Windows Sandbox. Record the source of this additional conversion separately from the CapsWriter release assets.
- Real inference on the available AMD hardware exercised DirectML/Vulkan and the CPU path. The OpenAI and Anthropic protocol checks used controlled HTTP responses. NVIDIA hardware and live hosted API credentials remain unverified.
- Controlled callback input in the guest exercised keyboard/mouse chords, repeated presses, simulated unlock and resume notifications, real hook reinstallation and diagnostic output. Native edit and private clipboard checks cover Unicode replacement, safe restoration and rejecting a changed focused field. Mixed mouse chords should be completed by pressing the mouse button last. Unmodified printable chord prefixes may reach the foreground editor.
- Chromium 158 and Electron 34 in the isolated guest each accepted a trusted multiline paste into the selected text. Reading the browser DOM confirmed the exact replacement and no additional paste after switching to another textarea in the same window. The guest clipboard was restored. A background guest run with the packaged Qwen, ffprobe and FFmpeg used DirectML and Vulkan and emitted its first cue at 3.298 seconds for the delayed fixture.
- The release UI exported three cues from the Mandarin fixture. English and Simplified Chinese launches retained the selected theme and material. The settling overlay changed zero pixels outside its capsule bounds and dismissal restored every pixel in the capture. A guest fixture supplied synthetic levels for the meter and checked recording, recognition and role-processing states.
- Cancelling an active Paraformer import preserved both installed file hashes. Retrying the import and installing its punctuation model restored readiness for dictation and subtitles. The local installation holds eight verified model packs. The distribution ZIP contains the default Qwen recognizer and its aligner.
