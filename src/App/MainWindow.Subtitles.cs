using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using OpenTypeless.Core;
using OpenTypeless.Desktop;
using OpenTypeless.Speech;

namespace OpenTypeless;

public sealed partial class MainWindow
{
    private sealed class MediaJob(string path)
    {
        public string Path { get; } = path;
        public string Name { get; } = System.IO.Path.GetFileName(path);
        public ListViewItem Row { get; } = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        public TextBlock State { get; } = EditorText("", secondary: true);
        public List<SpeechSegment> Segments { get; } = [];
        public string Detail { get; set; } = "";
        public bool Completed { get; set; }
        public bool CanExport => Completed && Segments.Count != 0;
    }

    private CancellationTokenSource? _fileCancel;
    private MediaJob? _runningMedia;
    private readonly List<MediaJob> _mediaQueue = [];
    private bool _savingSubtitles;
    private MediaJob? SelectedMedia => (_files.MediaQueue.SelectedItem as ListViewItem)?.Tag as MediaJob;

    private void SetupFiles()
    {
        _files.SelectFile.Click += (_, _) => DispatcherQueue.TryEnqueue(SelectMedia);
        _files.MediaQueue.SelectionChanged += (_, _) => ShowSelectedMedia();
        _files.RemoveMedia.Click += (_, _) => RemoveSelectedMedia();
        _files.Convert.Click += async (_, _) => await TranscribeMediaAsync();
        _files.Stop.Click += (_, _) => CancelFileTranscription();
        _files.ManageModel.Click += (_, _) => Nav.SelectedItem = SpeechEntry;
        _files.Export.Click += (_, _) => DispatcherQueue.TryEnqueue(() =>
            _ = SelectedMedia?.CanExport == true ? ExportSelectedMediaAsync(false) : ExportCompletedMediaAsync());
        _files.ExportText.Click += (_, _) => DispatcherQueue.TryEnqueue(() => _ = ExportSelectedMediaAsync(true));
        _files.ExportAll.Click += (_, _) => DispatcherQueue.TryEnqueue(() => _ = ExportCompletedMediaAsync());
        RefreshSubtitleActions();
    }

    private void SelectMedia()
    {
        if (_quitting || _fileCancel is not null || _savingSubtitles) return;
        try { AddMedia(NativeDialogs.OpenMedia(_hwnd)); }
        catch (Exception exception) { Inform(L10n.Get("Desktop.FilePickerFailed", exception.Message), InfoBarSeverity.Error); }
    }

    private void AddMedia(IReadOnlyList<string> paths)
    {
        MediaJob? firstAdded = null;
        foreach (var path in paths)
        {
            if (_mediaQueue.Any(job => string.Equals(job.Path, path, StringComparison.OrdinalIgnoreCase))) continue;
            var job = new MediaJob(path);
            var name = EditorText(job.Name);
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(name);
            Grid.SetColumn(job.State, 1);
            row.Children.Add(job.State);
            job.Row.Content = row;
            job.Row.Tag = job;
            ToolTipService.SetToolTip(job.Row, job.Path);
            SetMediaStatus(job, L10n.Get("Desktop.SubtitleQueued"), L10n.Get("Desktop.SubtitleQueued"));
            _mediaQueue.Add(job);
            _files.MediaQueue.Items.Add(job.Row);
            firstAdded ??= job;
        }
        if (firstAdded is not null) _files.MediaQueue.SelectedItem = firstAdded.Row;
        RefreshSubtitleActions();
    }

    private void RemoveSelectedMedia()
    {
        if (_fileCancel is not null || _savingSubtitles || SelectedMedia is not { } job) return;
        var index = _mediaQueue.IndexOf(job);
        _mediaQueue.RemoveAt(index);
        _files.MediaQueue.Items.RemoveAt(index);
        if (_mediaQueue.Count > 0)
            _files.MediaQueue.SelectedIndex = Math.Min(index, _mediaQueue.Count - 1);
        ShowSelectedMedia();
    }

    private void ShowSelectedMedia()
    {
        var job = SelectedMedia;
        _files.FileDetail.Visibility = job is null ? Visibility.Collapsed : Visibility.Visible;
        _files.FileDetail.Text = job?.Path ?? "";
        ToolTipService.SetToolTip(_files.FileDetail, job?.Path);
        _files.Cues.Items.Clear();
        if (job is not null)
            foreach (var segment in job.Segments) AddSubtitleCue(segment);
        _files.Empty.Text = L10n.Get(job?.Completed == true ? "Desktop.NoSpeechToTranscribe" : "Desktop.EmptySubtitleList");
        _files.Empty.Visibility = _files.Cues.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SetSubtitleStatus(job?.Detail ?? "");
        RefreshSubtitleActions();
    }

