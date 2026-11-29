using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenTypeless.Core;
using Windows.Foundation;

namespace OpenTypeless;

public sealed partial class DictationView : UserControl
{
    private const double CompactWidth = 620;
    private readonly LineSegment[] _ends = new LineSegment[8];
    private readonly PathFigure[] _bars = new PathFigure[8];
    private readonly float[] _recentLevels = new float[8];
    private bool _recording;
    private bool _compact;
    internal event Action<CopyButton, string>? HistoryCopyRequested;

    public DictationView()
    {
        InitializeComponent();
        var geometry = new PathGeometry();
        for (int index = 0; index < _bars.Length; index++)
        {
            var end = _ends[index] = new LineSegment();
            var bar = _bars[index] = new PathFigure();
            bar.Segments.Add(end);
            geometry.Figures.Add(bar);
            RenderBar(index, 0);
        }
        LiveSignal.Data = geometry;
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs args)
    {
        var compactRecording = args.NewSize.Width < 520;
        Grid.SetColumn(ShortcutSettings, compactRecording ? 0 : 1);
        Grid.SetColumnSpan(ShortcutSettings, compactRecording ? 3 : 2);
        _compact = args.NewSize.Width < CompactWidth;
        PlaceColumns(CountMetrics, TimeMetrics);
        PlaceColumns(HistoryDateNavigation, HistoryQuickFilters);
        UpdateSourceLayout();
    }

    private void PlaceColumns(FrameworkElement first, FrameworkElement second)
    {
        var span = _compact ? 2 : 1;
        Grid.SetColumnSpan(first, span);
        Grid.SetColumnSpan(second, span);
        Grid.SetColumn(second, _compact ? 0 : 1);
        Grid.SetRow(second, _compact ? 1 : 0);
    }

    private void UpdateSourceLayout()
    {
        PlaceColumns(TranscriptPanel, SelectionPanel);
        if (SelectionPanel.Visibility == Visibility.Collapsed) Grid.SetColumnSpan(TranscriptPanel, 2);
    }

    internal void ShowDetails(DictationDetails details)
    {
        EmptyDetails.Visibility = Visibility.Collapsed;
        Details.Visibility = Visibility.Visible;
        var time = details.RecordedAt.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);
        var duration = FormatDuration(details.AudioDuration);
        DetailsMetadata.Text = details.Role is { } role ? $"{time} · {duration} · {role}" : $"{time} · {duration}";
        TranscriptText.Text = details.Transcript;
        SelectionText.Text = details.Selection ?? "";
        SelectionPanel.Visibility = details.Selection is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        UpdateSourceLayout();
        OutputHeading.Text = L10n.Get(details.Polished ? "Settings.LlmResult" : "Settings.DeliveredText");
        OutputText.Text = details.Text;
        OutputPanel.Visibility = details.Polished || details.Text != details.Transcript ? Visibility.Visible : Visibility.Collapsed;
        DetailsStatus.Text = details.Status;
        DetailsStatus.Visibility = details.Status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal static string FormatDuration(TimeSpan duration) => duration.TotalMinutes < 1
        ? L10n.Get("Desktop.DurationSeconds", (int)duration.TotalSeconds)
        : duration.TotalHours < 1
            ? L10n.Get("Desktop.DurationMinutes", (int)duration.TotalMinutes)
            : L10n.Get("Desktop.DurationHours", (int)duration.TotalHours, duration.Minutes);

    private void CopyHistoryText(object sender, RoutedEventArgs args)
    {
        if (sender is CopyButton { Tag: string text } button) HistoryCopyRequested?.Invoke(button, text);
    }

    internal void SetRecording(bool recording)
    {
        if (_recording == recording) return;
        _recording = recording;
        if (recording)
            for (var index = 0; index < _recentLevels.Length; index++)
                if (_recentLevels[index] != 0) RenderBar(index, 0);
        IdleSignal.Visibility = recording ? Visibility.Collapsed : Visibility.Visible;
        LiveSignal.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void AddAudioLevel(float level)
    {
        if (!_recording) return;
        level = float.IsFinite(level) ? Math.Clamp(level, 0, 1) : 0;
        var last = _recentLevels.Length - 1;
        for (var index = 0; index < last; index++)
            if (_recentLevels[index] != _recentLevels[index + 1]) RenderBar(index, _recentLevels[index + 1]);
        if (_recentLevels[last] != level) RenderBar(last, level);
    }

    private void RenderBar(int index, float level)
    {
        _recentLevels[index] = level;
        var x = 5 + index * 13;
        var amplitude = 3 + 28 * Math.Sqrt(level);
        _bars[index].StartPoint = new Point(x, 35 - amplitude);
        _ends[index].Point = new Point(x, 35 + amplitude);
    }
}

public sealed record HistoryRow(string Time, string Text);

internal sealed record DictationDetails(DateTimeOffset RecordedAt, TimeSpan AudioDuration, string Transcript, string? Selection,
    string? Role, string Text, bool Polished, string Status);
