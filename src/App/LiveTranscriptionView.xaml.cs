using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using LocalTypeless.Core;
using LocalTypeless.Speech;

namespace LocalTypeless;

public sealed partial class LiveTranscriptionView : UserControl
{
    private readonly ObservableCollection<LiveTranscriptRow> _rows = [];
    private readonly Border[] _micBars;
    private readonly Border[] _systemBars;
    private LiveTranscriptRow? _draft;
    private ScrollViewer? _scroll;
    private bool _follow = true;
    private bool _scrollQueued;
    private bool _active;

    public LiveTranscriptionView()
    {
        InitializeComponent();
        Transcript.ItemsSource = _rows;
        _micBars = CreateMeter(MicBars);
        _systemBars = CreateMeter(SystemBars);
        Loaded += (_, _) => FollowTail();
    }

    internal void DisplayOptions(LiveTranscriptionSettings options, bool serviceConfigured, string segmentPreset, string polishPreset)
    {
        MicMeter.Visibility = options.Source == LiveAudioSource.System ? Visibility.Collapsed : Visibility.Visible;
        SystemMeter.Visibility = options.Source == LiveAudioSource.Microphone ? Visibility.Collapsed : Visibility.Visible;
        PolishToggle.IsEnabled = serviceConfigured || options.Polish;
        PolishServiceHint.Visibility = serviceConfigured ? Visibility.Collapsed : Visibility.Visible;
        PolishOptions.Visibility = options.Polish ? Visibility.Visible : Visibility.Collapsed;
        TranslationLanguageBox.Visibility = options.Translate ? Visibility.Visible : Visibility.Collapsed;
        CaptionOptions.Visibility = options.CaptionOverlay ? Visibility.Visible : Visibility.Collapsed;
        SetPresetLabel(SegmentChoice, "Desktop.LiveSegmentation", segmentPreset);
        SetPresetLabel(PaceChoice, "Desktop.LivePolishPace", polishPreset);
        CaptionSegments.Header = L10n.Get("Desktop.LiveCaptionSegments", options.CaptionSegments);
        CaptionOpacity.Header = L10n.Get("Desktop.LiveCaptionOpacity", options.CaptionOpacity);
        CaptionFontSize.Header = L10n.Get("Desktop.LiveCaptionFontSize", options.CaptionFontSize);
        CaptionWidth.Header = L10n.Get("Desktop.LiveCaptionWidth", options.CaptionWidth);
        foreach (var row in _rows) row.SetTimestamps(options.ShowTimestamps);
    }

    private static void SetPresetLabel(Slider slider, string titleKey, string presetKey)
    {
        var label = L10n.Get("Desktop.LivePresetLabel", L10n.Get(titleKey), L10n.Get(presetKey));
        slider.Header = label;
        AutomationProperties.SetName(slider, label);
    }

    internal void SetState(string activity, bool active, bool stopping, string? startHint)
    {
        _active = active;
        Activity.Text = activity;
        ActivityDot.Opacity = active && !stopping ? 1 : 0.45;
        SourceChoice.IsEnabled = !active;
        SegmentChoice.IsEnabled = !active;
        StartText.Text = L10n.Get(active ? "Desktop.LiveStop" : "Desktop.LiveStart");
        StartGlyph.Glyph = active ? "\uE71A" : "\uE7C8";
        AutomationProperties.SetName(StartStop, StartText.Text);
        StartStop.IsEnabled = active ? !stopping : startHint is null;
        StartHint.Text = active ? "" : startHint ?? "";
        StartHint.Visibility = StartHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        RefreshTranscript();
    }

    internal void SetLevel(TimeSpan elapsed, float microphone, float system)
    {
        var time = LiveTranscriptRow.FormatClock(elapsed);
        if (Clock.Text != time) Clock.Text = time;
        UpdateMeter(_micBars, microphone);
        UpdateMeter(_systemBars, system);
    }

    internal void ResetTranscript()
    {
        _draft = null;
        _rows.Clear();
        _follow = true;
        Notice.IsOpen = false;
        SetLevel(TimeSpan.Zero, 0, 0);
        RefreshTranscript();
    }

    internal LiveTranscriptRow? ApplyUpdate(LiveTranscriptUpdate update, bool showTimestamps)
    {
        if (update.Segment is not { } segment)
        {
            if (_draft?.Id == update.Id) ClearDraft();
            return null;
        }
        if (_draft?.Id != update.Id)
        {
            ClearDraft();
            _draft = new LiveTranscriptRow(update.Id, showTimestamps, segment, !update.IsFinal);
            _rows.Add(_draft);
        }
        else _draft.Update(segment, !update.IsFinal);

        var finalized = update.IsFinal ? _draft : null;
        if (finalized is not null) _draft = null;
        RefreshTranscript();
        FollowTail();
        return finalized;
    }

    internal void ClearDraft()
    {
        if (_draft is null) return;
        _rows.Remove(_draft);
        _draft = null;
        RefreshTranscript();
    }

    internal void SetExportEnabled(bool enabled) => SaveMenu.IsEnabled = enabled;

    internal void Inform(string text, InfoBarSeverity severity)
    {
        Notice.Message = text;
        Notice.Severity = severity;
        Notice.IsOpen = true;
    }

