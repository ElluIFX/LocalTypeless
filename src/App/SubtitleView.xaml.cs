using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenTypeless.Core;
using OpenTypeless.Speech;
using Windows.Foundation.Metadata;
using Windows.UI.ViewManagement;

namespace OpenTypeless;

public sealed partial class SubtitleView : UserControl
{
    private const double StackedWorkspaceWidth = 760;
    private readonly UISettings _appearance = new();
    private readonly bool _observesMotion = ApiInformation.IsEventPresent("Windows.UI.ViewManagement.UISettings", "AnimationsEnabledChanged");
    private TranscriptionProgress? _progress;
    private string? _progressActivity;
    private bool? _stacked;
    private bool _draggingFiles;
    private bool _scrollQueued;

    public SubtitleView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (_observesMotion) _appearance.AnimationsEnabledChanged += MotionChanged;
            UpdateProgress();
            FollowNewestCue();
        };
        Unloaded += (_, _) =>
        {
            if (_observesMotion) _appearance.AnimationsEnabledChanged -= MotionChanged;
            Progress.IsActive = false;
            SetDropHint(false);
        };
    }

    internal void SetWorkspaceVisible(bool visible)
    {
        EmptyFiles.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        Workspace.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible) SetDropHint(false);
    }

    internal void SetDropHint(bool draggingFiles)
    {
        if (_draggingFiles == draggingFiles) return;
        _draggingFiles = draggingFiles;
        DropHint.Text = L10n.Get(draggingFiles ? "Settings.SubtitleDropReady" : "Settings.SubtitleDropHint");
    }

    internal void SetProgress(TranscriptionProgress? progress, string? activity = null)
    {
        _progress = progress;
        _progressActivity = activity;
        UpdateProgress();
    }

    internal void SetCueStreamActive(bool active)
    {
        FollowLatest.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (active) FollowNewestCue();
    }

    internal void ReplaceCues(IEnumerable<CueRow> rows)
    {
        Cues.Items.Clear();
        foreach (var row in rows) Cues.Items.Add(row);
        UpdatePreview();
        if (Cues.Items.Count > 0 && FollowLatest.Visibility != Visibility.Visible && Cues.IsLoaded)
            Cues.ScrollIntoView(Cues.Items[0]);
    }

    internal void AppendCue(CueRow row)
    {
        Cues.Items.Add(row);
        UpdatePreview();
        FollowNewestCue();
    }

    private void OnWorkspaceSizeChanged(object sender, SizeChangedEventArgs args)
    {
        var stacked = args.NewSize.Width < StackedWorkspaceWidth;
        MediaQueueScroll.MaxHeight = stacked ? Math.Clamp(args.NewSize.Height * .28, 128, 216) : double.PositiveInfinity;
        EmptyActions.Orientation = TaskButtons.Orientation = args.NewSize.Width < 380 ? Orientation.Vertical : Orientation.Horizontal;
        if (_stacked == stacked) return;
        _stacked = stacked;
        var availableSpace = new GridLength(1, GridUnitType.Star);
        QueueColumn.Width = stacked ? availableSpace : new GridLength(320);
        TranscriptColumn.Width = stacked ? new GridLength(0) : availableSpace;
        QueueRow.Height = stacked ? GridLength.Auto : availableSpace;
        TranscriptRow.Height = stacked ? availableSpace : new GridLength(0);
        Workspace.ColumnSpacing = stacked ? 0 : 14;
        Workspace.RowSpacing = stacked ? 12 : 0;
        Grid.SetRow(TranscriptPane, stacked ? 1 : 0);
        Grid.SetColumn(TranscriptPane, stacked ? 0 : 1);
    }

    private void MotionChanged(UISettings sender, UISettingsAnimationsEnabledChangedEventArgs args) =>
        DispatcherQueue.TryEnqueue(UpdateProgress);

    private void UpdateProgress()
    {
        var fraction = _progress?.Fraction;
        var showRing = _progress is not null && (fraction is not null || _appearance.AnimationsEnabled);
        Progress.IsIndeterminate = fraction is null;
        Progress.Value = fraction ?? 0;
        Progress.IsActive = showRing && IsLoaded;
        Progress.Visibility = showRing ? Visibility.Visible : Visibility.Collapsed;
        ProgressPercent.Text = fraction?.ToString("P0", CultureInfo.CurrentUICulture) ?? "";
        ActivityGlyph.Visibility = showRing ? Visibility.Collapsed : Visibility.Visible;
        ActivityGlyph.Glyph = _progress is null ? "\uE8B2" : "\uE823";
        AutomationProperties.SetHelpText(Progress, _progressActivity ?? (fraction is { } value
            ? L10n.Get("Desktop.TranscriptionFraction", value) : L10n.Get("Desktop.TranscribingUnknownDuration")));
    }

    private void UpdatePreview()
    {
        var hasCues = Cues.Items.Count != 0;
        Cues.Visibility = hasCues ? Visibility.Visible : Visibility.Collapsed;
        PreviewEmptyPanel.Visibility = hasCues ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnFollowLatestChecked(object sender, RoutedEventArgs args) => FollowNewestCue();

    private bool ShouldFollow => Cues is { IsLoaded: true } && Cues.Items.Count > 0 &&
        FollowLatest is { Visibility: Visibility.Visible, IsChecked: true };

    private void FollowNewestCue()
    {
        if (_scrollQueued || !ShouldFollow) return;
        _scrollQueued = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _scrollQueued = false;
            if (ShouldFollow) Cues.ScrollIntoView(Cues.Items[Cues.Items.Count - 1]);
        });
    }
}

public sealed record CueRow(string Stamp, string Text);
