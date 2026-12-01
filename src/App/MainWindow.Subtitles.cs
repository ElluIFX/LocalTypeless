using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using LocalTypeless.Core;
using LocalTypeless.Desktop;
using LocalTypeless.Speech;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace LocalTypeless;

public sealed partial class MainWindow
{
    private sealed class MediaJob(string path, bool fromSaved = false)
    {
        public string Path { get; } = path;
        public string Name { get; } = System.IO.Path.GetFileName(path);
        public Border Card { get; } = new() { Style = (Style)Application.Current.Resources["QueueItemCard"] };
        public bool IsHovered { get; set; }
        public TextBlock State { get; } = EditorText("", secondary: true);
        public Border StateBadge { get; } = EditorBadge("");
        public BadgeTone StateTone { get; set; } = BadgeTone.Neutral;
        public ToggleSwitch Polish { get; } = new();
        public StackPanel PolishToggleRow { get; } = new() { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        public Button PolishAction { get; } = new() { Padding = new Thickness(10, 4, 10, 4), Visibility = Visibility.Collapsed };
        public List<SpeechSegment> Segments { get; } = [];
        public List<SpeechToken> Tokens { get; } = [];
        public bool FromSaved { get; } = fromSaved;
        public bool HasTokens => Tokens.Count != 0;
        public string Detail { get; set; } = "";
        public bool Attempted { get; set; }
        public bool Completed { get; set; }
        public bool Polishing { get; set; }
        public bool Polished { get; set; }
        public bool CanExport => Completed && (Segments.Count != 0 || HasTokens);

        public IReadOnlyList<SpeechToken> GetTimeline() => FromSaved ? Tokens : Tokens.OrderBy(token => token.Start).ToArray();
    }

    private CancellationTokenSource? _fileCancel;
    private CancellationTokenSource? _ffmpegDownloadCts;
    private string? _fileSpeechModelId;
    private MediaJob? _runningMedia;
    private MediaJob? _selectedMedia;
    private readonly List<MediaJob> _mediaQueue = [];
    private bool _savingSubtitles;
    private bool IsFfmpegReady => FfmpegTools.Find() is not null;
    private bool CanChooseSubtitleFiles => !_quitting && _fileCancel is null && !_savingSubtitles && !IsLiveBusy;
    private bool CanAddMediaFiles => CanChooseSubtitleFiles && IsFfmpegReady && _ffmpegDownloadCts is null;
    private MediaJob? SelectedMedia => _selectedMedia;
    private static readonly SubtitleFormat[] StandardExports = [SubtitleFormat.SubRip, SubtitleFormat.Text, SubtitleFormat.Timeline];

    private void SetupFiles()
    {
        _files.DragOver += (_, args) =>
        {
            if (!args.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var accepting = CanAddMediaFiles;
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
        _files.FfmpegDownload.Click += async (_, _) => await DownloadFfmpegAsync();
        _files.FfmpegCancel.Click += (_, _) => _ffmpegDownloadCts?.Cancel();
        _files.FfmpegImport.Click += async (_, _) => await ImportFfmpegFolderAsync();
        _files.FfmpegRefresh.Click += (_, _) => RefreshSubtitleActions();
        _files.RemoveMedia.Click += (_, _) => RemoveSelectedMedia();
        _files.ClearQueue.Click += (_, _) => ClearMediaQueue();
        _files.Convert.Click += async (_, _) => await TranscribeMediaAsync();
        _files.Stop.Click += (_, _) => CancelFileTranscription();
        _files.ManageModel.Click += (_, _) => ShowDestination(Destination.Speech);
        _files.SaveAllSrt.Click += (_, _) => DispatcherQueue.TryEnqueue(() => _ = ExportAllInFormatAsync(SubtitleFormat.SubRip));
        _files.SaveAllText.Click += (_, _) => DispatcherQueue.TryEnqueue(() => _ = ExportAllInFormatAsync(SubtitleFormat.Text));
        _files.SaveAllMerged.Click += (_, _) => DispatcherQueue.TryEnqueue(() => _ = ExportAllInFormatAsync(SubtitleFormat.MergedText));
        _files.SaveAllTimeline.Click += (_, _) => DispatcherQueue.TryEnqueue(() => _ = ExportAllInFormatAsync(SubtitleFormat.Timeline));
        _files.Export.Click += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (SelectedMedia is { CanExport: true } job)
                _ = ExportSelectedMediaAsync(job.Segments.Count == 0 ? SubtitleFormat.Timeline : SubtitleFormat.SubRip);
        });
        _files.ExportText.Click += (_, _) => DispatcherQueue.TryEnqueue(() => _ = ExportSelectedMediaAsync(SubtitleFormat.Text));
        _files.ExportTimeline.Click += (_, _) => DispatcherQueue.TryEnqueue(() => _ = ExportSelectedMediaAsync(SubtitleFormat.Timeline));
        _files.ExportMerged.Click += (_, _) => DispatcherQueue.TryEnqueue(() => _ = ExportSelectedMediaAsync(SubtitleFormat.MergedText));
        RefreshSubtitleActions();
    }

