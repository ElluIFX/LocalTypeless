using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using OpenTypeless.Core;
using OpenTypeless.Desktop;
using OpenTypeless.Speech;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace OpenTypeless;

public sealed partial class MainWindow
{
    private sealed class MediaJob(string path, bool fromSaved = false)
    {
        public string Path { get; } = path;
        public string Name { get; } = System.IO.Path.GetFileName(path);
        public ListViewItem Row { get; } = new()
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(14, 10, 12, 10)
        };
        public TextBlock State { get; } = EditorText("", secondary: true);
        public Button Start { get; } = new();
        public ToggleSwitch Polish { get; } = new();
        public List<SpeechSegment> Segments { get; } = [];
        public List<SpeechToken> Tokens { get; } = [];
        public bool FromSaved { get; } = fromSaved;
        public bool HasTokens => Tokens.Count != 0;
        public string Detail { get; set; } = "";
        public bool Attempted { get; set; }
        public bool Completed { get; set; }
        public bool CanExport => Completed && (Segments.Count != 0 || HasTokens);

        public IReadOnlyList<SpeechToken> GetTimeline() => FromSaved ? Tokens : Tokens.OrderBy(token => token.Start).ToArray();
    }

    private CancellationTokenSource? _fileCancel;
    private string? _fileSpeechModelId;
    private MediaJob? _runningMedia;
    private readonly List<MediaJob> _mediaQueue = [];
    private bool _savingSubtitles;
    private bool CanChooseSubtitleFiles => !_quitting && _fileCancel is null && !_savingSubtitles;
    private MediaJob? SelectedMedia => (_files.MediaQueue.SelectedItem as ListViewItem)?.Tag as MediaJob;
    private static readonly SubtitleFormat[] StandardExports = [SubtitleFormat.SubRip, SubtitleFormat.Text, SubtitleFormat.Timeline];

    private void SetupFiles()
    {
        _files.DragOver += (_, args) =>
        {
            if (!args.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var accepting = CanChooseSubtitleFiles;
            _files.SetDropHint(accepting);
            args.AcceptedOperation = accepting ? DataPackageOperation.Copy : DataPackageOperation.None;
            if (accepting) args.DragUIOverride.Caption = L10n.Get("Settings.SubtitleDropReady");
            args.Handled = true;
        };
        _files.DragLeave += (_, _) => _files.SetDropHint(false);
        _files.Drop += DropMedia;
        _files.AddFilesEmpty.Click += (_, _) => DispatcherQueue.TryEnqueue(SelectMedia);
        _files.AddFiles.Click += (_, _) => DispatcherQueue.TryEnqueue(SelectMedia);
        _files.OpenSavedEmpty.Click += (_, _) => DispatcherQueue.TryEnqueue(() => _ = OpenSavedTranscriptAsync());
        _files.OpenSaved.Click += (_, _) => DispatcherQueue.TryEnqueue(() => _ = OpenSavedTranscriptAsync());
        _files.MediaQueue.SelectionChanged += (_, _) => ShowSelectedMedia();
        _files.RemoveMedia.Click += (_, _) => RemoveSelectedMedia();
        _files.Convert.Click += async (_, _) => await TranscribeMediaAsync();
        _files.Stop.Click += (_, _) => CancelFileTranscription();
        _files.ManageModel.Click += (_, _) => ShowDestination(Destination.Speech);
        _files.Export.Click += (_, _) => DispatcherQueue.TryEnqueue(() =>
            _ = SelectedMedia is { CanExport: true } job
                ? ExportSelectedMediaAsync(job.Segments.Count == 0 ? SubtitleFormat.Timeline : SubtitleFormat.SubRip)
                : ExportCompletedMediaAsync());
        _files.ExportText.Click += (_, _) => DispatcherQueue.TryEnqueue(() => _ = ExportSelectedMediaAsync(SubtitleFormat.Text));
        _files.ExportTimeline.Click += (_, _) => DispatcherQueue.TryEnqueue(() => _ = ExportSelectedMediaAsync(SubtitleFormat.Timeline));
        _files.ExportMerged.Click += (_, _) => DispatcherQueue.TryEnqueue(() => _ = ExportSelectedMediaAsync(SubtitleFormat.MergedText));
        _files.ExportAll.Click += (_, _) => DispatcherQueue.TryEnqueue(() => _ = ExportCompletedMediaAsync());
        _files.ExportBesideMedia.Click += (_, _) => DispatcherQueue.TryEnqueue(() => _ = ExportCompletedMediaAsync(besideSources: true));
        RefreshSubtitleActions();
    }

    private async void DropMedia(object sender, DragEventArgs args)
    {
        _files.SetDropHint(false);
        if (!CanChooseSubtitleFiles || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
        args.Handled = true;
        var deferral = args.GetDeferral();
        try
        {
            var items = await args.DataView.GetStorageItemsAsync();
            if (_quitting) return;
            var paths = items.OfType<StorageFile>().Select(file => file.Path).Where(NativeDialogs.IsMediaPath).ToArray();
            if (paths.Length > 0) AddMedia(paths);
            else Inform(L10n.Get("Desktop.DropMediaOnly"), InfoBarSeverity.Warning);
        }
        catch (Exception exception) { Inform(L10n.Get("Desktop.FilePickerFailed", exception.Message), InfoBarSeverity.Error); }
        finally { deferral.Complete(); }
    }

    private void SelectMedia()
    {
        if (!CanChooseSubtitleFiles) return;
        try { AddMedia(NativeDialogs.OpenMedia(_hwnd)); }
        catch (Exception exception) { Inform(L10n.Get("Desktop.FilePickerFailed", exception.Message), InfoBarSeverity.Error); }
    }

    private void AddMedia(IReadOnlyList<string> paths)
    {
        MediaJob? firstAdded = null;
        foreach (var fullPath in paths.Select(Path.GetFullPath))
        {
            if (_mediaQueue.Any(job => string.Equals(job.Path, fullPath, StringComparison.OrdinalIgnoreCase))) continue;
            var job = AddMediaRow(fullPath);
            SetMediaStatus(job, L10n.Get("Desktop.SubtitleQueued"), L10n.Get("Desktop.SubtitleQueued"));
            firstAdded ??= job;
        }
        if (firstAdded is not null && CanChooseSubtitleFiles) _files.MediaQueue.SelectedItem = firstAdded.Row;
        RefreshSubtitleActions();
    }

    private MediaJob AddMediaRow(string fullPath, bool fromSaved = false)
    {
        var job = new MediaJob(fullPath, fromSaved);
        var name = EditorText(job.Name);
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        job.State.FontSize = 12;
        var content = new StackPanel { Spacing = 4, Children = { name, job.State } };
        if (!fromSaved)
        {
            job.Start.Content = L10n.Get("Settings.StartFileTranscription");
            job.Start.Click += async (_, _) => await TranscribeMediaAsync(job);
            job.Polish.Style = (Style)Application.Current.Resources["SettingsToggleStyle"];
            var polishLabel = L10n.Get("Settings.PolishFileSubtitles");
            AutomationProperties.SetName(job.Polish, polishLabel);
            ToolTipService.SetToolTip(job.Polish, polishLabel);
            var llm = EditorText(polishLabel, secondary: true);
            llm.FontSize = 12;
            llm.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetAccessibilityView(llm, AccessibilityView.Raw);
            var polish = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right,
                Children = { llm, job.Polish }
            };
            var actions = new Grid
            {
                ColumnSpacing = 8,
                Margin = new Thickness(0, 3, 0, 0),
                ColumnDefinitions = { new() { Width = GridLength.Auto }, new() },
                RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = GridLength.Auto } },
                Children = { job.Start, polish }
            };
            Grid.SetColumn(polish, 1);
            actions.SizeChanged += (_, args) =>
            {
                var stacked = args.NewSize.Width < 248;
                actions.RowSpacing = stacked ? 4 : 0;
                Grid.SetColumn(polish, stacked ? 0 : 1);
                Grid.SetColumnSpan(polish, stacked ? 2 : 1);
                Grid.SetRow(polish, stacked ? 1 : 0);
            };
            content.Children.Add(actions);
        }
        job.Row.Content = content;
        job.Row.Tag = job;
        ToolTipService.SetToolTip(job.Row, job.Path);
        _mediaQueue.Add(job);
        _files.MediaQueue.Items.Add(job.Row);
        return job;
    }

    private async Task OpenSavedTranscriptAsync()
    {
        if (!CanChooseSubtitleFiles) return;
        _savingSubtitles = true;
        RefreshSubtitleActions();
        try
        {
            var path = NativeDialogs.OpenSavedTranscript(_hwnd);
            if (path is null) return;
            var fullPath = Path.GetFullPath(path);
            var saved = await SubtitleFile.ReadAsync(fullPath, _closing.Token);
            if (_quitting) return;
            var job = _mediaQueue.Find(item => item.FromSaved && string.Equals(item.Path, fullPath, StringComparison.OrdinalIgnoreCase))
                ?? AddMediaRow(fullPath, fromSaved: true);
            job.Segments.Clear();
            job.Segments.AddRange(saved.Cues);
            job.Tokens.Clear();
            job.Tokens.AddRange(saved.Tokens);
            job.Completed = true;
            SetMediaStatus(job, L10n.Get("Desktop.Completed"), L10n.Get(
                saved.Realigned ? "Desktop.TranscriptRealigned" : "Desktop.SavedTranscriptOpened"));
            _files.MediaQueue.SelectedItem = job.Row;
            ShowSelectedMedia();
        }
        catch (OperationCanceledException) when (_quitting) { }
        catch (Exception exception) { Inform(L10n.Get("Desktop.OpenTranscriptFailed", exception.Message), InfoBarSeverity.Error); }
        finally
        {
            _savingSubtitles = false;
            if (!_quitting) RefreshSubtitleActions();
        }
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
        _files.FileDetail.Text = job?.Name ?? "";
        ToolTipService.SetToolTip(_files.FileDetail, job?.Path);
        _files.SetCueStreamActive(job is not null && job == _runningMedia);
        _files.ReplaceCues(job?.Segments.Select(CreateCueRow) ?? []);
        UpdateSelectedPreviewStatus(job);
        RefreshSubtitleActions();
    }

    private void UpdateSelectedPreviewStatus(MediaJob? job)
    {
        _files.PreviewPlaceholder.Text = job is { Segments.Count: 0 } && (job.Completed || job.Attempted && job != _runningMedia)
            ? job.Detail : L10n.Get("Desktop.EmptySubtitleList");
        SetSubtitleStatus(job?.Detail ?? "");
    }

    private async Task TranscribeMediaAsync(MediaJob? retry = null)
    {
        if (!CanChooseSubtitleFiles || SubtitleReadinessIssue(_models.IsReady(Settings.Speech, SpeechTask.File)) is not null)
            return;
        MediaJob[] pending = retry is not null ? [retry] : _mediaQueue.Where(job => !job.FromSaved && !job.Completed).ToArray();
        if (pending.Length == 0) return;

        using var cancellation = new CancellationTokenSource();
        var settings = Settings;
        var vocabulary = settings.Vocabulary;
        var polishService = pending.Any(job => job.Polish.IsOn) ? FindSubtitlePolishService(settings) : null;
        var options = new SpeechOptions(PreferredTerms: Vocabulary.PreferredTerms(vocabulary),
            Task: SpeechTask.File, Settings: settings.Speech);
        var transcription = new FileTranscription(_recognizer);
        _fileCancel = cancellation;
        _fileSpeechModelId = settings.Speech.ModelId;
        ResetSpeechIdleTime();
        RefreshSubtitleActions();
        MediaJob? previousJob = null;
        try
        {
            for (int index = 0; index < pending.Length && !cancellation.IsCancellationRequested; index++)
            {
                var job = pending[index];
                _runningMedia = job;
                var previous = job.Completed ? new SavedTranscript(job.Segments.ToArray(), job.Tokens.ToArray()) : null;
                job.Segments.Clear();
                job.Tokens.Clear();
                job.Attempted = true;
                job.Completed = false;
                var position = index + 1;
                SetMediaStatus(job, L10n.Get("Desktop.SubtitleWorking"), L10n.Get("Desktop.ReadingAudio"));
                if (job == SelectedMedia) ShowSelectedMedia();
                else if (index == 0 || previousJob == SelectedMedia) _files.MediaQueue.SelectedItem = job.Row;
                _files.SetProgress(new TranscriptionProgress(TimeSpan.Zero, null));
                SetActivity(job.Detail, job.Name, BatchPosition(position, pending.Length));

                var recognizing = true;
                var progress = new Progress<TranscriptionProgress>(update =>
                {
                    if (!recognizing || job != _runningMedia || cancellation.IsCancellationRequested || _quitting) return;
                    var preparing = update.Processed <= TimeSpan.Zero;
                    _files.SetProgress(preparing ? new TranscriptionProgress(TimeSpan.Zero, null) : update);
                    var elapsed = FormatCueTime(update.Processed);
                    var detail = preparing ? L10n.Get("Desktop.PreparingFirstCue") : update.Total is { } total
                        ? L10n.Get("Desktop.TranscribedDurationWithTotal", elapsed, FormatCueTime(total))
                        : L10n.Get("Desktop.TranscribedDuration", elapsed);
                    job.Detail = detail;
                    var batch = BatchPosition(position, pending.Length);
                    SetActivity(preparing ? detail : L10n.Get("Desktop.SubtitleWorking"), job.Name,
                        preparing ? batch : batch.Length == 0 ? detail : $"{batch} · {detail}");
                });
                try
                {
                    var removedCue = false;
                    await foreach (var segment in transcription.TranscribeAsync(job.Path, options, progress, cancellation.Token))
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        job.Tokens.AddRange(segment.Tokens);
                        var text = vocabulary.Count == 0 ? segment.Text : await Task.Run(
                            () => ApplySubtitleVocabulary(segment.Text, vocabulary), cancellation.Token);
                        cancellation.Token.ThrowIfCancellationRequested();
                        if (text.Length == 0)
                        {
                            removedCue = true;
                            continue;
                        }
                        var cue = segment with { Text = text };
                        job.Segments.Add(cue);
                        if (job == SelectedMedia) _files.AppendCue(CreateCueRow(cue));
                    }
                    cancellation.Token.ThrowIfCancellationRequested();
                    recognizing = false;
                    string? polishNotice = null;
                    if (job.Polish.IsOn && job.Segments.Count != 0)
                    {
                        polishNotice = await PolishMediaAsync(job, polishService,
                            BatchPosition(position, pending.Length), cancellation.Token);
                    }
                    job.Completed = true;
                    var summary = job.Segments.Count switch
                    {
                        0 when removedCue => L10n.Get("Desktop.SubtitleVocabularyRemovedAll"),
                        0 => L10n.Get("Desktop.TranscriptionCompleteNoSpeech"),
                        1 => L10n.Get("Desktop.TranscriptionCompleteSingleCue"),
                        _ => L10n.Get("Desktop.TranscriptionCompleteCues", job.Segments.Count)
                    };
                    SetMediaStatus(job, L10n.Get("Desktop.Completed"), polishNotice ?? summary);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    var message = L10n.Get("Desktop.TranscriptionCancelled");
                    SetMediaStatus(job, message, message);
                    RestorePreviousTranscript(job, previous);
                }
                catch (Exception exception)
                {
                    DiagnosticLog.Failure("subtitles.recognition", exception);
                    SetMediaStatus(job, L10n.Get("Desktop.SubtitleFailed"), DescribeTranscriptionError(exception, job.Path));
                    RestorePreviousTranscript(job, previous);
                }
                finally
                {
                    _runningMedia = null;
                    previousJob = job;
                    if (job == SelectedMedia)
                    {
                        _files.SetCueStreamActive(false);
                        UpdateSelectedPreviewStatus(job);
                    }
                    UpdateQueueStatus();
                }
            }
        }
        finally
        {
            _fileCancel = null;
            _fileSpeechModelId = null;
            _files.SetProgress(null);
            RefreshModelStatus();
            ScheduleSpeechRelease();
        }
    }

    private static ProviderSettings? FindSubtitlePolishService(AppSettings settings)
    {
        var providerId = settings.Roles.Find(role => role.Kind == RoleKind.Polish)?.ProviderId;
        return settings.Providers.Find(provider => provider.Id == providerId && !string.IsNullOrWhiteSpace(provider.Model));
    }

    private async Task<string?> PolishMediaAsync(MediaJob job, ProviderSettings? service, string batch,
        CancellationToken cancellationToken)
    {
        if (service is null)
            return L10n.Get("Desktop.SubtitlePolishFailed", L10n.Get("Settings.SubtitlePolishSetup"));

        var status = L10n.Get("Desktop.Polishing");
        SetMediaStatus(job, status, status);
        SetActivity(status, job.Name, batch);
        _files.SetCueStreamActive(false);
        _files.SetProgress(new TranscriptionProgress(TimeSpan.Zero, null), status);
        var original = job.Segments;
        var cues = original.Select(cue => new SubtitlePolishCue(cue.Start, cue.End, cue.Text)).ToArray();
        List<SubtitleEdit> edits;
        try
        {
            edits = await new SubtitlePolisher(_provider, Store.Credentials).PolishAsync(service, cues, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return L10n.Get("Desktop.SubtitlePolishCancelled");
        }
        catch (Exception exception)
        {
            DiagnosticLog.Write("subtitles.polish", $"failed {exception.GetType().Name}");
            var detail = exception switch
            {
                OperationCanceledException => L10n.Get("Core.RoleProviderTimeout"),
                HttpRequestException => L10n.Get("Core.RoleProviderUnreachable"),
                ProviderException or ArgumentException => exception.Message,
                _ => L10n.Get("Core.RoleProviderReadFailed")
            };
            return L10n.Get("Desktop.SubtitlePolishFailed", detail);
        }
        var polished = new List<SpeechSegment>(edits.Count);
        foreach (var edit in edits)
        {
            var first = original[edit.FirstId - 1];
            if (edit.FirstId == edit.LastId)
                polished.Add(first with { Text = edit.Text });
            else
            {
                var last = original[edit.LastId - 1];
                polished.Add(new(first.Start, last.End, edit.Text) { Tokens = [.. first.Tokens, .. last.Tokens] });
            }
        }
        original.Clear();
        original.AddRange(polished);
        if (job == SelectedMedia) _files.ReplaceCues(job.Segments.Select(CreateCueRow));
        return null;
    }

    private void RestorePreviousTranscript(MediaJob job, SavedTranscript? previous)
    {
        if (previous is null) return;
        job.Completed = true;
        job.Segments.Clear();
        job.Segments.AddRange(previous.Cues);
        job.Tokens.Clear();
        job.Tokens.AddRange(previous.Tokens);
        SetMediaStatus(job, L10n.Get("Desktop.Completed"), L10n.Get("Desktop.PreviousCuesKept", job.Detail));
        if (job == SelectedMedia) ShowSelectedMedia();
    }

    private void CancelFileTranscription()
    {
        if (_fileCancel is not { IsCancellationRequested: false } cancellation) return;
        _files.Stop.IsEnabled = false;
        var status = L10n.Get("Desktop.CancellingTranscription");
        if (_runningMedia is { } job)
        {
            SetMediaStatus(job, status, status);
            SetActivity(status, job.Name);
        }
        cancellation.Cancel();
    }

    private async Task ExportSelectedMediaAsync(SubtitleFormat format)
    {
        if (!CanChooseSubtitleFiles || SelectedMedia is not { CanExport: true } job ||
            format == SubtitleFormat.Timeline && !job.HasTokens) return;
        _savingSubtitles = true;
        RefreshSubtitleActions();
        try
        {
            var name = Path.GetFileNameWithoutExtension(job.Name) + SubtitleFile.Extension(format);
            var destination = NativeDialogs.SaveSubtitles(_hwnd, name, format);
            if (destination is null) return;
            if (_mediaQueue.Any(input => string.Equals(Path.GetFullPath(destination), input.Path, StringComparison.OrdinalIgnoreCase)))
            {
                SetSubtitleStatus(L10n.Get("Desktop.ChooseDifferentDestination"));
                return;
            }
            await SubtitleFile.WriteAsync(destination, format, job.Segments,
                format == SubtitleFormat.Timeline ? job.GetTimeline() : [], _closing.Token);
            if (!_quitting)
                SetMediaStatus(job, L10n.Get("Desktop.Completed"), L10n.Get("Desktop.SubtitlesExported", Path.GetFileName(destination)));
        }
        catch (OperationCanceledException) when (_quitting) { }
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

    private async Task ExportCompletedMediaAsync(bool besideSources = false)
    {
        if (!CanChooseSubtitleFiles) return;
        var completed = _mediaQueue.Where(job => job.CanExport && (!besideSources || !job.FromSaved)).ToArray();
        if (completed.Length == 0) return;
        _savingSubtitles = true;
        RefreshSubtitleActions();
        try
        {
            var folder = besideSources ? null : NativeDialogs.OpenFolder(_hwnd);
            if (!besideSources && folder is null) return;
            var exported = 0;
            var message = completed.Any(job => !job.HasTokens) ? L10n.Get("Desktop.SomeTranscriptsNoTimeline") : "";
            foreach (var job in completed)
            {
                if (_quitting) return;
                var destination = folder ?? Path.GetDirectoryName(job.Path)!;
                var formats = StandardExports.Where(format => format == SubtitleFormat.Timeline ? job.HasTokens : job.Segments.Count != 0).ToArray();
                var name = Path.GetFileNameWithoutExtension(job.Name);
                var stem = Path.Combine(destination, name);
                for (var suffix = 2; formats.Any(format => Path.Exists(stem + SubtitleFile.Extension(format))); suffix++)
                    stem = Path.Combine(destination, $"{name} ({suffix})");
                try
                {
                    foreach (var format in formats)
                        await SubtitleFile.WriteAsync(stem + SubtitleFile.Extension(format), format, job.Segments,
                            format == SubtitleFormat.Timeline ? job.GetTimeline() : [], _closing.Token, overwrite: false);
                    exported++;
                }
                catch (OperationCanceledException) when (_quitting) { return; }
                catch (Exception exception)
                {
                    DiagnosticLog.Failure("subtitles.export", exception);
                    message = L10n.Get("Desktop.SubtitleExportFailed", exception.Message);
                }
            }
            var summary = besideSources ? L10n.Get("Desktop.SubtitleSidecarsExported", exported, completed.Length) :
                L10n.Get("Desktop.SubtitleBatchExported", exported, completed.Length, folder);
            SetSubtitleStatus(summary +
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

    private string? SubtitleReadinessIssue(bool modelReady)
    {
        if (IsModelTransferBlocking(Settings.Speech.ModelId, SpeechTask.File)) return L10n.Get("Desktop.ModelInstalling");
        if (!modelReady) return L10n.Get("Desktop.InstallSubtitleModel");
        if (!SpeechRuntimeFilesPresent()) return L10n.Get("Desktop.ExtractSpeechRuntime");
        return FfmpegTools.Find() is null ? L10n.Get("Desktop.FfmpegMissing") : null;
    }

    private void RefreshSubtitleActions()
    {
        var running = _fileCancel is not null;
        var available = CanChooseSubtitleFiles;
        var hasFiles = _mediaQueue.Count != 0;
        var hasMedia = _mediaQueue.Any(job => !job.FromSaved);
        var needsReadiness = !running && hasMedia;
        var modelReady = !needsReadiness || _models.IsReady(Settings.Speech, SpeechTask.File);
        var issue = needsReadiness ? SubtitleReadinessIssue(modelReady) : null;
        var canQueue = _mediaQueue.Count(job => !job.FromSaved && !job.Completed) > 1;
        var selected = SelectedMedia;
        var canStart = available && issue is null;
        var canExportText = selected is { CanExport: true, Segments.Count: > 0 };
        var canExportTimeline = selected is { CanExport: true, HasTokens: true };
        var hasCompleted = _mediaQueue.Any(job => job.CanExport);
        _files.SetWorkspaceVisible(hasFiles);
        foreach (var job in _mediaQueue.Where(item => !item.FromSaved))
        {
            job.Start.IsEnabled = canStart;
            job.Start.Content = L10n.Get(job.Attempted ? "Settings.RetranscribeFile" : "Settings.StartFileTranscription");
            job.Polish.IsEnabled = available;
        }
        _files.AddFilesEmpty.IsEnabled = _files.AddFiles.IsEnabled = available;
        _files.OpenSavedEmpty.IsEnabled = _files.OpenSaved.IsEnabled = available;
        _files.RemoveMedia.IsEnabled = available && selected is not null;
        _files.Convert.IsEnabled = canStart && canQueue;
        _files.Convert.Visibility = !running && canQueue ? Visibility.Visible : Visibility.Collapsed;
        _files.Stop.IsEnabled = _fileCancel is { IsCancellationRequested: false };
        _files.Stop.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        _files.Export.IsEnabled = available && hasCompleted;
        _files.Export.Visibility = hasCompleted ? Visibility.Visible : Visibility.Collapsed;
        _files.Export.Content = L10n.Get(canExportText ? "Settings.ExportSrt" :
            canExportTimeline ? "Settings.ExportTimeline" : "Settings.ExportCompletedFiles");
        _files.ExportText.IsEnabled = _files.ExportMerged.IsEnabled = canExportText;
        _files.ExportTimeline.IsEnabled = canExportText && canExportTimeline;
        _files.ExportAll.IsEnabled = hasCompleted;
        _files.ExportBesideMedia.IsEnabled = _mediaQueue.Any(job => job.CanExport && !job.FromSaved);
        _files.ManageModel.Visibility = available && !modelReady
            ? Visibility.Visible : Visibility.Collapsed;
        if (!running && hasFiles)
        {
            var title = selected is { Attempted: true } or { FromSaved: true } ? selected.State.Text : L10n.Get("Desktop.SubtitleReady");
            var detail = issue ?? (hasMedia && selected?.FromSaved != true ? SelectedModel.DisplayName : "");
            SetActivity(title, selected?.Name ?? "", detail);
        }
        UpdateQueueStatus();
        if (CurrentDestination == Destination.Speech) RefreshSettingsModelState();
    }

    private void UpdateQueueStatus() => _files.QueueStatus.Text = L10n.Get("Desktop.SubtitleQueueCount",
        _mediaQueue.Count(job => job.Completed), _mediaQueue.Count);

    private static string ApplySubtitleVocabulary(string text, IReadOnlyList<VocabularyEntry> vocabulary)
    {
        var corrected = Vocabulary.Apply(text, vocabulary).Trim();
        return corrected.Contains('\n') || corrected.Contains('\r')
            ? string.Join('\n', corrected.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            : corrected;
    }

    private static CueRow CreateCueRow(SpeechSegment segment) => new(
        string.Create(CultureInfo.InvariantCulture, $"{FormatCueTime(segment.Start)}.{segment.Start.Milliseconds:000}"), segment.Text);

    private void SetMediaStatus(MediaJob job, string state, string detail)
    {
        job.State.Text = state;
        job.Detail = detail;
        AutomationProperties.SetName(job.Row, $"{job.Name}, {state}");
        if (job == SelectedMedia) SetSubtitleStatus(detail);
    }

    private void SetActivity(string title, string source, string detail = "")
    {
        var announce = _files.ActivityTitle.Text != title;
        _files.ActivityTitle.Text = title;
        _files.ActivitySource.Text = source;
        _files.ActivityDetail.Text = detail;
        _files.ActivityDetail.Visibility = detail.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (announce && CurrentDestination == Destination.Subtitles)
            FrameworkElementAutomationPeer.FromElement(_files.ActivityTitle)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private static string BatchPosition(int position, int count) => count > 1 ? L10n.Get("Desktop.SubtitleBatchPosition", position, count) : "";

    private void SetSubtitleStatus(string text)
    {
        _files.Status.Text = text;
        var selected = SelectedMedia;
        var redundant = selected is not null && (text == selected.State.Text ||
            selected.Segments.Count == 0 && text == _files.PreviewPlaceholder.Text ||
            selected == _runningMedia && selected.State.Text == L10n.Get("Desktop.SubtitleWorking"));
        _files.Status.Visibility = text.Length == 0 || redundant ? Visibility.Collapsed : Visibility.Visible;
        if (_files.Status.Visibility == Visibility.Visible && CurrentDestination == Destination.Subtitles)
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
