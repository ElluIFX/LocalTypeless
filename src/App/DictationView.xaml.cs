using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace OpenTypeless;

public sealed partial class DictationView : UserControl
{
    private readonly LineSegment[] _ends = new LineSegment[8];
    private readonly PathFigure[] _bars = new PathFigure[8];
    private readonly float[] _recentLevels = new float[8];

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
        }
        LiveSignal.Data = geometry;
        RenderLevels();
    }

    internal void SetRecording(bool recording)
    {
        IdleSignal.Visibility = recording ? Visibility.Collapsed : Visibility.Visible;
        LiveSignal.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
        if (!recording)
        {
            Array.Clear(_recentLevels);
            RenderLevels();
        }
    }

    internal void AddAudioLevel(float level)
    {
        Array.Copy(_recentLevels, 1, _recentLevels, 0, _recentLevels.Length - 1);
        _recentLevels[^1] = Math.Clamp(level, 0, 1);
        RenderLevels();
    }

    private void RenderLevels()
    {
        for (int index = 0; index < _bars.Length; index++)
        {
            var x = 5 + index * 13;
            var amplitude = 3 + 28 * Math.Sqrt(_recentLevels[index]);
            _bars[index].StartPoint = new Point(x, 35 - amplitude);
            _ends[index].Point = new Point(x, 35 + amplitude);
        }
    }
}