    private async void DropMedia(object sender, DragEventArgs args)
    {
        _files.SetDropHint(false);
        if (!CanAddMediaFiles || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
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
        if (!CanAddMediaFiles) return;
        try { AddMedia(NativeDialogs.OpenMedia(_hwnd)); }
        catch (Exception exception) { Inform(L10n.Get("Desktop.FilePickerFailed", exception.Message), InfoBarSeverity.Error); }
    }

    private async Task DownloadFfmpegAsync()
    {
        if (_ffmpegDownloadCts is not null || _quitting) return;
        var cts = new CancellationTokenSource();
        _ffmpegDownloadCts = cts;
        _files.FfmpegError.IsOpen = false;
        _files.FfmpegProgress.Value = 0;
        _files.FfmpegProgress.Visibility = Visibility.Visible;
        _files.FfmpegProgressText.Text = L10n.Get("Settings.OnboardingDownloading", 0);
        _files.FfmpegProgressText.Visibility = Visibility.Visible;
        RefreshSubtitleActions();

        var progress = new Progress<double>(ratio =>
        {
            var pct = Math.Clamp((int)Math.Round(ratio * 100), 0, 100);
            DispatcherQueue.TryEnqueue(() =>
            {
                _files.FfmpegProgress.Value = pct;
                _files.FfmpegProgressText.Text = L10n.Get("Settings.OnboardingDownloading", pct);
            });
        });

        try
        {
            await FfmpegTools.InstallAsync(progress, Settings.ModelDownloadProxy, cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _files.FfmpegError.Message = ex.Message;
            _files.FfmpegError.IsOpen = true;
        }
        finally
        {
            _ffmpegDownloadCts = null;
            cts.Dispose();
            _files.FfmpegProgress.Visibility = Visibility.Collapsed;
            _files.FfmpegProgressText.Visibility = Visibility.Collapsed;
            if (!_quitting) RefreshSubtitleActions();
        }
    }

    private async Task ImportFfmpegFolderAsync()
    {
        if (_ffmpegDownloadCts is not null || _quitting) return;
        var folder = NativeDialogs.OpenFolder(_hwnd);
        if (string.IsNullOrWhiteSpace(folder)) return;
        var cts = new CancellationTokenSource();
        _ffmpegDownloadCts = cts;
        _files.FfmpegError.IsOpen = false;
        RefreshSubtitleActions();
        try
        {
            await FfmpegTools.ImportAsync(folder, null, cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _files.FfmpegError.Message = ex.Message;
            _files.FfmpegError.IsOpen = true;
        }
        finally
        {
            _ffmpegDownloadCts = null;
            cts.Dispose();
            if (!_quitting) RefreshSubtitleActions();
        }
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
        if (firstAdded is not null && CanChooseSubtitleFiles) SelectMediaJob(firstAdded);
        RefreshSubtitleActions();
    }

    private void SelectMediaJob(MediaJob? job)
    {
        if (_selectedMedia == job) return;
        var previous = _selectedMedia;
        _selectedMedia = job;
        if (previous is not null) UpdateMediaCardStyle(previous);
        if (job is not null) UpdateMediaCardStyle(job);
        ShowSelectedMedia();
    }

    private void UpdateMediaCardStyle(MediaJob job)
    {
        var key = job == _selectedMedia ? "QueueItemCardSelected"
            : job.IsHovered ? "QueueItemCardHover"
            : "QueueItemCard";
        job.Card.Style = (Style)Application.Current.Resources[key];
    }

    private MediaJob AddMediaRow(string fullPath, bool fromSaved = false)
    {
        var job = new MediaJob(fullPath, fromSaved);
        var fileIcon = EditorIconTile(fromSaved ? "\uE8A5" : "\uE8B2", fromSaved ? BadgeTone.Info : BadgeTone.Accent, size: 28);
        var name = EditorText(job.Name);
        name.Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"];
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.VerticalAlignment = VerticalAlignment.Center;

        var topRow = new Grid { ColumnSpacing = 10 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.Children.Add(fileIcon);
        topRow.Children.Add(name);
        Grid.SetColumn(name, 1);

        job.StateBadge.HorizontalAlignment = HorizontalAlignment.Left;
        var bottomRow = new Grid { ColumnSpacing = 8 };
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottomRow.Children.Add(job.StateBadge);

        var polishLabel = L10n.Get("Settings.PolishFileSubtitles");
        var polishSlot = new Grid { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        if (!fromSaved)
        {
            job.Polish.Style = (Style)Application.Current.Resources["SettingsToggleStyle"];
            AutomationProperties.SetName(job.Polish, polishLabel);
            ToolTipService.SetToolTip(job.Polish, polishLabel);
            var llm = EditorText(polishLabel, secondary: true);
            llm.Style = (Style)Application.Current.Resources["SettingsDescriptionText"];
            llm.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetAccessibilityView(llm, AccessibilityView.Raw);
            job.PolishToggleRow.Children.Add(llm);
            job.PolishToggleRow.Children.Add(job.Polish);
            polishSlot.Children.Add(job.PolishToggleRow);
        }
        else
        {
            job.PolishToggleRow.Visibility = Visibility.Collapsed;
        }

        var sparkle = new FontIcon { Glyph = "\uE734", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAccessibilityView(sparkle, AccessibilityView.Raw);
        job.PolishAction.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            Children = { sparkle, new TextBlock { Text = polishLabel, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], VerticalAlignment = VerticalAlignment.Center } }
        };
        job.PolishAction.Click += async (_, _) => await PolishCompletedMediaAsync(job);
        polishSlot.Children.Add(job.PolishAction);
        bottomRow.Children.Add(polishSlot);
        Grid.SetColumn(polishSlot, 1);

        var content = new StackPanel { Spacing = 10, Children = { topRow, bottomRow } };
        job.Card.Child = content;
        job.Card.PointerEntered += (_, _) =>
        {
            job.IsHovered = true;
            UpdateMediaCardStyle(job);
        };
        job.Card.PointerExited += (_, _) =>
        {
            job.IsHovered = false;
            UpdateMediaCardStyle(job);
        };
        job.Card.PointerPressed += (_, args) =>
        {
            if (args.GetCurrentPoint(job.Card).Properties.IsLeftButtonPressed)
                SelectMediaJob(job);
        };
        ToolTipService.SetToolTip(job.Card, job.Path);
        _mediaQueue.Add(job);
        _files.MediaQueueList.Children.Add(job.Card);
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
            SelectMediaJob(job);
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
        _files.MediaQueueList.Children.RemoveAt(index);
        _selectedMedia = null;
        if (_mediaQueue.Count > 0)
            SelectMediaJob(_mediaQueue[Math.Min(index, _mediaQueue.Count - 1)]);
        else
            ShowSelectedMedia();
    }

    private void ClearMediaQueue()
    {
        if (_fileCancel is not null || _savingSubtitles || _mediaQueue.Count == 0) return;
        _mediaQueue.Clear();
        _files.MediaQueueList.Children.Clear();
        _selectedMedia = null;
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
        var hasErrorPlaceholder = job is { Segments.Count: 0 } && (job.Completed || job.Attempted && job != _runningMedia);
        _files.PreviewPlaceholder.Text = hasErrorPlaceholder ? job!.Detail : L10n.Get("Desktop.EmptySubtitleList");
        SetSubtitleStatus(job?.Detail ?? "", job?.StateTone ?? BadgeTone.Neutral);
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
                else if (index == 0 || previousJob == SelectedMedia) SelectMediaJob(job);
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
                        job.Polishing = true;
                        UpdateJobPolishVisual(job, available: false);
                        polishNotice = await PolishMediaAsync(job, polishService,
                            BatchPosition(position, pending.Length), cancellation.Token);
                        job.Polishing = false;
                        if (polishNotice is null) job.Polished = true;
                    }
                    job.Completed = true;
                    var summary = job.Segments.Count switch
                    {
                        0 when removedCue => L10n.Get("Desktop.SubtitleVocabularyRemovedAll"),
                        0 => L10n.Get("Desktop.TranscriptionCompleteNoSpeech"),
                        1 => L10n.Get("Desktop.TranscriptionCompleteSingleCue"),
                        _ => L10n.Get("Desktop.TranscriptionCompleteCues", job.Segments.Count)
                    };
                    SetMediaStatus(job, L10n.Get("Desktop.Completed"), polishNotice ?? summary,
                        polishNotice is not null ? BadgeTone.Warning : null);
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
                    job.Polishing = false;
                    _runningMedia = null;
                    previousJob = job;
                    if (job == SelectedMedia)
                    {
                        _files.SetCueStreamActive(false);
                        UpdateSelectedPreviewStatus(job);
                    }
                    UpdateJobPolishVisual(job, CanChooseSubtitleFiles);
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

    private async Task PolishCompletedMediaAsync(MediaJob job)
    {
        if (!CanChooseSubtitleFiles || !job.Completed || job.Polishing || job.Polished || job.Segments.Count == 0)
            return;
        using var cancellation = new CancellationTokenSource();
        var polishService = FindSubtitlePolishService(Settings);
        _fileCancel = cancellation;
        _runningMedia = job;
        job.Polishing = true;
        SelectMediaJob(job);
        RefreshSubtitleActions();
        try
        {
            var notice = await PolishMediaAsync(job, polishService, "", cancellation.Token);
            if (notice is null)
            {
                job.Polished = true;
                var summary = job.Segments.Count == 1
                    ? L10n.Get("Desktop.TranscriptionCompleteSingleCue")
                    : L10n.Get("Desktop.TranscriptionCompleteCues", job.Segments.Count);
                SetMediaStatus(job, L10n.Get("Desktop.Completed"), summary);
            }
            else
            {
                SetMediaStatus(job, L10n.Get("Desktop.Completed"), notice, BadgeTone.Warning);
            }
        }
        finally
        {
            job.Polishing = false;
            _runningMedia = null;
            _fileCancel = null;
            _files.SetProgress(null);
            if (!_quitting) RefreshSubtitleActions();
        }
    }

    private static void UpdateJobPolishVisual(MediaJob job, bool available)
    {
        if (job.Polishing || job.Polished)
        {
            job.PolishToggleRow.Visibility = Visibility.Collapsed;
            job.PolishAction.Visibility = Visibility.Collapsed;
        }
        else if (job.Completed && job.Segments.Count > 0)
        {
            job.PolishToggleRow.Visibility = Visibility.Collapsed;
            job.PolishAction.Visibility = Visibility.Visible;
            job.PolishAction.IsEnabled = available;
        }
        else if (!job.FromSaved)
        {
            job.PolishAction.Visibility = Visibility.Collapsed;
            job.PolishToggleRow.Visibility = Visibility.Visible;
            job.Polish.IsEnabled = available;
        }
        else
        {
            job.PolishAction.Visibility = Visibility.Collapsed;
            job.PolishToggleRow.Visibility = Visibility.Collapsed;
        }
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

    private async Task ExportAllInFormatAsync(SubtitleFormat format)
    {
        if (!CanChooseSubtitleFiles) return;
        var completed = _mediaQueue.Where(job => job.CanExport && !job.FromSaved &&
            (format == SubtitleFormat.Timeline ? job.HasTokens : job.Segments.Count != 0)).ToArray();
        if (completed.Length == 0) return;
        _savingSubtitles = true;
        RefreshSubtitleActions();
        try
        {
            var exported = 0;
            var extension = SubtitleFile.Extension(format);
            var message = "";
            foreach (var job in completed)
            {
                if (_quitting) return;
                var destination = Path.GetDirectoryName(job.Path);
                if (string.IsNullOrEmpty(destination)) continue;
                var name = Path.GetFileNameWithoutExtension(job.Name);
                var stem = Path.Combine(destination, name);
                for (var suffix = 2; Path.Exists(stem + extension); suffix++)
                    stem = Path.Combine(destination, $"{name} ({suffix})");
                try
                {
                    await SubtitleFile.WriteAsync(stem + extension, format, job.Segments,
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
            var summary = L10n.Get("Desktop.SubtitleSidecarsExported", exported, completed.Length);
            SetSubtitleStatus(summary + (message.Length == 0 ? "" : Environment.NewLine + message),
                message.Length == 0 ? BadgeTone.Success : BadgeTone.Warning);
        }
        catch (Exception exception)
        {
            if (!_quitting) SetSubtitleStatus(L10n.Get("Desktop.SubtitleExportFailed", exception.Message), BadgeTone.Error);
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
        if (CurrentDestination == Destination.LiveTranscription) RefreshLiveTranscription();
        var running = _fileCancel is not null;
        var available = CanChooseSubtitleFiles;
        var hasFiles = _mediaQueue.Count != 0;
        var hasMedia = _mediaQueue.Any(job => !job.FromSaved);
        var needsReadiness = !running && hasMedia;
        var modelReady = !needsReadiness || _models.IsReady(Settings.Speech, SpeechTask.File);
        var issue = needsReadiness ? SubtitleReadinessIssue(modelReady) : null;
        var canQueue = _mediaQueue.Any(job => !job.FromSaved && !job.Completed);
        var selected = SelectedMedia;
        var canStart = available && issue is null;
        var canExportText = selected is { CanExport: true, Segments.Count: > 0 };
        var canExportTimeline = selected is { CanExport: true, HasTokens: true };
        var hasCompleted = _mediaQueue.Any(job => job.CanExport && !job.FromSaved);
        var hasCompletedText = _mediaQueue.Any(job => job.CanExport && !job.FromSaved && job.Segments.Count > 0);
        var hasCompletedTimeline = _mediaQueue.Any(job => job.CanExport && !job.FromSaved && job.HasTokens);
        var canExportSelected = selected is { CanExport: true };
        _files.SetWorkspaceVisible(hasFiles);
        var ffmpegReady = IsFfmpegReady;
        var ffmpegBusy = _ffmpegDownloadCts is not null;
        _files.AllowDrop = CanAddMediaFiles;
        _files.FfmpegPanel.Visibility = !ffmpegReady ? Visibility.Visible : Visibility.Collapsed;
        _files.FfmpegDownload.IsEnabled = !ffmpegBusy;
        _files.FfmpegImport.IsEnabled = !ffmpegBusy;
        _files.FfmpegRefresh.IsEnabled = !ffmpegBusy;
        _files.FfmpegCancel.Visibility = ffmpegBusy ? Visibility.Visible : Visibility.Collapsed;
        foreach (var job in _mediaQueue)
            UpdateJobPolishVisual(job, available);
        _files.AddFilesEmpty.IsEnabled = _files.AddFiles.IsEnabled = CanAddMediaFiles;
        _files.OpenSavedEmpty.IsEnabled = _files.OpenSaved.IsEnabled = available;
        _files.RemoveMedia.IsEnabled = available && selected is not null;
        _files.ClearQueue.IsEnabled = available && hasFiles;
        _files.Convert.IsEnabled = canStart && canQueue;
        _files.Convert.Visibility = !running && hasMedia ? Visibility.Visible : Visibility.Collapsed;
        _files.Stop.IsEnabled = _fileCancel is { IsCancellationRequested: false };
        _files.Stop.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        _files.SaveAll.IsEnabled = available && hasCompleted;
        _files.SaveAll.Visibility = hasCompleted ? Visibility.Visible : Visibility.Collapsed;
        _files.SaveAllSrt.IsEnabled = _files.SaveAllText.IsEnabled = _files.SaveAllMerged.IsEnabled = hasCompletedText;
        _files.SaveAllTimeline.IsEnabled = hasCompletedTimeline;
        _files.Export.IsEnabled = available && canExportSelected;
        _files.Export.Visibility = canExportSelected ? Visibility.Visible : Visibility.Collapsed;
        _files.Export.Content = L10n.Get(canExportText ? "Settings.ExportSrt" : "Settings.ExportTimeline");
        _files.ExportText.IsEnabled = _files.ExportMerged.IsEnabled = canExportText;
        _files.ExportTimeline.IsEnabled = canExportText && canExportTimeline;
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

    private void SetMediaStatus(MediaJob job, string state, string detail, BadgeTone? detailTone = null)
    {
        job.State.Text = state;
        job.Detail = detail;
        var badgeTone = state == L10n.Get("Desktop.Completed") ? BadgeTone.Success
            : state == L10n.Get("Desktop.SubtitleFailed") ? BadgeTone.Error
            : state == L10n.Get("Desktop.TranscriptionCancelled") || state == L10n.Get("Desktop.CancellingTranscription") ? BadgeTone.Warning
            : state == L10n.Get("Desktop.SubtitleWorking") || state == L10n.Get("Desktop.Polishing") ? BadgeTone.Accent
            : BadgeTone.Neutral;
        var bannerTone = detailTone ?? badgeTone;
        job.StateTone = bannerTone;
        ApplyBadgeTone(job.StateBadge, badgeTone, state);
        AutomationProperties.SetName(job.Card, $"{job.Name}, {state}");
        if (job == SelectedMedia) SetSubtitleStatus(detail, bannerTone);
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

    private void SetSubtitleStatus(string text, BadgeTone tone = BadgeTone.Neutral)
    {
        _files.Status.Text = text;
        var selected = SelectedMedia;
        var redundant = selected is not null && (text == selected.State.Text ||
            selected.Segments.Count == 0 && text == _files.PreviewPlaceholder.Text ||
            selected == _runningMedia && selected.State.Text == L10n.Get("Desktop.SubtitleWorking"));
        var visible = text.Length != 0 && !redundant;
        _files.StatusBanner.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible)
        {
            var keys = BadgeStyleKeys(tone);
            _files.StatusBanner.Style = (Style)Application.Current.Resources[keys.Border];
            _files.Status.Style = (Style)Application.Current.Resources[keys.Text];
            _files.Status.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
        }
        if (visible && CurrentDestination == Destination.Subtitles)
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
