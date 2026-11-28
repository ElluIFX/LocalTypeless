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
    private CancellationTokenSource? _fileCancel;
    private string? _mediaPath;
    private readonly List<SpeechSegment> _subtitleSegments = [];
    private bool _fileCompleted;
    private bool _savingSubtitles;

    private void SetupFiles()
    {
        _files.SelectFile.Click += (_, _) => DispatcherQueue.TryEnqueue(SelectMedia);
        _files.Convert.Click += async (_, _) => await TranscribeMediaAsync();
        _files.Stop.Click += (_, _) => CancelFileTranscription();
        _files.ManageModel.Click += (_, _) => Nav.SelectedItem = SettingsEntry;
        _files.Export.Click += (_, _) => DispatcherQueue.TryEnqueue(() => _ = ExportSubtitlesAsync());
        RefreshSubtitleActions();
    }

    private void SelectMedia()
    {
        if (_quitting || _fileCancel is not null || _savingSubtitles)
        {
            return;
        }
        try
        {
            var path = NativeDialogs.OpenMedia(_hwnd);
            if (path is null)
            {
                return;
            }

            _mediaPath = path;
            _files.FileName.Text = Path.GetFileName(path);
            _files.FileDetail.Text = path;
            ClearSubtitleResult();
            SetSubtitleProgress(null);
            SetSubtitleStatus("");
            RefreshSubtitleActions();
        }
        catch (Exception exception)
        {
            Inform(L10n.Get("Desktop.FilePickerFailed", exception.Message), InfoBarSeverity.Error);
        }
    }

    private async Task TranscribeMediaAsync()
    {
        if (_quitting || _fileCancel is not null || _modelOperation is not null || _savingSubtitles || _mediaPath is not { } path)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        var settings = Settings;
        _fileCancel = cancellation;
        ClearSubtitleResult();
        RefreshSubtitleActions();
        SetSubtitleProgress(new TranscriptionProgress(TimeSpan.Zero, null));
        SetSubtitleStatus(L10n.Get("Desktop.ReadingAudio"));

        try
        {
            if (!_models.IsReady(settings.Speech.ModelId, SpeechTask.File))
            {
                SetSubtitleProgress(null);
                SetSubtitleStatus(L10n.Get("Desktop.InstallSubtitleModel"));
                return;
            }
            if (FfmpegTools.Find() is null)
            {
                SetSubtitleProgress(null);
                SetSubtitleStatus(L10n.Get("Desktop.FfmpegMissing"));
                return;
            }

            var vocabulary = settings.Vocabulary.ToArray();
            var options = new SpeechOptions(PreferredTerms: Vocabulary.PreferredTerms(vocabulary),
                Task: SpeechTask.File, Settings: settings.Speech);
            var progress = new Progress<TranscriptionProgress>(update =>
            {
                if (_fileCancel != cancellation || cancellation.IsCancellationRequested || _quitting)
                {
                    return;
                }
                SetSubtitleProgress(update);
                var elapsed = FormatCueTime(update.Processed);
                SetSubtitleStatus(update.Total is { } total
                    ? L10n.Get("Desktop.TranscribedDurationWithTotal", elapsed, FormatCueTime(total))
                    : L10n.Get("Desktop.TranscribedDuration", elapsed), announce: false);
            });

            var transcription = new FileTranscription(_recognizer);
            await foreach (var segment in transcription.TranscribeAsync(path, options, progress, cancellation.Token))
            {
                cancellation.Token.ThrowIfCancellationRequested();
                var text = Vocabulary.Apply(segment.Text, vocabulary);
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }
                _subtitleSegments.Add(segment with { Text = text });
                _files.Cues.Items.Add(new CueRow(FormatCueTime(segment.Start), text));
                _files.Empty.Visibility = Visibility.Collapsed;
            }

            cancellation.Token.ThrowIfCancellationRequested();
            _fileCompleted = true;
            _files.Progress.IsIndeterminate = false;
            _files.Progress.Value = 1;
            AutomationProperties.SetHelpText(_files.Progress, L10n.Get("Desktop.Completed"));
            if (_subtitleSegments.Count == 0)
            {
                _files.Empty.Text = L10n.Get("Desktop.NoSpeechToTranscribe");
                SetSubtitleStatus(L10n.Get("Desktop.TranscriptionCompleteNoSpeech"));
            }
            else
            {
                SetSubtitleStatus(_subtitleSegments.Count == 1 ? L10n.Get("Desktop.TranscriptionCompleteSingleCue")
                    : L10n.Get("Desktop.TranscriptionCompleteCues", _subtitleSegments.Count));
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            SetSubtitleProgress(null);
            SetSubtitleStatus(L10n.Get("Desktop.TranscriptionCancelled"));
        }
        catch (Exception exception)
        {
            SetSubtitleProgress(null);
            DiagnosticLog.Failure("subtitles.recognition", exception);
            SetSubtitleStatus(DescribeTranscriptionError(exception));
        }
        finally
        {
            _fileCancel = null;
            RefreshSubtitleActions();
        }
    }

    private void CancelFileTranscription()
    {
        if (_fileCancel is not { IsCancellationRequested: false } cancellation)
        {
            return;
        }
        _files.Stop.IsEnabled = false;
        SetSubtitleStatus(L10n.Get("Desktop.CancellingTranscription"));
        cancellation.Cancel();
    }

    private async Task ExportSubtitlesAsync()
    {
        if (_quitting || !_fileCompleted || _savingSubtitles || _fileCancel is not null
            || _mediaPath is not { } path || _subtitleSegments.Count == 0)
        {
            return;
        }

        _savingSubtitles = true;
        RefreshSubtitleActions();
        try
        {
            var destination = NativeDialogs.SaveSubtitles(_hwnd, Path.ChangeExtension(Path.GetFileName(path), ".srt"));
            if (destination is null)
            {
                return;
            }
            if (string.Equals(Path.GetFullPath(destination), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            {
                SetSubtitleStatus(L10n.Get("Desktop.ChooseDifferentDestination"));
                return;
            }
            await FileTranscription.WriteSrtAsync(destination, _subtitleSegments);
            if (!_quitting)
            {
                SetSubtitleStatus(L10n.Get("Desktop.SubtitlesExported", Path.GetFileName(destination)));
            }
        }
        catch (Exception exception)
        {
            if (!_quitting)
            {
                SetSubtitleStatus(L10n.Get("Desktop.SubtitleExportFailed", exception.Message));
            }
        }
        finally
        {
            _savingSubtitles = false;
            if (!_quitting)
            {
                RefreshSubtitleActions();
            }
        }
    }

    private void ClearSubtitleResult()
    {
        _fileCompleted = false;
        _subtitleSegments.Clear();
        _files.Cues.Items.Clear();
        _files.Empty.Text = L10n.Get("Desktop.EmptySubtitleList");
        _files.Empty.Visibility = Visibility.Visible;
    }

    private void RefreshSubtitleActions()
    {
        var running = _fileCancel is not null;
        var available = !running && !_savingSubtitles && !_quitting;
        _files.SelectFile.IsEnabled = available;
        _files.Convert.IsEnabled = available && _modelOperation is null && _mediaPath is not null;
        _files.Stop.IsEnabled = running && !_fileCancel!.IsCancellationRequested;
        _files.Stop.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        _files.Export.IsEnabled = available && _fileCompleted && _subtitleSegments.Count > 0;
        _files.ManageModel.Visibility = !running && !_models.IsReady(Settings.Speech.ModelId, SpeechTask.File)
            ? Visibility.Visible : Visibility.Collapsed;
        if (_page == "settings") RefreshSettingsModelState();
    }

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
        {
            FrameworkElementAutomationPeer.FromElement(_files.Status)
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private static string FormatCueTime(TimeSpan time) => string.Create(CultureInfo.InvariantCulture,
        $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}");

    private static string DescribeTranscriptionError(Exception exception) => exception switch
    {
        FileNotFoundException file when Path.GetFileName(file.FileName) is { Length: > 0 } name
            => L10n.Get("Desktop.MediaMissing", name),
        FileNotFoundException => L10n.Get("Desktop.LocalModelUnavailable"),
        SpeechRuntimeUnavailableException => L10n.Get("Desktop.ExtractSpeechRuntime"),
        UnauthorizedAccessException => L10n.Get("Desktop.MediaReadDenied"),
        MediaWithoutAudioException => L10n.Get("Desktop.MediaWithoutAudio"),
        InvalidDataException => L10n.Get("Desktop.InvalidMedia"),
        _ => L10n.Get("Desktop.TranscriptionFailed", exception.Message)
    };
}
