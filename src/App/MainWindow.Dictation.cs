using System.Diagnostics;
using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using LocalTypeless.Core;
using LocalTypeless.Desktop;
using LocalTypeless.Speech;

namespace LocalTypeless;

public sealed partial class MainWindow
{
    private sealed class Dictation(AppSettings settings, Guid? roleId, int bindingId, TriggerMode mode, long timestamp, NativeHotkeys hotkeys)
    {
        private float _peakLevel;
        public Guid Id { get; } = Guid.NewGuid();
        public AppSettings Settings { get; } = settings;
        public Guid? RoleId { get; } = roleId;
        public int BindingId { get; } = bindingId;
        public long StartStamp { get; } = timestamp;
        public RecordingGesture Gesture { get; } = new(mode, settings.HoldThresholdMilliseconds);
        public TargetSnapshot? Target { get; } = TargetSnapshot.Capture(hotkeys);
        public uint ClipboardSequence { get; } = DesktopClipboard.Sequence;
        public MicrophoneRecorder Recorder { get; } = new();
        public PlaybackMuteScope? PlaybackMute { get; set; }
        public CancellationTokenSource Cancel { get; } = new();
        public Task? Preparation { get; set; }

        public void AccumulateLevel(float level)
        {
            var peak = Volatile.Read(ref _peakLevel);
            while (level > peak)
            {
                var previous = Interlocked.CompareExchange(ref _peakLevel, level, peak);
                if (previous == peak) return;
                peak = previous;
            }
        }

        public float TakePeak() => Interlocked.Exchange(ref _peakLevel, 0);
    }

    private sealed record RecoverableRole(Guid SessionId, Guid RoleId, string Input, string Original, string? Selection, string? Clipboard);
    private Dictation? _active;
    private RecoverableRole? _retry;
    private DictationDetails? _latestDictation;
    private string _phase = L10n.Get("Desktop.DictationReady");
    private int _overlayVersion;
    private bool _listening;
    private CancellationTokenSource? _retryCancel;
    private bool _retrying => _retryCancel is not null;
    private readonly DispatcherQueueTimer _meterTimer;
    private readonly CancellationTokenSource _closing = new();

