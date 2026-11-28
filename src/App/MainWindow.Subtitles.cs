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
            Inform($"无法打开文件选择器：{exception.Message}", InfoBarSeverity.Error);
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
        SetSubtitleStatus("正在读取音轨");

        try
        {
            if (!_models.IsReady(settings.Speech.ModelId, SpeechTask.File))
            {
                SetSubtitleProgress(null);
                SetSubtitleStatus("请在设置中安装所选模型和字幕所需组件");
                return;
            }
            if (FfmpegTools.Find() is null)
            {
                SetSubtitleProgress(null);
                SetSubtitleStatus("找不到 FFmpeg。请将 ffmpeg.exe 和 ffprobe.exe 放入程序的 FFmpeg 文件夹，或加入 PATH");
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
                var duration = update.Total is { } total ? $" / {FormatCueTime(total)}" : "";
                SetSubtitleStatus($"已转写 {elapsed}{duration}", announce: false);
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
            AutomationProperties.SetHelpText(_files.Progress, "已完成");
            if (_subtitleSegments.Count == 0)
            {
                _files.Empty.Text = "未检测到可转写的语音";
                SetSubtitleStatus("转写完成，未检测到语音");
            }
            else
            {
                SetSubtitleStatus($"转写完成 · {_subtitleSegments.Count} 条字幕");
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            SetSubtitleProgress(null);
            SetSubtitleStatus("已取消转写");
        }
        catch (Exception exception)
        {
            SetSubtitleProgress(null);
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
        SetSubtitleStatus("正在取消转写");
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
                SetSubtitleStatus("请选择其他位置，避免覆盖源文件");
                return;
            }
            await FileTranscription.WriteSrtAsync(destination, _subtitleSegments);
            if (!_quitting)
            {
                SetSubtitleStatus($"已导出 {Path.GetFileName(destination)}");
            }
        }
        catch (Exception exception)
        {
            if (!_quitting)
            {
                SetSubtitleStatus($"无法导出字幕：{exception.Message}");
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
        _files.Empty.Text = "转写后，字幕将逐段显示在这里";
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
            ? $"已完成 {fraction:P0}" : "正在转写，音频总时长未知");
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
            => $"找不到文件 {name}，请重新选择",
        FileNotFoundException => "本地语音模型不可用，请在设置中检查模型文件",
        SpeechRuntimeUnavailableException => "无法加载语音识别组件，请确认程序已完整解压",
        UnauthorizedAccessException => "无法读取所选文件，请检查文件访问权限",
        MediaWithoutAudioException => "所选文件没有可转写的音轨",
        InvalidDataException => "无法读取音轨，请确认文件完整并且格式受支持",
        _ => $"转写失败：{exception.Message}"
    };
}