    private async Task TranscribeMediaAsync()
    {
        if (_quitting || _fileCancel is not null || _modelOperation is not null || _savingSubtitles || SubtitleReadinessIssue() is not null)
            return;
        var pending = _mediaQueue.Where(job => !job.Completed).ToArray();
        if (pending.Length == 0 && SelectedMedia is { } selected) pending = [selected];
        if (pending.Length == 0) return;

        using var cancellation = new CancellationTokenSource();
        var settings = Settings;
        var vocabulary = settings.Vocabulary.ToArray();
        var options = new SpeechOptions(PreferredTerms: Vocabulary.PreferredTerms(vocabulary),
            Task: SpeechTask.File, Settings: settings.Speech);
        var transcription = new FileTranscription(_recognizer);
        _fileCancel = cancellation;
        RefreshSubtitleActions();
        _files.MediaQueue.SelectedItem = pending[0].Row;
        try
        {
            for (int index = 0; index < pending.Length && !cancellation.IsCancellationRequested; index++)
            {
                var job = pending[index];
                _runningMedia = job;
                var previous = job.Completed ? job.Segments.ToArray() : null;
                job.Segments.Clear();
                job.Completed = false;
                var position = index + 1;
                SetMediaStatus(job, L10n.Get("Desktop.SubtitleWorking"), L10n.Get("Desktop.ReadingAudio"));
                if (job == SelectedMedia) ShowSelectedMedia();
                SetSubtitleProgress(new TranscriptionProgress(TimeSpan.Zero, null));
                SetBatchProgress(position, pending.Length, job.Name, job.Detail);

                var progress = new Progress<TranscriptionProgress>(update =>
                {
                    if (job != _runningMedia || cancellation.IsCancellationRequested || _quitting) return;
                    var preparing = update.Processed <= TimeSpan.Zero;
                    SetSubtitleProgress(preparing ? new TranscriptionProgress(TimeSpan.Zero, null) : update);
                    var elapsed = FormatCueTime(update.Processed);
                    var detail = preparing ? L10n.Get("Desktop.PreparingFirstCue") : update.Total is { } total
                        ? L10n.Get("Desktop.TranscribedDurationWithTotal", elapsed, FormatCueTime(total))
                        : L10n.Get("Desktop.TranscribedDuration", elapsed);
                    job.Detail = detail;
                    if (job == SelectedMedia) SetSubtitleStatus(detail, announce: false);
                    SetBatchProgress(position, pending.Length, job.Name, detail);
                });
                try
                {
                    await foreach (var segment in transcription.TranscribeAsync(job.Path, options, progress, cancellation.Token))
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        var text = Vocabulary.Apply(segment.Text, vocabulary);
                        if (string.IsNullOrWhiteSpace(text)) continue;
                        var corrected = segment with { Text = text };
                        job.Segments.Add(corrected);
                        if (job == SelectedMedia) AddSubtitleCue(corrected);
                    }
                    cancellation.Token.ThrowIfCancellationRequested();
                    job.Completed = true;
                    var summary = job.Segments.Count switch
                    {
                        0 => L10n.Get("Desktop.TranscriptionCompleteNoSpeech"),
                        1 => L10n.Get("Desktop.TranscriptionCompleteSingleCue"),
                        _ => L10n.Get("Desktop.TranscriptionCompleteCues", job.Segments.Count)
                    };
                    SetMediaStatus(job, L10n.Get("Desktop.Completed"), summary);
                    if (job == SelectedMedia && job.Segments.Count == 0)
                        _files.Empty.Text = L10n.Get("Desktop.NoSpeechToTranscribe");
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    var message = L10n.Get("Desktop.TranscriptionCancelled");
                    SetMediaStatus(job, message, message);
                    RestorePreviousCues(job, previous);
                }
                catch (Exception exception)
                {
                    DiagnosticLog.Failure("subtitles.recognition", exception);
                    SetMediaStatus(job, L10n.Get("Desktop.SubtitleFailed"), DescribeTranscriptionError(exception, job.Path));
                    RestorePreviousCues(job, previous);
                }
                finally { _runningMedia = null; }
            }
        }
        finally
        {
            _fileCancel = null;
            SetSubtitleProgress(null);
            RefreshSubtitleActions();
            await ReleaseIdleSpeechAsync();
        }
    }

    private void RestorePreviousCues(MediaJob job, SpeechSegment[]? previous)
    {
        if (previous is null) return;
        job.Completed = true;
        job.Segments.Clear();
        job.Segments.AddRange(previous);
        SetMediaStatus(job, L10n.Get("Desktop.Completed"), L10n.Get("Desktop.PreviousCuesKept", job.Detail));
        if (job == SelectedMedia) ShowSelectedMedia();
    }

    private void CancelFileTranscription()
    {
        if (_fileCancel is not { IsCancellationRequested: false } cancellation) return;
        _files.Stop.IsEnabled = false;
        var status = L10n.Get("Desktop.CancellingTranscription");
        if (_runningMedia is { } job) SetMediaStatus(job, status, status);
        cancellation.Cancel();
    }

    private async Task ExportSelectedMediaAsync(bool plainText)
    {
        if (_quitting || _savingSubtitles || _fileCancel is not null || SelectedMedia is not { CanExport: true } job) return;
        _savingSubtitles = true;
        RefreshSubtitleActions();
        try
        {
            var extension = plainText ? ".txt" : ".srt";
            var destination = NativeDialogs.SaveSubtitles(_hwnd, Path.ChangeExtension(job.Name, extension), plainText);
            if (destination is null) return;
            if (_mediaQueue.Any(input => string.Equals(Path.GetFullPath(destination), input.Path, StringComparison.OrdinalIgnoreCase)))
            {
                SetSubtitleStatus(L10n.Get("Desktop.ChooseDifferentDestination"));
                return;
            }
            if (plainText) await FileTranscription.WriteTextAsync(destination, job.Segments);
            else await FileTranscription.WriteSrtAsync(destination, job.Segments);
            if (!_quitting)
                SetMediaStatus(job, L10n.Get("Desktop.Completed"), L10n.Get("Desktop.SubtitlesExported", Path.GetFileName(destination)));
        }
        catch (Exception exception)
        {
            if (!_quitting) SetSubtitleStatus(L10n.Get("Desktop.SubtitleExportFailed", exception.Message));
        }
        finally
        {
            _savingSubtitles = false;
            if (!_quitting) RefreshSubtitleActions();
        }
    }

    private async Task ExportCompletedMediaAsync()
    {
        if (_quitting || _savingSubtitles || _fileCancel is not null) return;
        var completed = _mediaQueue.Where(job => job.CanExport).ToArray();
        if (completed.Length == 0) return;
        _savingSubtitles = true;
        RefreshSubtitleActions();
        try
        {
            var folder = NativeDialogs.OpenFolder(_hwnd);
            if (folder is null) return;
            var exported = 0;
            var message = "";
            foreach (var job in completed)
            {
                if (_quitting) return;
                var name = Path.GetFileNameWithoutExtension(job.Name);
                var stem = Path.Combine(folder, name);
                for (int suffix = 2; Path.Exists(stem + ".srt") || Path.Exists(stem + ".txt"); suffix++)
                    stem = Path.Combine(folder, $"{name} ({suffix})");
                var subtitlePath = stem + ".srt";
                var written = false;
                try
                {
                    await FileTranscription.WriteSrtAsync(subtitlePath, job.Segments, overwrite: false);
                    written = true;
                    await FileTranscription.WriteTextAsync(stem + ".txt", job.Segments, overwrite: false);
                    exported++;
                }
                catch (Exception exception)
                {
                    DiagnosticLog.Failure("subtitles.export", exception);
                    message = L10n.Get("Desktop.SubtitleExportFailed", exception.Message);
                    if (written)
                    {
                        try { File.Delete(subtitlePath); }
                        catch (Exception cleanup) { DiagnosticLog.Failure("subtitles.export-cleanup", cleanup); }
                    }
                }
            }
            SetSubtitleStatus(L10n.Get("Desktop.SubtitleBatchExported", exported, completed.Length, folder) +
                (message.Length == 0 ? "" : Environment.NewLine + message));
        }
        catch (Exception exception)
        {
            if (!_quitting) SetSubtitleStatus(L10n.Get("Desktop.SubtitleExportFailed", exception.Message));
        }
        finally
        {
            _savingSubtitles = false;
            if (!_quitting) RefreshSubtitleActions();
        }
    }

    private string? SubtitleReadinessIssue()
    {
        if (!_models.IsReady(Settings.Speech.ModelId, SpeechTask.File)) return L10n.Get("Desktop.InstallSubtitleModel");
        if (!SpeechRuntimeFilesPresent()) return L10n.Get("Desktop.ExtractSpeechRuntime");
        return FfmpegTools.Find() is null ? L10n.Get("Desktop.FfmpegMissing") : null;
    }

    private void RefreshSubtitleActions()
    {
        var running = _fileCancel is not null;
        var available = !running && !_savingSubtitles && !_quitting;
        var issue = SubtitleReadinessIssue();
        var hasPending = _mediaQueue.Any(job => !job.Completed);
        var canStart = available && issue is null && _modelOperation is null && (hasPending || SelectedMedia is not null);
        var canExport = SelectedMedia?.CanExport == true;
        var hasCompleted = _mediaQueue.Any(job => job.CanExport);
        _files.SelectFile.IsEnabled = available;
        _files.RemoveMedia.IsEnabled = available && SelectedMedia is not null;
        _files.MediaQueue.Visibility = _mediaQueue.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _files.Convert.IsEnabled = canStart;
        _files.Convert.Label = L10n.Get(hasPending || SelectedMedia is null ? "Settings.StartTranscription" : "Settings.TranscribeSelectedAgain");
        _files.Convert.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        _files.Stop.IsEnabled = _fileCancel is { IsCancellationRequested: false };
        _files.Stop.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        _files.Export.IsEnabled = available && hasCompleted;
        _files.Export.Content = L10n.Get(canExport ? "Settings.ExportSrt" : "Settings.ExportCompletedFiles");
        _files.ExportText.IsEnabled = canExport;
        _files.ExportAll.IsEnabled = hasCompleted;
        _files.ManageModel.Visibility = available && !_models.IsReady(Settings.Speech.ModelId, SpeechTask.File)
            ? Visibility.Visible : Visibility.Collapsed;
        if (!running)
            _files.QueueStatus.Text = issue ?? (_mediaQueue.Count == 0 ? L10n.Get("Settings.SubtitleDescription")
                : L10n.Get("Desktop.SubtitleQueueSummary", SelectedModel.DisplayName, _mediaQueue.Count(job => job.Completed), _mediaQueue.Count));
        if (_page == "speech") RefreshSettingsModelState();
    }

    private void AddSubtitleCue(SpeechSegment segment)
    {
        _files.Cues.Items.Add(new CueRow(FormatCueTime(segment.Start), segment.Text));
        _files.Empty.Visibility = Visibility.Collapsed;
    }

    private void SetMediaStatus(MediaJob job, string state, string detail)
    {
        job.State.Text = state;
        job.Detail = detail;
        AutomationProperties.SetName(job.Row, $"{job.Name}, {state}");
        if (job == SelectedMedia) SetSubtitleStatus(detail);
    }

    private void SetBatchProgress(int position, int count, string name, string detail)
        => _files.QueueStatus.Text = L10n.Get("Desktop.SubtitleBatchProgress", position, count, name, detail);

    private void SetSubtitleProgress(TranscriptionProgress? progress)
    {
        _files.Progress.Visibility = progress is null ? Visibility.Collapsed : Visibility.Visible;
        _files.Progress.IsIndeterminate = progress is { Fraction: null };
        _files.Progress.Value = progress?.Fraction ?? 0;
        AutomationProperties.SetHelpText(_files.Progress, progress?.Fraction is { } fraction
            ? L10n.Get("Desktop.TranscriptionFraction", fraction) : L10n.Get("Desktop.TranscribingUnknownDuration"));
    }

    private void SetSubtitleStatus(string text, bool announce = true)
    {
        _files.Status.Text = text;
        if (announce)
            FrameworkElementAutomationPeer.FromElement(_files.Status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private static string FormatCueTime(TimeSpan time) => string.Create(CultureInfo.InvariantCulture,
        $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}");

    private static string DescribeTranscriptionError(Exception exception, string path) => exception switch
    {
        FileNotFoundException file when string.Equals(file.FileName, path, StringComparison.OrdinalIgnoreCase)
            => L10n.Get("Desktop.MediaMissing", Path.GetFileName(path)),
        FileNotFoundException => L10n.Get("Desktop.LocalModelUnavailable"),
        SpeechRuntimeUnavailableException => L10n.Get("Desktop.ExtractSpeechRuntime"),
        UnauthorizedAccessException => L10n.Get("Desktop.MediaReadDenied"),
        MediaWithoutAudioException => L10n.Get("Desktop.MediaWithoutAudio"),
        _ => L10n.Get("Desktop.TranscriptionFailed", exception.Message)
    };
}
