using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using LocalTypeless.Core;
using Windows.Foundation;

namespace LocalTypeless;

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
        _compact = args.NewSize.Width < CompactWidth;
        var narrowBadges = args.NewSize.Width < 560;
        HeroBadges.Orientation = narrowBadges ? Orientation.Vertical : Orientation.Horizontal;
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
        var visible = new[] { TranscriptPanel, SelectionPanel, OutputPanel }
            .Where(panel => panel.Visibility == Visibility.Visible)
            .ToArray();
        DetailsPanelsGrid.ColumnDefinitions.Clear();
        DetailsPanelsGrid.RowDefinitions.Clear();
        if (visible.Length == 0) return;

        if (_compact)
        {
            DetailsPanelsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var index = 0; index < visible.Length; index++)
            {
                DetailsPanelsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(visible[index], 0);
                Grid.SetRow(visible[index], index);
            }
        }
        else
        {
            DetailsPanelsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var index = 0; index < visible.Length; index++)
            {
                DetailsPanelsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(visible[index], index);
                Grid.SetRow(visible[index], 0);
            }
        }
    }

    internal void SetHeroStatus(string modelName, string? pillText, bool warning)
    {
        HeroModelText.Text = modelName;
        if (string.IsNullOrEmpty(pillText))
        {
            HeroStatusPill.Visibility = Visibility.Collapsed;
            return;
        }
        var borderKey = warning ? "BadgeWarningBorder" : "BadgeNeutralBorder";
        var textKey = warning ? "BadgeWarningText" : "BadgeNeutralText";
        HeroStatusPill.Style = (Style)Application.Current.Resources[borderKey];
        HeroStatusPillText.Style = (Style)Application.Current.Resources[textKey];
        HeroStatusPillText.Text = pillText;
        HeroStatusPill.Visibility = Visibility.Visible;
    }

    internal void SetShortcutState(bool hasDefaultShortcut)
    {
        ShortcutUnsetBadge.Visibility = hasDefaultShortcut ? Visibility.Collapsed : Visibility.Visible;
        ShortcutHint.Text = L10n.Get(hasDefaultShortcut ? "Settings.DictationShortcutHint" : "Settings.DictationShortcutUnsetHint");
    }

    internal void ShowDetails(DictationDetails details)
    {
        EmptyDetails.Visibility = Visibility.Collapsed;
        Details.Visibility = Visibility.Visible;
        DetailsTimeText.Text = details.RecordedAt.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);
        DetailsAudioText.Text = L10n.Get("Desktop.DetailAudioDuration", FormatDuration(details.AudioDuration));
        if (details.InferenceMs is { } inferenceMs)
        {
            DetailsInferenceText.Text = L10n.Get("Desktop.DetailInferenceMs", inferenceMs);
            DetailsInferenceBadge.Visibility = Visibility.Visible;
        }
        else
        {
            DetailsInferenceBadge.Visibility = Visibility.Collapsed;
        }
        var backendLabel = ExtractBackendOnly(details.ActualBackend);
        if (backendLabel.Length > 0)
        {
            DetailsBackendText.Text = backendLabel;
            DetailsBackendBadge.Visibility = Visibility.Visible;
        }
        else
        {
            DetailsBackendBadge.Visibility = Visibility.Collapsed;
        }
        if (details.PolishMs is { } polishMs)
        {
            DetailsPolishText.Text = L10n.Get("Desktop.DetailPolishMs", polishMs);
            DetailsPolishBadge.Visibility = Visibility.Visible;
        }
        else
        {
            DetailsPolishBadge.Visibility = Visibility.Collapsed;
        }
        if (details.FallbackOccurred && !string.IsNullOrWhiteSpace(details.RequestedBackend) && !string.IsNullOrWhiteSpace(details.ActualBackend))
        {
            DetailsFallbackText.Text = string.IsNullOrWhiteSpace(details.FallbackReason)
                ? L10n.Get("Desktop.DetailFallbackNotice", details.RequestedBackend, details.ActualBackend)
                : L10n.Get("Desktop.DetailFallbackNoticeWithReason", details.RequestedBackend, details.ActualBackend, details.FallbackReason);
            DetailsFallbackBanner.Visibility = Visibility.Visible;
        }
        else
        {
            DetailsFallbackBanner.Visibility = Visibility.Collapsed;
        }
        if (details.Role is { Length: > 0 } role)
        {
            DetailsRoleText.Text = role;
            DetailsRoleBadge.Visibility = Visibility.Visible;
        }
        else
        {
            DetailsRoleBadge.Visibility = Visibility.Collapsed;
        }
        ApplyOutcomeStyle(details.Tone, details.BadgeText, details.NoticeText);
        TranscriptText.Text = details.Transcript;
        SelectionText.Text = details.Selection ?? "";
        SelectionPanel.Visibility = details.Selection is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        OutputHeading.Text = L10n.Get(details.Polished ? "Settings.LlmResult" : "Settings.DeliveredText");
        OutputText.Text = details.Text;
        OutputPanel.Visibility = details.Polished || details.Text != details.Transcript ? Visibility.Visible : Visibility.Collapsed;
        UpdateSourceLayout();
    }

    private static string ExtractBackendOnly(string? actualBackend)
    {
        if (string.IsNullOrWhiteSpace(actualBackend)) return "";
        var trimmed = actualBackend.Trim();
        var open = trimmed.LastIndexOf('(');
        var close = trimmed.LastIndexOf(')');
        if (open >= 0 && close > open + 1)
            return trimmed[(open + 1)..close].Trim();
        return trimmed;
    }

    private void ApplyOutcomeStyle(DictationOutcomeTone tone, string badgeText, string? noticeText)
    {
        var (borderKey, textKey, iconKey, glyph) = tone switch
        {
            DictationOutcomeTone.Success => ("BadgeSuccessBorder", "BadgeSuccessText", "BadgeSuccessIcon", "\uE73E"),
            DictationOutcomeTone.Error => ("BadgeErrorBorder", "BadgeErrorText", "BadgeErrorIcon", "\uEA39"),
            DictationOutcomeTone.Warning => ("BadgeWarningBorder", "BadgeWarningText", "BadgeWarningIcon", "\uE7BA"),
            _ => ("BadgeNeutralBorder", "BadgeNeutralText", "BadgeNeutralIcon", "\uE946")
        };
        DetailsStateBadge.Style = (Style)Application.Current.Resources[borderKey];
        DetailsStateBadgeText.Style = (Style)Application.Current.Resources[textKey];
        DetailsStateIcon.Style = (Style)Application.Current.Resources[iconKey];
        DetailsStateIcon.Glyph = glyph;
        DetailsStateBadgeText.Text = badgeText;
        DetailsStateBadge.Visibility = string.IsNullOrEmpty(badgeText) ? Visibility.Collapsed : Visibility.Visible;

        if (string.IsNullOrWhiteSpace(noticeText) || noticeText == badgeText)
        {
            DetailsStatusBanner.Visibility = Visibility.Collapsed;
            return;
        }
        var noticeTone = tone == DictationOutcomeTone.Success ? ("BadgeNeutralBorder", "BadgeNeutralText") : (borderKey, textKey);
        DetailsStatusBanner.Style = (Style)Application.Current.Resources[noticeTone.Item1];
        DetailsStatus.Style = (Style)Application.Current.Resources[noticeTone.Item2];
        DetailsStatus.Text = noticeText;
        DetailsStatusBanner.Visibility = Visibility.Visible;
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

public sealed record HistoryRow(string Time, string Text, bool ShowDivider = true)
{
    public Visibility DividerVisibility => ShowDivider ? Visibility.Visible : Visibility.Collapsed;
}

internal enum DictationOutcomeTone { Success, Warning, Error, Neutral }

internal sealed record DictationDetails(DateTimeOffset RecordedAt, TimeSpan AudioDuration, string Transcript, string? Selection,
    string? Role, string Text, bool Polished, string BadgeText, DictationOutcomeTone Tone, string? NoticeText = null,
    long? InferenceMs = null, long? PolishMs = null,
    string? RequestedBackend = null, string? ActualBackend = null, bool FallbackOccurred = false, string? FallbackReason = null);
