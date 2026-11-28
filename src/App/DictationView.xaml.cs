using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace OpenTypeless;

public sealed partial class DictationView : UserControl
{
    private const double CompactWidth = 460;
    private readonly LineSegment[] _ends = new LineSegment[8];
    private readonly PathFigure[] _bars = new PathFigure[8];
    private readonly float[] _recentLevels = new float[8];
    private bool _recording;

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
        var orientation = args.NewSize.Width < CompactWidth ? Orientation.Vertical : Orientation.Horizontal;
        if (RecordingActions.Orientation != orientation) RecordingActions.Orientation = orientation;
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
