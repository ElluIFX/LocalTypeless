using System.Diagnostics;
using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using OpenTypeless.Core;
using OpenTypeless.Desktop;
using OpenTypeless.Speech;

namespace OpenTypeless;

public sealed partial class MainWindow
{
    private sealed class Dictation(AppSettings settings, Guid? roleId, bool preview, int bindingId, TriggerMode mode, long timestamp)
    {
        private float _peakLevel;
        public Guid Id { get; } = Guid.NewGuid();
        public AppSettings Settings { get; } = settings;
        public Guid? RoleId { get; } = roleId;
        public bool Preview { get; } = preview;
        public int BindingId { get; } = bindingId;
        public long StartStamp { get; } = timestamp;
        public RecordingGesture Gesture { get; } = new(mode, settings.HoldThresholdMilliseconds);
        public TargetSnapshot? Target { get; } = preview ? null : TargetSnapshot.Capture();
        public uint ClipboardSequence { get; } = DesktopClipboard.Sequence;
        public MicrophoneRecorder Recorder { get; } = new();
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

    private sealed record RecoverableRole(Guid RoleId, string Input, string Original, string? Selection, string? Clipboard);
    private Dictation? _active;
    private RecoverableRole? _retry;
    private string? _lastText;
    private string _resultStatus = "";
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
            if (_page == "home" && AppWindow.IsVisible &&
                AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized })
                _home.AddAudioLevel(level);
        };
        _home.Record.Click += (_, _) =>
        {
            if (_active is null) BeginRecording(null, preview: true);
            else if (_listening) _ = FinishRecordingAsync();
        };
        _home.Cancel.Click += (_, _) => CancelSession();
        _home.ChangeKey.Click += async (_, _) =>
        {
            var field = new ShortcutField(Settings.Shortcut);
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var body = new StackPanel { Spacing = 12, Children = { field, error } };
            var dialog = new ContentDialog { Title = L10n.Get("Desktop.DictationShortcut"), XamlRoot = DialogRoot, RequestedTheme = Layout.RequestedTheme, Content = body,
                PrimaryButtonText = L10n.Get("Desktop.Save"), CloseButtonText = L10n.Get("Desktop.Cancel") };
            dialog.PrimaryButtonClick += (_, args) =>
            {
                try { SaveSettings(Settings with { Shortcut = field.Value ?? throw new ArgumentException(L10n.Get("Desktop.RecordShortcut")) }); }
                catch (Exception ex) { error.Text = ex.Message; args.Cancel = true; }
            };
            await dialog.ShowAsync();
        };
        _home.Copy.Click += (_, _) => CopyLatestDictation(fromTray: false);
        _home.Retry.Click += async (_, _) => await RetryRoleAsync();
        _home.ManageModel.Click += (_, _) => Nav.SelectedItem = SpeechEntry;
    }

    private void CopyLatestDictation(bool fromTray)
    {
        if (string.IsNullOrWhiteSpace(_lastText)) return;
        var copied = DesktopClipboard.WriteText(_lastText, _hwnd);
        var message = L10n.Get(copied ? "Desktop.ResultCopied" : "Desktop.ClipboardBusy");
        if (fromTray) EndOverlay(message);
        else Inform(message, copied ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
    }

    private void RefreshHome()
    {
        Surface.IsEnabled = _page is not ("roles" or "providers") || _active is null;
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
        _home.GestureTip.Text = Settings.Shortcut.Mode switch
        {
            TriggerMode.Hold => L10n.Get("Desktop.HoldShortcut", Settings.Shortcut),
            TriggerMode.Hybrid => L10n.Get("Desktop.HybridShortcut", Settings.Shortcut),
            _ => L10n.Get("Desktop.ToggleShortcut", Settings.Shortcut)
        };
        _home.Record.Content = L10n.Get(_listening ? "Desktop.FinishRecording" : "Desktop.TryRecording");
        _home.Record.IsEnabled = !_quitting && (_listening || _active is null && !_retrying && readiness is null);
        var canCancel = _active is { Cancel.IsCancellationRequested: false } || _retryCancel is { IsCancellationRequested: false };
        _home.Cancel.Visibility = _active is null && !_retrying ? Visibility.Collapsed : Visibility.Visible;
        _home.Cancel.IsEnabled = canCancel;
        _home.ChangeKey.IsEnabled = _active is null;
        _home.Result.Text = _lastText ?? L10n.Get("Desktop.EmptyDictation");
        _home.ResultStatus.Text = _resultStatus;
        _home.ResultStatus.Visibility = _resultStatus.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _home.Copy.IsEnabled = !string.IsNullOrWhiteSpace(_lastText);
        _tray.CanCopyLatest = _home.Copy.IsEnabled && _active is null && !_retrying;
        _tray.CanCancel = canCancel;
        _tray.CanToggleShortcuts = _active is null && !_retrying && !_capturingKey;
        _tray.ShortcutsPaused = _shortcutsPaused;
        _home.Retry.Visibility = _retry is null ? Visibility.Collapsed : Visibility.Visible;
        _home.Retry.IsEnabled = _active is null && !_retrying;
        _home.Sessions.Text = _totals.Sessions.ToString("N0");
        _home.Words.Text = _totals.Words.ToString("N0");
        var duration = _totals.AudioDuration;
        _home.Duration.Text = duration.TotalMinutes < 1 ? L10n.Get("Desktop.DurationSeconds", (int)duration.TotalSeconds) :
            duration.TotalHours < 1 ? L10n.Get("Desktop.DurationMinutes", (int)duration.TotalMinutes) :
            L10n.Get("Desktop.DurationHours", (int)duration.TotalHours, duration.Minutes);
        var modelState = L10n.Get(modelReady ? "Desktop.ModelReady" :
            _models.IsModelReady(model.Id) ? "Desktop.ModelComponentsMissing" : "Desktop.ModelMissing");
        _home.Model.Text = $"{model.DisplayName} · {modelState}";
        if (_page == "speech") RefreshSettingsModelState();
    }

    private static bool SpeechRuntimeFilesPresent()
    {
        var folder = Path.Combine(PortableResources.DirectoryPath, "SpeechRuntime");
        return File.Exists(Path.Combine(folder, "python.exe")) && File.Exists(Path.Combine(folder, "worker.py"));
    }

    private string? DictationReadinessIssue(bool modelReady)
    {
        if (_modelOperation is not null) return L10n.Get("Desktop.ModelInstalling");
        if (!modelReady) return L10n.Get("Desktop.InstallModel");
        return SpeechRuntimeFilesPresent() ? null : L10n.Get("Desktop.EngineUnavailable");
    }

    private void BeginRecording(Guid? roleId, bool preview, int bindingId = 0, TriggerMode mode = TriggerMode.Toggle, long timestamp = 0)
    {
        if (_active is not null || _quitting || _retrying) return;
        var modelReady = _models.IsReady(Settings.Speech.ModelId, SpeechTask.Dictation);
        if (DictationReadinessIssue(modelReady) is { } issue)
        {
            EndOverlay(issue);
            Inform(_modelOperation is not null ? issue : L10n.Get(modelReady
                ? "Desktop.ExtractSpeechRuntime" : "Desktop.InstallModelBeforeRecording"), InfoBarSeverity.Warning);
            RefreshHome();
            return;
        }
        var session = new Dictation(Settings, roleId, preview, bindingId, mode, timestamp == 0 ? Stopwatch.GetTimestamp() : timestamp);
        _active = session;
        try
        {
            session.Recorder.LevelChanged += session.AccumulateLevel;
            session.Recorder.CaptureEnded += () => DispatcherQueue.TryEnqueue(() =>
            {
                if (_active == session && _listening) _ = FinishRecordingAsync();
            });
            session.Recorder.Start(session.Settings.RecordingDeviceId);
            _listening = true;
            _hotkeys.SetCancelEnabled(CancelKey, true);
            var role = Settings.Roles.FirstOrDefault(r => r.Id == roleId);
            SetPhase(role is null ? L10n.Get("Desktop.Recording") : L10n.Get("Desktop.RecordingRole", role.Name), true);
            var preparationToken = session.Cancel.Token;
            session.Preparation = Task.Run(() => _recognizer.PrepareAsync(session.Settings.Speech, preparationToken), preparationToken);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Failure("dictation.microphone", ex);
            var message = L10n.Get("Desktop.RecordingNotStarted");
            CompleteSession(session, message);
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
        else SetPhase(L10n.Get("Desktop.Cancelling"));
    }

    private async Task FinishRecordingAsync()
    {
        if (!_listening || _active is not { } session) return;
        _listening = false;
        var token = session.Cancel.Token;
        string terminal = L10n.Get("Desktop.DictationEnded");
        try
        {
            SetPhase(L10n.Get(token.IsCancellationRequested ? "Desktop.Cancelling" : "Desktop.Transcribing"));
            var samples = await session.Recorder.StopAsync();
            token.ThrowIfCancellationRequested();
            if (!SpeechWindow.HasSignal(samples))
            {
                terminal = L10n.Get("Desktop.NoSpeech");
                return;
            }
            if (session.Preparation is { } preparation)
            {
                if (!preparation.IsCompleted) SetPhase(L10n.Get("Desktop.PreparingRecognition"));
                await preparation;
                token.ThrowIfCancellationRequested();
                if (_phase != L10n.Get("Desktop.Transcribing"))
                    SetPhase(L10n.Get("Desktop.Transcribing"));
            }
            var options = new SpeechOptions(PreferredTerms: Vocabulary.PreferredTerms(session.Settings.Vocabulary),
                Settings: session.Settings.Speech);
            var spoken = new StringBuilder();
            await foreach (var segment in _recognizer.RecognizeAsync(samples, options, token))
            {
                if (spoken.Length > 0 && NeedsSpace(spoken[^1], segment.Text[0])) spoken.Append(' ');
                spoken.Append(segment.Text);
            }
            token.ThrowIfCancellationRequested();
            if (spoken.Length == 0) { terminal = L10n.Get("Desktop.NoSpeech"); return; }
            var route = RoleRouter.Resolve(session.Settings, spoken.ToString(), session.RoleId);
            string? selection = null, clipboard = null;
            if (route.Role is { } role) SetPhase(L10n.Get("Desktop.ProcessingRole", role.Name));
            if (route.Context.HasFlag(RoleContext.Selection) && session.Target is not null)
                selection = await session.Target.ReadSelectionAsync(token);
            if (route.Context.HasFlag(RoleContext.Clipboard))
                clipboard = DesktopClipboard.ReadText(session.ClipboardSequence);
            var result = await _roles.ProcessAsync(session.Settings, route, selection, clipboard, token);
            token.ThrowIfCancellationRequested();
            if (result.Outcome == RoleOutcome.Failed)
            {
                DiagnosticLog.Write("dictation.role", "failed");
                terminal = L10n.Get("Desktop.RoleFailed");
                _resultStatus = L10n.Get("Desktop.RoleFailedOriginalKept", result.Error);
            }
            else
            {
                TextDeliveryResult? delivery = null;
                if (!session.Preview && session.Target is not null)
                {
                    SetPhase(L10n.Get("Desktop.Delivering"));
                    try
                    {
                        if (selection is null || selection == await session.Target.ReadSelectionAsync(token))
                            delivery = await session.Target.DeliverAsync(result.Text, session.Settings.TextDeliveryMode,
                                session.Settings.ClipboardAfterPaste, token);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        DiagnosticLog.Failure("dictation.delivery", ex);
                        Inform(L10n.Get("Desktop.DeliveryFailed", ex.Message), InfoBarSeverity.Warning);
                    }
                }
                var delivered = delivery is TextDeliveryResult.Delivered or TextDeliveryResult.DeliveredClipboardCleanupFailed;
                if (!delivered) token.ThrowIfCancellationRequested();
                terminal = L10n.Get(session.Preview ? "Desktop.PreviewComplete" :
                    delivered ? "Desktop.ResultDelivered" : "Desktop.ResultKept");
                _resultStatus = delivery switch
                {
                    TextDeliveryResult.DeliveredClipboardCleanupFailed => L10n.Get("Desktop.ClipboardCleanupFailed"),
                    TextDeliveryResult.ClipboardUnavailable => L10n.Get("Desktop.ClipboardPasteUnavailable"),
                    TextDeliveryResult.MultilineUnavailable => L10n.Get("Desktop.KeystrokesMultilineUnavailable"),
                    TextDeliveryResult.TargetNotEditable => L10n.Get("Desktop.DictationTargetNotEditable"),
                    TextDeliveryResult.ModifiersHeld => L10n.Get("Desktop.ModifiersHeld"),
                    _ when session.Preview || delivered => terminal,
                    _ => L10n.Get("Desktop.ResultNotDelivered")
                };
                if (result.Outcome == RoleOutcome.Fallback)
                    _resultStatus = L10n.Get("Desktop.RoleFallback", result.Error, _resultStatus);
            }
            _lastText = result.Text;
            _retry = result.Recovery == RoleRecovery.Retry && route.Role is not null
                ? new(route.Role.Id, route.Input, route.OriginalText, selection, clipboard) : null;
            try { _totals = _statistics.Record(session.Id, result.Text, TimeSpan.FromSeconds(samples.Length / 16000d)); }
            catch (Exception ex) { Inform(L10n.Get("Desktop.StatisticsSaveFailed", ex.Message), InfoBarSeverity.Warning); }
        }
        catch (OperationCanceledException) { terminal = L10n.Get("Desktop.RecordingCancelled"); }
        catch (SpeechRuntimeUnavailableException ex)
        {
            DiagnosticLog.Failure("dictation.runtime", ex);
            terminal = L10n.Get("Desktop.EngineUnavailable");
            Inform(L10n.Get("Desktop.ExtractSpeechRuntime"), InfoBarSeverity.Error);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Failure("dictation.recognition", ex);
            terminal = L10n.Get("Desktop.DictationFailed");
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
            CompleteSession(session, terminal);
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
            if (!role.Enabled || role.Kind == RoleKind.Default && !Settings.DefaultRoleEnabled ||
                role.Kind == RoleKind.Polish && !Settings.PolishEnabled)
            { Inform(L10n.Get("Desktop.EnableRoleBeforeRetry"), InfoBarSeverity.Warning); return; }
            SetPhase(L10n.Get("Desktop.ProcessingRole", role.Name));
            var route = new RoleRoute(role, retry.Input, retry.Original);
            var result = await _roles.ProcessAsync(Settings, route, retry.Selection, retry.Clipboard, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            _lastText = result.Text;
            _resultStatus = result.Error ?? L10n.Get("Desktop.RoleComplete");
            if (result.Recovery != RoleRecovery.Retry) _retry = null;
            EndOverlay(L10n.Get(result.Outcome == RoleOutcome.Processed ? "Desktop.RoleComplete" : "Desktop.RoleFailed"));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        { if (!_quitting) EndOverlay(L10n.Get("Desktop.RecordingCancelled")); }
        catch (Exception ex)
        {
            Inform(ex.Message, InfoBarSeverity.Error);
            if (!_quitting) EndOverlay(L10n.Get("Desktop.RoleFailed"));
        }
        finally
        {
            _retryCancel = null;
            _hotkeys.SetCancelEnabled(CancelKey, false);
            _phase = L10n.Get("Desktop.DictationReady");
            RefreshHome();
        }
    }

    private void SetPhase(string phase, bool recording = false)
    {
        _overlayVersion++;
        _phase = phase;
        _home.SetRecording(recording);
        if (recording) _meterTimer.Start();
        else _meterTimer.Stop();
        _overlay.Show(phase, recording);
        RefreshHome();
    }

    private void CompleteSession(Dictation session, string terminal)
    {
        _listening = false;
        _meterTimer.Stop();
        _active = null;
        _hotkeys.SetCancelEnabled(CancelKey, false);
        _tray.CanCancel = false;
        session.Recorder.Dispose();
        session.Cancel.Dispose();
        _phase = L10n.Get("Desktop.DictationReady");
        _home.SetRecording(false);
        EndOverlay(terminal);
        RefreshHome();
        _ = ReleaseIdleSpeechAsync();
    }

    private async void EndOverlay(string terminal)
    {
        int version = ++_overlayVersion;
        _overlay.Show(terminal, false, false);
        await Task.Delay(1700);
        if (version == _overlayVersion && !_quitting) _overlay.Hide();
    }
}
