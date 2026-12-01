using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using LocalTypeless.Core;
using LocalTypeless.Desktop;
using LocalTypeless.Speech;

namespace LocalTypeless;

public sealed partial class MainWindow
{
    private static readonly (int LimitSeconds, int PauseMilliseconds, string LabelKey)[] SegmentPresets =
    [
        (6, 450, "Desktop.LiveShortestSegments"),
        (7, 575, "Desktop.LiveShortSegments"),
        (8, 700, "Desktop.LiveBalancedPace"),
        (12, 1000, "Desktop.LiveLongSegments"),
        (20, 1500, "Desktop.LiveLongestSegments")
    ];
    private static readonly (LivePolishPace Pace, int Count, int Seconds, int Context, string LabelKey)[] PolishPresets =
    [
        (LivePolishPace.Context, 5, 8, 8, "Desktop.LiveContextFirst"),
        (LivePolishPace.PreferContext, 4, 6, 6, "Desktop.LivePreferContext"),
        (LivePolishPace.Balanced, 3, 4, 4, "Desktop.LiveBalancedPace"),
        (LivePolishPace.PreferSpeed, 2, 2, 3, "Desktop.LivePreferSpeed"),
        (LivePolishPace.Speed, 1, 0, 2, "Desktop.LiveSpeedFirst")
    ];

    private readonly LiveTranscriptionView _liveView = new();
    private readonly List<LiveTranscriptRow> _liveRows = [];
    private readonly DispatcherQueueTimer _liveTimer;
    private readonly DispatcherQueueTimer _liveCaptionTimer;
    private readonly DispatcherQueueTimer _livePreferencesTimer;
    private LiveTranscriptionSettings _liveOptions = new();
    private LiveSession? _liveSession;
    private string? _liveDraft;
    private bool _savingLiveTranscript;
    private bool _livePreferencesReady;
    private bool IsLiveBusy => _liveSession is not null;