    private void RefreshTranscript()
    {
        Transcript.Visibility = _rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyTranscript.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyHint.Text = L10n.Get(_active ? "Desktop.LiveWaiting" : "Desktop.LiveEmpty");
        JumpToTail.Visibility = _rows.Count != 0 && !_follow ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FollowTail()
    {
        if (!_follow || _scrollQueued || _rows.Count == 0 || !IsLoaded) return;
        _scrollQueued = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _scrollQueued = false;
            if (!_follow || _rows.Count == 0 || !IsLoaded) return;
            if (_scroll is null && FindScroll(Transcript) is { } scroll)
            {
                _scroll = scroll;
                scroll.ViewChanged += (_, _) =>
                {
                    _follow = scroll.ScrollableHeight - scroll.VerticalOffset < 40;
                    JumpToTail.Visibility = _follow ? Visibility.Collapsed : Visibility.Visible;
                };
            }
            Transcript.ScrollIntoView(_rows[^1]);
        });
    }

    private void JumpToTailClicked(object sender, RoutedEventArgs args)
    {
        _follow = true;
        JumpToTail.Visibility = Visibility.Collapsed;
        FollowTail();
    }

    private static ScrollViewer? FindScroll(DependencyObject root)
    {
        if (root is ScrollViewer scroll) return scroll;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            if (FindScroll(VisualTreeHelper.GetChild(root, index)) is { } child) return child;
        return null;
    }

    private void WorkspaceSizeChanged(object sender, SizeChangedEventArgs args)
    {
        var stacked = args.NewSize.Width < 690;
        var fill = new GridLength(1, GridUnitType.Star);
        ControlColumn.Width = stacked ? fill : new GridLength(268);
        TranscriptColumn.Width = stacked ? new GridLength(0) : fill;
        ControlRow.Height = stacked ? GridLength.Auto : fill;
        TranscriptRow.Height = stacked ? fill : new GridLength(0);
        Workspace.ColumnSpacing = stacked ? 0 : 16;
        Workspace.RowSpacing = stacked ? 12 : 0;
        Grid.SetRow(TranscriptPane, stacked ? 1 : 0);
        Grid.SetColumn(TranscriptPane, stacked ? 0 : 1);
        var controlsBelow = (stacked ? args.NewSize.Width : args.NewSize.Width - 284) < 400;
        Grid.SetColumn(TranscriptActions, controlsBelow ? 0 : 1);
        Grid.SetRow(TranscriptActions, controlsBelow ? 1 : 0);

        if (stacked == (CompactOptions.Content is not null)) return;
        Recorder.ColumnSpacing = stacked ? 8 : 0;
        CompactOptionsColumn.Width = CompactStartColumn.Width = stacked ? GridLength.Auto : new GridLength(0);
        WideOptionsRow.Height = stacked ? new GridLength(0) : fill;
        Grid.SetRow(StartControls, stacked ? 1 : 3);
        Grid.SetColumn(StartControls, stacked ? 2 : 0);
        CompactOptionsButton.Visibility = stacked ? Visibility.Visible : Visibility.Collapsed;
        if (stacked)
        {
            WideOptions.Content = null;
            CompactOptions.Content = OptionsScroll;
        }
        else
        {
            CompactOptionsButton.Flyout.Hide();
            CompactOptions.Content = null;
            WideOptions.Content = OptionsScroll;
        }
    }

    private Border[] CreateMeter(Grid grid)
    {
        const int count = 23;
        var bars = new Border[count];
        var style = (Style)Resources["LiveMeterBar"];
        for (var i = 0; i < count; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var bar = new Border
            {
                Style = style,
                Opacity = .2
            };
            Grid.SetColumn(bar, i);
            grid.Children.Add(bar);
            bars[i] = bar;
        }
        return bars;
    }

    private static void UpdateMeter(Border[] bars, float level)
    {
        var active = (int)Math.Round(Math.Sqrt(level) * bars.Length);
        for (var i = 0; i < bars.Length; i++) bars[i].Opacity = i < active ? 1 : .2;
    }
}

public sealed class LiveTranscriptRow(long id, bool showTimestamps, SpeechSegment segment, bool draft) : INotifyPropertyChanged
{
    private bool _showTimestamps = showTimestamps;
    private bool _draft = draft;
    private string? _polished;
    internal long Id { get; } = id;
    internal SpeechSegment Segment { get; private set; } = segment;
    internal bool PolishPending { get; set; }
    public string Text => _polished ?? Segment.Text;
    public string Timestamp => FormatClock(Segment.Start);
    public double TextOpacity => _draft ? .61 : 1;
    public Visibility TimestampVisibility => _showTimestamps ? Visibility.Visible : Visibility.Collapsed;
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void SetTimestamps(bool show)
    {
        if (_showTimestamps == show) return;
        _showTimestamps = show;
        PropertyChanged?.Invoke(this, new(nameof(TimestampVisibility)));
    }

    internal void Update(SpeechSegment value, bool isDraft)
    {
        Segment = value;
        _draft = isDraft;
        PropertyChanged?.Invoke(this, new(nameof(Text)));
        PropertyChanged?.Invoke(this, new(nameof(Timestamp)));
        PropertyChanged?.Invoke(this, new(nameof(TextOpacity)));
    }

    internal void ApplyPolish(string text)
    {
        _polished = text;
        PropertyChanged?.Invoke(this, new(nameof(Text)));
    }

    internal static string FormatClock(TimeSpan time) => time.TotalHours >= 1
        ? $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}"
        : $"{time.Minutes:00}:{time.Seconds:00}";
}