    private void SetupHome()
    {
        _meterTimer.Interval = TimeSpan.FromMilliseconds(33);
        _meterTimer.Tick += (_, _) =>
        {
            if (!_listening || _active is not { } session) return;
            var level = session.TakePeak();
            _overlay.SetLevel(level);
            if (CurrentDestination == Destination.Dictation && AppWindow.IsVisible &&
                AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized })
                _home.AddAudioLevel(level);
        };
        var shortcut = new ShortcutField(Settings.DefaultShortcut);
        _home.ShortcutEditor.Content = shortcut;
        shortcut.ValueChanged += () =>
        {
            try
            {
                var key = shortcut.Value;
                if (key != Settings.DefaultShortcut) SaveSettings(Settings with { DefaultShortcut = key });
                _home.ShortcutError.Visibility = Visibility.Collapsed;
            }
            catch (Exception exception)
            {
                shortcut.RestoreValue(Settings.DefaultShortcut);
                _home.ShortcutError.Text = exception.Message;
                _home.ShortcutError.Visibility = Visibility.Visible;
            }
        };
        _home.Cancel.Click += (_, _) => CancelSession();
        _home.QuickAction.Click += (_, _) => OnHeroQuickAction();
        _home.LatestCopy.Click += (_, _) =>
        {
            if (_latestDictation is { Text.Length: > 0 } latest) _home.LatestCopy.CopyText(latest.Text, _hwnd);
        };
        _home.CopyTranscript.Click += (_, _) =>
        {
            if (_latestDictation is { Transcript.Length: > 0 } latest) _home.CopyTranscript.CopyText(latest.Transcript, _hwnd);
        };
        _home.CopySelection.Click += (_, _) =>
        {
            if (_latestDictation is { Selection.Length: > 0 } latest) _home.CopySelection.CopyText(latest.Selection, _hwnd);
        };
        _home.Retry.Click += async (_, _) => await RetryRoleAsync();
        SetupHistory();
    }

    private Action? _heroQuickAction;

    private void OnHeroQuickAction() => _heroQuickAction?.Invoke();

    private void CopyLatestDictation()
    {
        if (_latestDictation is { Text.Length: > 0 } latest) DesktopClipboard.WriteText(latest.Text, _hwnd);
    }

    private void RefreshHome()
    {
        UpdatePageActionState();
        var model = SelectedModel;
        var modelReady = _models.IsReady(model.Id, SpeechTask.Dictation);
        var readiness = DictationReadinessIssue(modelReady);
        var phase = _active is not null || _retrying ? _phase : readiness ??
            (_shortcutsPaused ? L10n.Get("Desktop.ShortcutsPaused") :
                _preparingAtStartup ? L10n.Get("Desktop.PreparingRecognition") : _phase);
        if (_home.State.Text != phase)
        {
            _home.State.Text = phase;
            FrameworkElementAutomationPeer.FromElement(_home.State)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        string? pillText = null;
        bool pillWarning = false;
        _heroQuickAction = null;
        if (_active is null && !_retrying && !_quitting)
        {
            if (readiness is not null)
            {
                pillText = L10n.Get(IsModelTransferBlocking(model.Id, SpeechTask.Dictation)
                    ? "Settings.ModelStatusTransferring"
                    : !modelReady ? "Settings.ModelStatusMissing" : "Desktop.EngineUnavailable");
                pillWarning = true;
                if (!IsModelTransferBlocking(model.Id, SpeechTask.Dictation))
                {
                    _home.QuickAction.Content = L10n.Get("Settings.OpenSpeechSettings");
                    _heroQuickAction = () => ShowDestination(Destination.Speech);
                }
            }
            else if (_shortcutsPaused)
            {
                pillText = L10n.Get("Desktop.ShortcutsPaused");
                pillWarning = true;
                _home.QuickAction.Content = L10n.Get("Settings.ResumeShortcutsAction");
                _heroQuickAction = () => ExecuteTrayCommand(TrayCommand.ToggleShortcuts);
            }
            else if (_preparingAtStartup)
            {
                pillText = L10n.Get("Desktop.OverlayPreparing");
            }
        }
        _home.QuickAction.Visibility = _heroQuickAction is null ? Visibility.Collapsed : Visibility.Visible;
        _home.SetHeroStatus(model.DisplayName, pillText, pillWarning);
        _home.SetShortcutState(Settings.DefaultShortcut is not null);
        _home.ShortcutEditor.IsEnabled = !_quitting && _active is null && !_retrying;
        var canCancel = _active is { Cancel.IsCancellationRequested: false } || _retryCancel is { IsCancellationRequested: false };
        _home.Cancel.Visibility = _active is null && !_retrying ? Visibility.Collapsed : Visibility.Visible;
        _home.Cancel.IsEnabled = canCancel;
        var hasLatest = _latestDictation is { Text.Length: > 0 };
        var canCopyLatest = hasLatest && _active is null && !_retrying && !_quitting;
        _home.LatestCopy.IsEnabled = canCopyLatest;
        _home.CopyTranscript.IsEnabled = _latestDictation is { Transcript.Length: > 0 } && _active is null && !_retrying && !_quitting;
        _home.CopySelection.IsEnabled = _latestDictation is { Selection.Length: > 0 } && _active is null && !_retrying && !_quitting;
        _tray.CanCopyLatest = canCopyLatest;
        _tray.CanCancel = canCancel;
        _tray.CanToggleShortcuts = _active is null && !_retrying && !_capturingKey;
        _tray.ShortcutsPaused = _shortcutsPaused;
        _home.Retry.Visibility = _retry is null ? Visibility.Collapsed : Visibility.Visible;
        _home.Retry.IsEnabled = _active is null && !_retrying;
        _home.Sessions.Text = _totals.Sessions.ToString("N0");
        _home.Words.Text = _totals.Words.ToString("N0");
        var duration = _totals.AudioDuration;
        _home.Duration.Text = DictationView.FormatDuration(duration);
        _home.AverageDuration.Text = _totals.Sessions > 0
            ? DictationView.FormatDuration(TimeSpan.FromTicks(duration.Ticks / _totals.Sessions)) : "—";
        if (CurrentDestination == Destination.Speech) RefreshSettingsModelState();
    }

    private static bool SpeechRuntimeFilesPresent() => ConfigurableSpeechRecognizer.IsNativeRuntimeAvailable();

    private string? DictationReadinessIssue(bool modelReady)
    {
        if (IsModelTransferBlocking(Settings.Speech.ModelId, SpeechTask.Dictation)) return L10n.Get("Desktop.ModelInstalling");
        if (!modelReady) return L10n.Get("Desktop.InstallModel");
        return SpeechRuntimeFilesPresent() ? null : L10n.Get("Desktop.EngineUnavailable");
    }

    private void BeginRecording(Guid? roleId, int bindingId, TriggerMode mode, long timestamp)
    {
        if (_active is not null || _quitting || _retrying) return;
        var modelReady = _models.IsReady(Settings.Speech.ModelId, SpeechTask.Dictation);
        if (DictationReadinessIssue(modelReady) is { } issue)
        {
            var blocking = IsModelTransferBlocking(Settings.Speech.ModelId, SpeechTask.Dictation);
            EndOverlay(L10n.Get(blocking ? "Desktop.OverlayModelInstalling"
                : modelReady ? "Desktop.OverlayRuntimeMissing" : "Desktop.OverlayModelMissing"),
                blocking ? OverlayOutcome.Neutral : OverlayOutcome.Warning);
            Inform(blocking ? issue : L10n.Get(modelReady
                ? "Desktop.ExtractSpeechRuntime" : "Desktop.InstallModelBeforeRecording"), InfoBarSeverity.Warning,
                blocking || !modelReady ? L10n.Get("Settings.OpenSpeechSettings") : null,
                blocking || !modelReady ? () => ShowDestination(Destination.Speech) : null);
            RefreshHome();
            return;
        }
        var session = new Dictation(Settings, roleId, bindingId, mode, timestamp, _hotkeys);
        _active = session;
        ResetSpeechIdleTime();
        try
        {
            session.Recorder.LevelChanged += session.AccumulateLevel;
            session.Recorder.CaptureEnded += () => DispatcherQueue.TryEnqueue(() =>
            {
                if (_active == session && _listening) _ = FinishRecordingAsync();
            });
            var recording = L10n.Get("Desktop.Recording");
            _overlay.Show(recording, listening: true);
            session.Recorder.Start(session.Settings.RecordingDeviceId);
            if (session.Settings.MuteMediaDuringDictation)
                session.PlaybackMute = PlaybackMuteScope.Start(DispatcherQueue);
            _listening = true;
            _hotkeys.SetCancelEnabled(CancelKey, true);
            var role = Settings.Roles.FirstOrDefault(r => r.Id == roleId);
            SetPhase(role is null ? recording : L10n.Get("Desktop.RecordingRole", role.Name), true, recording, showOverlay: false);
            var preparationToken = session.Cancel.Token;
            session.Preparation = Task.Run(() => _recognizer.PrepareAsync(session.Settings.Speech, preparationToken), preparationToken);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Failure("dictation.microphone", ex);
            var message = L10n.Get("Desktop.RecordingNotStarted");
            CompleteSession(session, message, OverlayOutcome.Error);
            _phase = message;
            RefreshHome();
            Inform(L10n.Get("Desktop.MicrophoneUnavailable", ex.Message), InfoBarSeverity.Error);
        }
    }

    private void CancelSession()
    {
        var cancellation = _active?.Cancel ?? _retryCancel;
        if (cancellation is null || cancellation.IsCancellationRequested) return;
        cancellation.Cancel();
        if (_listening) _ = FinishRecordingAsync();
        else
        {
            _overlayVersion++;
            _phase = L10n.Get("Desktop.RecordingCancelled");
            _overlay.Show(_phase, working: false);
            RefreshHome();
        }
    }

    private async Task FinishRecordingAsync()
    {
        if (!_listening || _active is not { } session) return;
        _listening = false;
        var token = session.Cancel.Token;
        string terminal = L10n.Get("Desktop.DictationEnded");
        var terminalOutcome = OverlayOutcome.Neutral;
        string? terminalPreview = null;
        int? terminalDelay = null;
        try
        {
            SetPhase(L10n.Get(token.IsCancellationRequested ? "Desktop.Cancelling" : "Desktop.Transcribing"),
                cancellable: !token.IsCancellationRequested);
            float[] samples;
            try { samples = await session.Recorder.StopAsync(); }
            finally { session.PlaybackMute?.Dispose(); }
            token.ThrowIfCancellationRequested();
            if (!SpeechWindow.HasSignal(samples))
            {
                terminal = L10n.Get("Desktop.NoSpeech");
                return;
            }
            if (session.Preparation is { } preparation)
            {
                if (!preparation.IsCompleted)
                    SetPhase(L10n.Get("Desktop.PreparingRecognition"), overlayText: L10n.Get("Desktop.OverlayPreparing"), cancellable: true);
                await preparation;
                token.ThrowIfCancellationRequested();
                if (_phase != L10n.Get("Desktop.Transcribing"))
                    SetPhase(L10n.Get("Desktop.Transcribing"), cancellable: true);
            }
            var options = new SpeechOptions(PreferredTerms: Vocabulary.PreferredTerms(session.Settings.Vocabulary),
                Settings: session.Settings.Speech);
            var spoken = new StringBuilder();
            var inferenceWatch = Stopwatch.StartNew();
            await foreach (var segment in _recognizer.RecognizeAsync(samples, options, token))
            {
                if (spoken.Length > 0 && NeedsSpace(spoken[^1], segment.Text[0])) spoken.Append(' ');
                spoken.Append(segment.Text);
            }
            inferenceWatch.Stop();
            var inferenceMs = inferenceWatch.ElapsedMilliseconds;
            token.ThrowIfCancellationRequested();
            if (spoken.Length == 0) { terminal = L10n.Get("Desktop.NoSpeech"); return; }
            var route = RoleRouter.Resolve(session.Settings, spoken.ToString(), session.RoleId);
            SelectionRead? selection = null;
            string? clipboard = null;
            if (route.Role is { } role)
                SetPhase(L10n.Get("Desktop.ProcessingRole", role.Name), overlayText: L10n.Get("Desktop.Polishing"), cancellable: true);
            var context = route.Context;
            if (context.HasFlag(RoleContext.Clipboard))
                clipboard = DesktopClipboard.ReadText(session.ClipboardSequence);
            if (context.HasFlag(RoleContext.Selection))
            {
                selection = session.Target is { } target
                    ? await target.ReadSelectionAsync(token)
                    : new(SelectionReadStatus.ForegroundUnavailable);
                DiagnosticLog.Write("dictation.selection", selection.ClipboardInputRevision is null
                    ? selection.Status.ToString() : $"{selection.Status} Clipboard");
            }
            var polishWatch = route.Role is not null ? Stopwatch.StartNew() : null;
            var result = await _roles.ProcessAsync(session.Settings, route, selection?.Text, clipboard, token);
            polishWatch?.Stop();
            long? polishMs = polishWatch?.ElapsedMilliseconds;
            token.ThrowIfCancellationRequested();
            string badge;
            DictationOutcomeTone outcomeTone;
            string? status = null;
            if (result.Outcome == RoleOutcome.Failed)
            {
                DiagnosticLog.Write("dictation.role", "failed");
                terminal = L10n.Get("Desktop.RoleFailed");
                terminalOutcome = OverlayOutcome.Error;
                badge = terminal;
                outcomeTone = DictationOutcomeTone.Error;
                status = L10n.Get("Desktop.RoleFailedOriginalKept", result.Error);
            }
            else
            {
                var forced = session.Settings.TextDeliveryMode == TextDeliveryMode.ForcedKeystrokes;
                var delivery = TextDeliveryResult.TargetUnavailable;
                try
                {
                    if (forced)
                        delivery = await TargetSnapshot.SendForcedKeystrokesAsync(result.Text, token);
                    else if (session.Target is not null)
                        delivery = await session.Target.DeliverAsync(result.Text, session.Settings.TextDeliveryMode,
                            session.Settings.ClipboardAfterPaste, session.Settings.PasteShortcut, token, selection);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    DiagnosticLog.Failure("dictation.delivery", ex);
                    delivery = TextDeliveryResult.Rejected;
                    if (!forced) Inform(L10n.Get("Desktop.DeliveryFailed", ex.Message), InfoBarSeverity.Warning);
                }
                var delivered = delivery is TextDeliveryResult.Delivered or TextDeliveryResult.DeliveredClipboardCleanupFailed;
                if (delivered && session.Settings.PostDeliveryKey is { } postKey)
                {
                    await Task.Delay(35, token);
                    NativeInput.SendKeyChord(postKey);
                }
                if (!delivered && delivery != TextDeliveryResult.DeliveryUnconfirmed) token.ThrowIfCancellationRequested();
                if (!delivered) DiagnosticLog.Write("dictation.delivery", $"{session.Settings.TextDeliveryMode} {delivery}");
                if (forced)
                {
                    terminal = L10n.Get(delivered ? "Desktop.ResultKeystrokesSent" : "Desktop.DictationEnded");
                    terminalOutcome = delivered ? OverlayOutcome.Success : OverlayOutcome.Neutral;
                    terminalDelay = 850;
                    badge = terminal;
                    outcomeTone = delivered ? DictationOutcomeTone.Success : DictationOutcomeTone.Neutral;
                }
                else
                {
                    terminal = L10n.Get(delivered ? "Desktop.ResultDelivered" : "Desktop.OverlayInputFailed");
                    terminalOutcome = delivered ? OverlayOutcome.Success : OverlayOutcome.InputFailed;
                    terminalPreview = delivered ? null : result.Text;
                    terminalDelay = delivered ? 850 : session.Settings.InputFailureOverlaySeconds * 1000;
                    badge = L10n.Get(delivered ? "Desktop.ResultDelivered" : "Desktop.ResultInputFailed");
                    outcomeTone = delivery == TextDeliveryResult.Delivered ? DictationOutcomeTone.Success : DictationOutcomeTone.Warning;
                    status = delivery switch
                    {
                        TextDeliveryResult.DeliveredClipboardCleanupFailed => L10n.Get("Desktop.ClipboardCleanupFailed"),
                        TextDeliveryResult.ClipboardUnavailable => L10n.Get("Desktop.ClipboardPasteUnavailable"),
                        TextDeliveryResult.SelectionUnavailable => L10n.Get("Desktop.DictationSelectionUnavailable"),
                        TextDeliveryResult.MultilineUnavailable => L10n.Get("Desktop.KeystrokesMultilineUnavailable"),
                        TextDeliveryResult.TargetNotEditable => L10n.Get("Desktop.DictationTargetNotEditable"),
                        TextDeliveryResult.TargetUnavailable => L10n.Get("Desktop.DictationTargetUnavailable"),
                        TextDeliveryResult.FocusChanged or TextDeliveryResult.AccessibilityFocusChanged or TextDeliveryResult.InputChanged
                            => L10n.Get("Desktop.DictationFocusChanged"),
                        TextDeliveryResult.DeliveryUnconfirmed => L10n.Get("Desktop.DictationDeliveryUnconfirmed"),
                        TextDeliveryResult.InputRejected => L10n.Get("Desktop.DictationInputRejected"),
                        TextDeliveryResult.ModifiersHeld => L10n.Get("Desktop.ModifiersHeld"),
                        _ when delivered => null,
                        _ => L10n.Get("Desktop.ResultNotDelivered")
                    };
                }
            }
            var duration = TimeSpan.FromSeconds(samples.Length / 16000d);
            var runtime = _recognizer.LastRuntime;
            _latestDictation = new(DateTimeOffset.UtcNow, duration, route.OriginalText, selection?.Text, route.Role?.Name,
                result.Text, result.Outcome == RoleOutcome.Processed, badge, outcomeTone, status, inferenceMs, polishMs,
                runtime?.RequestedBackend, runtime?.Trace?.ActualBackend ?? runtime?.Backend,
                runtime?.UsedAccelerationFallback == true, runtime?.FallbackReason);
            _home.ShowDetails(_latestDictation);
            _retry = result.Recovery == RoleRecovery.Retry && route.Role is not null
                ? new(session.Id, route.Role.Id, route.Input, route.OriginalText, selection?.Text, clipboard) : null;
            try { _totals = _statistics.Record(session.Id, result.Text, duration); }
            catch (Exception ex) { Inform(L10n.Get("Desktop.StatisticsSaveFailed", ex.Message), InfoBarSeverity.Warning); }
            await SaveHistoryAsync(session.Id, result.Text);
        }
        catch (OperationCanceledException) { terminal = L10n.Get("Desktop.RecordingCancelled"); terminalOutcome = OverlayOutcome.Neutral; terminalDelay = 850; }
        catch (SpeechRuntimeUnavailableException ex)
        {
            DiagnosticLog.Failure("dictation.runtime", ex);
            terminal = L10n.Get("Desktop.EngineUnavailable");
            terminalOutcome = OverlayOutcome.Error;
            Inform(L10n.Get("Desktop.ExtractSpeechRuntime"), InfoBarSeverity.Error);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Failure("dictation.recognition", ex);
            terminal = L10n.Get("Desktop.DictationFailed");
            terminalOutcome = OverlayOutcome.Error;
            Inform(L10n.Get("Desktop.DictationFailedDetail", ex.Message), InfoBarSeverity.Error);
        }
        finally
        {
            if (session.Preparation is { } pending)
            {
                if (!pending.IsCompleted) session.Cancel.Cancel();
                try { await pending; }
                catch (Exception) { /* The recording path reports preparation failures. */ }
            }
            CompleteSession(session, terminal, terminalOutcome,
                terminalOutcome == OverlayOutcome.InputFailed ? terminalPreview : null, terminalDelay);
        }
    }

    private static bool NeedsSpace(char previous, char next) => previous < 0x3000 && next < 0x3000 &&
        !char.IsWhiteSpace(previous) && !char.IsPunctuation(next);

    private async Task RetryRoleAsync()
    {
        if (_retry is not { } retry || _active is not null || _retrying) return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        _retryCancel = cancellation;
        _hotkeys.SetCancelEnabled(CancelKey, true);
        try
        {
            var role = Settings.Roles.Find(r => r.Id == retry.RoleId);
            if (role is null) { Inform(L10n.Get("Desktop.RoleDeleted"), InfoBarSeverity.Warning); return; }
            if (!role.Enabled)
            { Inform(L10n.Get("Desktop.EnableRoleBeforeRetry"), InfoBarSeverity.Warning); return; }
            SetPhase(L10n.Get("Desktop.ProcessingRole", role.Name), overlayText: L10n.Get("Desktop.Polishing"), cancellable: true);
            var route = new RoleRoute(role, retry.Input, retry.Original);
            var polishWatch = Stopwatch.StartNew();
            var result = await _roles.ProcessAsync(Settings, route, retry.Selection, retry.Clipboard, cancellation.Token);
            polishWatch.Stop();
            cancellation.Token.ThrowIfCancellationRequested();
            var status = L10n.Get(result.Outcome == RoleOutcome.Processed ? "Desktop.PreviewComplete" : "Desktop.RoleFailed");
            if (_latestDictation is { } latest)
            {
                _latestDictation = latest with
                {
                    Role = role.Name,
                    Text = result.Text,
                    Polished = result.Outcome == RoleOutcome.Processed,
                    BadgeText = status,
                    Tone = result.Outcome == RoleOutcome.Processed ? DictationOutcomeTone.Success : DictationOutcomeTone.Error,
                    NoticeText = result.Error,
                    PolishMs = polishWatch.ElapsedMilliseconds
                };
                _home.ShowDetails(_latestDictation);
            }
            if (result.Recovery != RoleRecovery.Retry) _retry = null;
            if (result.Outcome == RoleOutcome.Processed) await SaveHistoryAsync(retry.SessionId, result.Text, replace: true);
            EndOverlay(status, result.Outcome == RoleOutcome.Processed ? OverlayOutcome.Success : OverlayOutcome.Error);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        { if (!_quitting) EndOverlay(L10n.Get("Desktop.RecordingCancelled"), delayMilliseconds: 850); }
        catch (Exception ex)
        {
            Inform(ex.Message, InfoBarSeverity.Error);
            if (!_quitting) EndOverlay(L10n.Get("Desktop.RoleFailed"), OverlayOutcome.Error);
        }
        finally
        {
            _retryCancel = null;
            _hotkeys.SetCancelEnabled(CancelKey, false);
            _phase = L10n.Get("Desktop.DictationReady");
            RefreshHome();
            ShowPendingOnboarding();
        }
    }

    private void SetPhase(string phase, bool recording = false, string? overlayText = null, bool showOverlay = true,
        bool cancellable = false)
    {
        _overlayVersion++;
        _phase = phase;
        _home.SetRecording(recording);
        if (recording) _meterTimer.Start();
        else _meterTimer.Stop();
        if (showOverlay)
            _overlay.Show(overlayText ?? phase, recording, cancellable: cancellable);
        RefreshHome();
    }

    private void CompleteSession(Dictation session, string terminal, OverlayOutcome outcome = OverlayOutcome.Neutral,
        string? preview = null, int? delayMilliseconds = null)
    {
        _listening = false;
        _meterTimer.Stop();
        _active = null;
        _hotkeys.SetCancelEnabled(CancelKey, false);
        _tray.CanCancel = false;
        session.PlaybackMute?.Dispose();
        session.Recorder.Dispose();
        session.Cancel.Dispose();
        _phase = L10n.Get("Desktop.DictationReady");
        _home.SetRecording(false);
        EndOverlay(terminal, outcome, preview, delayMilliseconds);
        RefreshHome();
        ScheduleSpeechRelease();
        ShowPendingOnboarding();
    }

    private async void EndOverlay(string terminal, OverlayOutcome outcome = OverlayOutcome.Neutral,
        string? preview = null, int? delayMilliseconds = null)
    {
        int version = ++_overlayVersion;
        var waitForPointer = preview is not null;
        _overlay.Show(terminal, working: false, outcome: outcome, preview: preview);
        var delay = delayMilliseconds ?? (outcome == OverlayOutcome.Success ? 850 : 1400);
        await Task.Delay(delay);
        while (version == _overlayVersion && !_quitting && waitForPointer && _overlay.IsPointerOver())
            await Task.Delay(50);
        if (version == _overlayVersion && !_quitting) _overlay.Hide();
    }
}