    private void SetupLiveTranscription()
    {
        _liveOptions = Settings.LiveTranscription;
        (LiveAudioSource Source, string Key)[] sources =
        [
            (LiveAudioSource.System, "Desktop.LiveSystemAudio"),
            (LiveAudioSource.Microphone, "Desktop.LiveMicrophone"),
            (LiveAudioSource.Mixed, "Desktop.LiveMixedAudio")
        ];
        foreach (var (source, key) in sources)
            _liveView.SourceChoice.Items.Add(new ComboBoxItem { Tag = source, Content = L10n.Get(key) });
        SelectInputOption(_liveView.SourceChoice, _liveOptions.Source);
        _liveView.SegmentChoice.Maximum = SegmentPresets.Length - 1;
        _liveView.SegmentChoice.Value = Enumerable.Range(0, SegmentPresets.Length).MinBy(index =>
            Math.Abs(SegmentPresets[index].LimitSeconds - _liveOptions.SegmentLimitSeconds) * 100 +
            Math.Abs(SegmentPresets[index].PauseMilliseconds - _liveOptions.SegmentPauseMilliseconds));
        _liveView.TimestampsToggle.IsChecked = _liveOptions.ShowTimestamps;
        _liveView.PolishToggle.IsOn = _liveOptions.Polish;
        _liveView.PaceChoice.Maximum = PolishPresets.Length - 1;
        _liveView.PaceChoice.Value = FindPolishPreset(_liveOptions.PolishPace);
        _liveView.TranslateToggle.IsOn = _liveOptions.Translate;
        _liveView.TranslationLanguageBox.Text = _liveOptions.TranslationLanguage;
        _liveView.CaptionsToggle.IsOn = _liveOptions.CaptionOverlay;
        var captionLinger = _liveView.CaptionLinger;
        captionLinger.Value = _liveOptions.CaptionLingerSeconds;
        _liveView.CaptionSegments.Value = _liveOptions.CaptionSegments;
        _liveView.CaptionOpacity.Value = _liveOptions.CaptionOpacity;
        _liveView.CaptionFontSize.Value = _liveOptions.CaptionFontSize;
        _liveView.CaptionWidth.Value = _liveOptions.CaptionWidth;

        _liveView.SourceChoice.SelectionChanged += (_, _) => UpdateLivePreferences();
        _liveView.SegmentChoice.ValueChanged += (_, _) => UpdateLivePreferences(segmentationChanged: true);
        _liveView.TimestampsToggle.Checked += (_, _) => UpdateLivePreferences();
        _liveView.TimestampsToggle.Unchecked += (_, _) => UpdateLivePreferences();
        _liveView.PolishToggle.Toggled += (_, _) => UpdateLivePreferences();
        _liveView.PaceChoice.ValueChanged += (_, _) => UpdateLivePreferences();
        _liveView.TranslateToggle.Toggled += (_, _) => UpdateLivePreferences();
        _liveView.TranslationLanguageBox.LostFocus += (_, _) => UpdateLivePreferences();
        _liveView.TranslationLanguageBox.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Enter) UpdateLivePreferences();
        };
        _liveView.CaptionsToggle.Toggled += (_, _) => UpdateLivePreferences();
        captionLinger.ValueChanged += (_, args) =>
        {
            if (!double.IsFinite(args.NewValue)) return;
            UpdateLivePreferences();
            captionLinger.Value = _liveOptions.CaptionLingerSeconds;
        };
        captionLinger.LostFocus += (_, _) =>
        {
            if (double.IsNaN(captionLinger.Value)) captionLinger.Value = _liveOptions.CaptionLingerSeconds;
        };
        _liveView.CaptionSegments.ValueChanged += (_, _) => UpdateLivePreferences();
        _liveView.CaptionOpacity.ValueChanged += (_, _) => UpdateLivePreferences();
        _liveView.CaptionFontSize.ValueChanged += (_, _) => UpdateLivePreferences();
        _liveView.CaptionWidth.ValueChanged += (_, _) => UpdateLivePreferences();

        _liveView.StartStop.Click += (_, _) =>
        {
            UpdateLivePreferences();
            if (_liveSession is { } session)
            {
                session.StopCapture.Cancel();
                RefreshLiveTranscription();
            }
            else _ = RunLiveTranscriptionAsync();
        };
        _liveView.ExportText.Click += (_, _) => DispatcherQueue.TryEnqueue(() => _ = ExportLiveTranscriptAsync(SubtitleFormat.Text));
        _liveView.ExportSrt.Click += (_, _) => DispatcherQueue.TryEnqueue(() => _ = ExportLiveTranscriptAsync(SubtitleFormat.SubRip));
        _liveTimer.Interval = TimeSpan.FromMilliseconds(50);
        _liveTimer.Tick += (_, _) => UpdateLiveSession();
        _liveCaptionTimer.IsRepeating = false;
        _liveCaptionTimer.Tick += (_, _) => RefreshLiveCaption();
        _livePreferencesTimer.IsRepeating = false;
        _livePreferencesTimer.Interval = TimeSpan.FromMilliseconds(350);
        _livePreferencesTimer.Tick += (_, _) => SaveLivePreferences();
        _livePreferencesReady = true;
        RefreshLiveTranscription();
    }

    private static int FindPolishPreset(LivePolishPace pace)
    {
        var index = Array.FindIndex(PolishPresets, preset => preset.Pace == pace);
        return index >= 0 ? index : PolishPresets.Length / 2;
    }

    private void UpdateLivePreferences(bool segmentationChanged = false)
    {
        if (!_livePreferencesReady || _quitting) return;
        var linger = _liveView.CaptionLinger.Value;
        var options = _liveOptions with
        {
            Source = _liveView.SourceChoice.SelectedItem is ComboBoxItem { Tag: LiveAudioSource source } ? source : _liveOptions.Source,
            ShowTimestamps = _liveView.TimestampsToggle.IsChecked == true,
            Polish = _liveView.PolishToggle.IsOn,
            PolishPace = PolishPresets[(int)_liveView.PaceChoice.Value].Pace,
            Translate = _liveView.TranslateToggle.IsOn,
            TranslationLanguage = _liveView.TranslationLanguageBox.Text,
            CaptionOverlay = _liveView.CaptionsToggle.IsOn,
            CaptionLingerSeconds = double.IsFinite(linger) ? (int)Math.Round(linger) : _liveOptions.CaptionLingerSeconds,
            CaptionSegments = (int)_liveView.CaptionSegments.Value,
            CaptionOpacity = (int)_liveView.CaptionOpacity.Value,
            CaptionFontSize = (int)_liveView.CaptionFontSize.Value,
            CaptionWidth = (int)_liveView.CaptionWidth.Value
        };
        if (segmentationChanged)
        {
            var preset = SegmentPresets[(int)_liveView.SegmentChoice.Value];
            options = options with { SegmentLimitSeconds = preset.LimitSeconds, SegmentPauseMilliseconds = preset.PauseMilliseconds };
        }
        if (options == _liveOptions) return;
        if (!options.Polish && _liveSession is { } session) CancelLivePolish(session);
        _liveOptions = options;
        _livePreferencesTimer.Stop();
        _livePreferencesTimer.Start();
        RefreshLiveTranscription();
        RefreshLiveCaption();
    }

    private void SaveLivePreferences()
    {
        _livePreferencesTimer.Stop();
        if (_liveOptions != Settings.LiveTranscription)
            ChangeSetting(Settings with { LiveTranscription = _liveOptions });
    }

    private string? LiveStartIssue()
    {
        if (_quitting || _capturingKey || _onboardingDialog is not null || _active is not null || _retrying || _fileCancel is not null)
            return L10n.Get("Desktop.LiveOtherTaskActive");
        return DictationReadinessIssue(_models.IsReady(Settings.Speech, SpeechTask.Dictation));
    }

    private void RefreshLiveTranscription()
    {
        if (!_livePreferencesReady) return;
        var session = _liveSession;
        var active = session is not null;
        var stopping = session?.StopCapture.IsCancellationRequested == true;
        var state = stopping ? "Desktop.LiveFinishing" : active
            ? session!.ElapsedSamples > 0 ? "Desktop.LiveListening" : "Desktop.LivePreparing"
            : _liveRows.Count > 0 ? "Desktop.LiveFinished" : "Desktop.LiveReady";
        var segment = SegmentPresets[(int)_liveView.SegmentChoice.Value];
        var segmentLabel = segment.LimitSeconds == _liveOptions.SegmentLimitSeconds && segment.PauseMilliseconds == _liveOptions.SegmentPauseMilliseconds
            ? segment.LabelKey : "Desktop.LiveCustomPace";
        var polishLabel = PolishPresets[FindPolishPreset(_liveOptions.PolishPace)].LabelKey;
        _liveView.DisplayOptions(_liveOptions, FindSubtitlePolishService(Settings) is not null, segmentLabel, polishLabel);
        _liveView.SetState(L10n.Get(state), active, stopping, active ? null : LiveStartIssue());
        UpdateLiveExport();
    }

    private async Task RunLiveTranscriptionAsync()
    {
        if (_liveSession is not null || LiveStartIssue() is not null) return;
        var settings = Settings;
        var liveOptions = _liveOptions;
        using var session = new LiveSession(settings.Speech, settings.Vocabulary, _closing.Token);
        _liveSession = session;
        _liveRows.Clear();
        _liveDraft = null;
        _liveView.ResetTranscript();
        _overlayVersion++;
        _overlay.Hide();
        DiscardPendingRecording();
        ResetSpeechIdleTime();
        StartupShortcuts();
        RefreshLiveTranscription();
        RefreshHome();
        RefreshSubtitleActions();
        _liveTimer.Start();
        try
        {
            var options = new SpeechOptions(PreferredTerms: Vocabulary.PreferredTerms(settings.Vocabulary), Settings: settings.Speech);
            var capture = LiveAudioCapture.ReadAsync(liveOptions.Source, settings.RecordingDeviceId, session.StopCapture.Token);
            var transcriber = new LiveTranscriber(_recognizer, liveOptions);
            await Task.Run(() => transcriber.TranscribeAsync(capture, options, session.Updates.Enqueue,
                session.ObserveFrame, session.Lifetime.Token));
        }
        catch (OperationCanceledException) when (session.Lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            DiagnosticLog.Write("live.capture", error.GetType().Name);
            if (!_quitting)
                _liveView.Inform(error is IOException ? error.Message : L10n.Get("Desktop.LiveCaptureFailed"), InfoBarSeverity.Error);
        }
        finally
        {
            session.StopCapture.Cancel();
            _liveTimer.Stop();
            try
            {
                if (!_quitting)
                {
                    DrainLiveUpdates(session);
                    _liveView.ClearDraft();
                    _liveDraft = null;
                    RefreshLiveCaption();
                    _liveView.SetLevel(TimeSpan.FromSeconds((double)session.ElapsedSamples / LiveAudioCapture.SampleRate), 0, 0);
                    RefreshLiveTranscription();
                }
                await FinishLivePolishAsync(session);
            }
            finally
            {
                _liveCaptionTimer.Stop();
                _overlay.Hide();
                _liveSession = null;
                if (!_quitting)
                {
                    StartupShortcuts();
                    RefreshLiveTranscription();
                    RefreshHome();
                    RefreshSubtitleActions();
                    ScheduleSpeechRelease();
                    ShowPendingOnboarding();
                }
            }
        }
    }

    private void UpdateLiveSession()
    {
        if (_liveSession is not { } session) return;
        var elapsed = session.ElapsedSamples;
        if (elapsed > 0 && !session.FirstFrameShown)
        {
            session.FirstFrameShown = true;
            RefreshLiveTranscription();
        }
        _liveView.SetLevel(TimeSpan.FromSeconds((double)elapsed / LiveAudioCapture.SampleRate),
            session.MicrophoneLevel, session.SystemLevel);
        DrainLiveUpdates(session);
        TryStartLivePolish(session, flush: false);
    }

    private void DrainLiveUpdates(LiveSession session)
    {
        var changed = false;
        while (session.Updates.TryDequeue(out var update))
        {
            changed = true;
            if (update.Segment is { } segment)
                update = update with { Segment = segment with { Text = Vocabulary.Apply(segment.Text, session.Vocabulary) } };
            if (update.Segment is { Text.Length: 0 }) update = update with { Segment = null };
            if (update.Segment is { } caption && (update.IsFinal || caption.Text != _liveDraft))
            {
                var now = Stopwatch.GetTimestamp();
                if (session.CaptionUpdatedAt == 0 ||
                    Stopwatch.GetElapsedTime(session.CaptionUpdatedAt, now).TotalSeconds >= _liveOptions.CaptionLingerSeconds)
                    session.FirstCaptionRow = _liveRows.Count;
                session.CaptionUpdatedAt = now;
            }
            _liveDraft = update.IsFinal ? null : update.Segment?.Text;
            if (_liveView.ApplyUpdate(update, _liveOptions.ShowTimestamps) is not { } finalized) continue;
            if (_liveOptions.Polish && FindSubtitlePolishService(Settings) is not null)
            {
                if (session.PendingPolish.Count == 24) session.PendingPolish.Dequeue().Row.PolishPending = false;
                finalized.PolishPending = true;
                session.PendingPolish.Enqueue(new PendingLivePolish(finalized, _liveRows.Count, Stopwatch.GetTimestamp()));
            }
            _liveRows.Add(finalized);
        }
        if (!changed) return;
        RefreshLiveCaption();
        UpdateLiveExport();
    }

    private void RefreshLiveCaption()
    {
        _liveCaptionTimer.Stop();
        if (_liveSession is not { } session) return;
        if (!_liveOptions.CaptionOverlay || session.CaptionUpdatedAt == 0)
        {
            _overlay.Hide();
            return;
        }
        var remaining = TimeSpan.FromSeconds(_liveOptions.CaptionLingerSeconds) - Stopwatch.GetElapsedTime(session.CaptionUpdatedAt);
        if (remaining <= TimeSpan.Zero)
        {
            session.CaptionUpdatedAt = 0;
            _overlay.Hide();
            return;
        }
        var hasDraft = !string.IsNullOrWhiteSpace(_liveDraft);
        var first = Math.Max(session.FirstCaptionRow, _liveRows.Count - _liveOptions.CaptionSegments + (hasDraft ? 1 : 0));
        var confirmed = _liveRows.Skip(first).Select(row => row.Text);
        var lines = hasDraft ? confirmed.Append(_liveDraft!) : confirmed;
        _overlay.ShowCaption(string.Join('\n', lines), _liveOptions.CaptionOpacity, _liveOptions.CaptionFontSize, _liveOptions.CaptionWidth);
        _liveCaptionTimer.Interval = remaining;
        _liveCaptionTimer.Start();
    }

    private Task? TryStartLivePolish(LiveSession session, bool flush)
    {
        if (session.Polishing is { IsCompleted: false } running) return running;
        if (!_liveOptions.Polish || session.Lifetime.IsCancellationRequested ||
            !session.PendingPolish.TryPeek(out var first) || FindSubtitlePolishService(Settings) is not { } provider) return null;

        var (_, count, seconds, context, _) = PolishPresets[FindPolishPreset(_liveOptions.PolishPace)];
        if (!flush && session.PendingPolish.Count < count && Stopwatch.GetElapsedTime(first.Queued).TotalSeconds < seconds) return null;

        var beforeStart = Math.Max(0, first.Position - context);
        var before = _liveRows.Skip(beforeStart).Take(first.Position - beforeStart).Select(row => row.Segment.Text).ToArray();
        var candidates = new List<LiveTranscriptRow>();
        var size = 0;
        var budget = Math.Clamp(provider.MaxOutputTokens.GetValueOrDefault(2048) / 2, 120, 900);
        while (candidates.Count < 8 && session.PendingPolish.TryPeek(out var next))
        {
            var cost = next.Row.Segment.Text.Length + 24;
            if (candidates.Count > 0 && size + cost > budget) break;
            candidates.Add(session.PendingPolish.Dequeue().Row);
            size += cost;
        }
        session.PolishAbort = CancellationTokenSource.CreateLinkedTokenSource(session.Lifetime.Token);
        session.PolishAbort.CancelAfter(TimeSpan.FromSeconds(16));
        var targetLanguage = _liveOptions.Translate ? _liveOptions.TranslationLanguage : null;
        session.Polishing = PolishLiveBatchAsync(session, provider, candidates, before, targetLanguage, session.PolishAbort);
        return session.Polishing;
    }

    private async Task PolishLiveBatchAsync(LiveSession session, ProviderSettings provider, IReadOnlyList<LiveTranscriptRow> rows,
        string[] before, string? targetLanguage, CancellationTokenSource cancellation)
    {
        var request = rows.Select(row => new LiveSubtitleText(row.Id, row.Segment.Text)).ToArray();
        try
        {
            var token = cancellation.Token;
            var polisher = new SubtitlePolisher(_provider, Store.Credentials);
            var edits = await Task.Run(() => polisher.PolishLiveAsync(provider, request, before, targetLanguage, token), token);
            if (token.IsCancellationRequested || !ReferenceEquals(_liveSession, session)) return;
            for (var i = 0; i < rows.Count; i++) rows[i].ApplyPolish(edits[i].Text);
            if (ReferenceEquals(_liveSession, session)) RefreshLiveCaption();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error)
        {
            DiagnosticLog.Write("live.polish", error.GetType().Name);
            if (!_quitting && !session.PolishWarningShown && ReferenceEquals(_liveSession, session))
            {
                session.PolishWarningShown = true;
                _liveView.Inform(L10n.Get("Desktop.LivePolishUnavailable"), InfoBarSeverity.Warning);
            }
        }
        finally
        {
            foreach (var row in rows) row.PolishPending = false;
            session.PolishAbort = null;
            cancellation.Dispose();
        }
    }

    private async Task FinishLivePolishAsync(LiveSession session)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(session.Lifetime.Token);
        budget.CancelAfter(TimeSpan.FromSeconds(18));
        try
        {
            while (!budget.IsCancellationRequested && TryStartLivePolish(session, flush: true) is { } pending)
                await pending.WaitAsync(budget.Token);
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested) { }
        finally
        {
            CancelLivePolish(session);
            if (session.Polishing is { } pending) await pending;
        }
    }

    private static void CancelLivePolish(LiveSession session)
    {
        session.PolishAbort?.Cancel();
        while (session.PendingPolish.TryDequeue(out var pending)) pending.Row.PolishPending = false;
    }

    private void UpdateLiveExport() => _liveView.SetExportEnabled(_liveRows.Count != 0 && !_savingLiveTranscript && !_quitting);

    private async Task ExportLiveTranscriptAsync(SubtitleFormat format)
    {
        if (_savingLiveTranscript || _liveRows.Count == 0 || _quitting) return;
        var snapshot = _liveRows.Select(row => row.Segment with { Text = row.Text }).ToArray();
        var pending = _liveRows.Count(row => row.PolishPending);
        _savingLiveTranscript = true;
        UpdateLiveExport();
        try
        {
            var name = $"{L10n.Get("Desktop.LiveExportName")}-{DateTime.Now:yyyyMMdd-HHmmss}{SubtitleFile.Extension(format)}";
            if (NativeDialogs.SaveSubtitles(_hwnd, name, format) is not { } destination) return;
            await SubtitleFile.WriteAsync(destination, format, snapshot, [], _closing.Token);
            if (!_quitting)
                _liveView.Inform(pending > 0 ? L10n.Get("Desktop.LiveExportedPending", pending) : L10n.Get("Desktop.LiveExported"), InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) when (_quitting) { }
        catch (Exception error)
        {
            if (!_quitting) _liveView.Inform(L10n.Get("Desktop.SubtitleExportFailed", error.Message), InfoBarSeverity.Error);
        }
        finally
        {
            _savingLiveTranscript = false;
            UpdateLiveExport();
        }
    }

    private sealed record PendingLivePolish(LiveTranscriptRow Row, int Position, long Queued);

    private sealed class LiveSession(LocalSpeechSettings speech, List<VocabularyEntry> vocabulary, CancellationToken closing) : IDisposable
    {
        private long _elapsedSamples;
        private float _micLevel, _systemLevel;
        public CancellationTokenSource StopCapture { get; } = new();
        public CancellationTokenSource Lifetime { get; } = CancellationTokenSource.CreateLinkedTokenSource(closing);
        public LocalSpeechSettings Speech { get; } = speech;
        public List<VocabularyEntry> Vocabulary { get; } = vocabulary;
        public ConcurrentQueue<LiveTranscriptUpdate> Updates { get; } = new();
        public Queue<PendingLivePolish> PendingPolish { get; } = new();
        public CancellationTokenSource? PolishAbort { get; set; }
        public Task? Polishing { get; set; }
        public bool PolishWarningShown { get; set; }
        public bool FirstFrameShown { get; set; }
        public long CaptionUpdatedAt { get; set; }
        public int FirstCaptionRow { get; set; }
        public long ElapsedSamples => Interlocked.Read(ref _elapsedSamples);
        public float MicrophoneLevel => Volatile.Read(ref _micLevel);
        public float SystemLevel => Volatile.Read(ref _systemLevel);

        public void ObserveFrame(LiveAudioFrame frame)
        {
            Volatile.Write(ref _micLevel, frame.MicrophoneLevel);
            Volatile.Write(ref _systemLevel, frame.SystemLevel);
            Interlocked.Exchange(ref _elapsedSamples, frame.StartSample + frame.Samples.Length);
        }

        public void Dispose()
        {
            StopCapture.Dispose();
            Lifetime.Dispose();
        }
    }
}
