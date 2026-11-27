# OpenTypeless development record

## Product and interaction decisions

The primary task is inserting local speech recognition results into the original focused text field. A single configurable shortcut starts and stops recording. Escape cancels the active session. Recording captures the target identity. A focus change leaves the completed text available in the dashboard. The status window is passive and appears above the primary monitor's work area. Its meter follows captured audio. Its label identifies recognition, role processing, cancellation or delivery.

Typeless documents toggle dictation, filler removal, final self-corrections, and list formatting. Wispr Flow documents cancellation and hands-free entry. Superwhisper documents role prompts and context variables. The editing prompt here is independently written from those observable behaviors. Sources: [Typeless](https://www.typeless.com/help/quickstart/dictate), [Typeless editing](https://www.typeless.com/), [Wispr Flow](https://docs.wisprflow.ai/articles/6391241694-use-flow-hands-free), [Superwhisper](https://superwhisper.com/docs/modes/custom).

Three independent design reviews covered dictation, desktop delivery and offline speech. A second review resolved shortcut conflicts, focus changes, clipboard access and subtitle progress. The main binding defaults to Ctrl+Alt+Space. Each binding owns its keyboard/mouse chord and hold, toggle or hybrid gesture. A scoped matcher observes changes for configured inputs. Check an explicit shortcut role first, then the longest enabled spoken prefix, then polishing, then the default role. Local raw text is available on first launch. A role makes one provider request. Read only context requested by the selected prompt. Keep the latest result in process memory for recovery.

## Interface

Four destinations share a Mica settings window: dictation, roles and providers, vocabulary, and subtitles. Dictation shows the current shortcut and status, the latest result, and aggregate statistics. Roles and providers share one destination because each role selects a provider. Vocabulary holds preferred terms and explicit corrections. File transcription selects media, streams timestamped segments, reports recognized duration, supports cancellation, and exports SRT. Use normal Windows consent for administrator startup and native file dialogs compatible with elevation. Close-to-tray retains the shortcut; the tray provides an explicit quit command.

## Engineering boundaries

- `src/Core` owns persisted settings, aggregate counters, role routing, template expansion, vocabulary and provider protocols. Secrets use Windows user protection.
- `src/Speech` owns local models, platform-independent inference with Vulkan and CPU runtimes, microphone samples, FFmpeg decoding, timestamped results and SRT. The reference installation demonstrates a working DirectML/Vulkan split; a self-contained inference engine also supports clean machines without the reference server. Use a pinned multilingual model with checksum verification.
- `src/App` owns native WinUI presentation, active-session state, global shortcut registrations, safe text delivery and the passive overlay. Keep user-requested context collection scoped to a single command. Use the original focus snapshot when delivering the result.
- Keep models, media, keys and build outputs outside Git. Commit independently reviewable changes. Verify real audio on the installed GPU, provider contracts against controlled HTTP fixtures, and the actual application executable. Record separately what needs physical microphone, another GPU or real credentials.
