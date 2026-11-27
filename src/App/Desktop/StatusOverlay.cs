using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI.ViewManagement;

namespace OpenTypeless.Desktop;

public sealed class StatusOverlay : IDisposable
{
    private const int Height = 48;
    private const int NormalWidth = 232;
    private const int MaximumWidth = 340;
    private readonly Window _window;
    private readonly nint _hwnd;
    private readonly WindowSubclass _subclass;
    private readonly DispatcherQueueTimer _timer;
    private readonly UISettings _settings = new();
    private readonly AccessibilitySettings _accessibility = new();
    private readonly Border _capsule;
    private readonly TextBlock _label;
    private readonly FontIcon _icon;
    private readonly ProgressRing _spinner;
    private readonly StackPanel _meter;
    private readonly Rectangle[] _bars = new Rectangle[5];
    private readonly SolidColorBrush _accent = new(ColorHelper.FromArgb(255, 122, 226, 207));
    private int _width;
    private bool _listening, _visible, _disposed;
    private float _level, _displayLevel;

    public StatusOverlay()
    {
        _window = new Window { Title = "OpenTypeless dictation status" };
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_window);
        var presenter = (OverlappedPresenter)_window.AppWindow.Presenter;
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = false;
        presenter.IsMinimizable = false;
        presenter.IsMaximizable = false;
        _window.AppWindow.IsShownInSwitchers = false;
        var style = GetWindowLong(_hwnd, -20);
        SetWindowLong(_hwnd, -20, (style & ~0x00040000) | 0x08000080);
        _subclass = new WindowSubclass(_hwnd, OnMessage);
        _timer = _window.DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(33);
        _timer.Tick += (_, _) => RenderLevel();

        _label = new TextBlock
        {
            FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
        };
        AutomationProperties.SetLiveSetting(_label, AutomationLiveSetting.Polite);
        _icon = new FontIcon { Glyph = "\uE720", FontSize = 16 };
        _spinner = new ProgressRing { Width = 17, Height = 17, IsIndeterminate = true };
        _meter = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        for (var index = 0; index < _bars.Length; index++)
        {
            var bar = new Rectangle { Width = 3, Height = 4, RadiusX = 1.5, RadiusY = 1.5, Fill = _accent,
                VerticalAlignment = VerticalAlignment.Center };
            _bars[index] = bar;
            _meter.Children.Add(bar);
        }

        var indicator = new Grid { Width = 20, VerticalAlignment = VerticalAlignment.Center };
        indicator.Children.Add(_icon);
        indicator.Children.Add(_spinner);
        var layout = new Grid { ColumnSpacing = 11, Padding = new Thickness(16, 0, 16, 0) };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_label, 1);
        Grid.SetColumn(_meter, 2);
        layout.Children.Add(indicator);
        layout.Children.Add(_label);
        layout.Children.Add(_meter);
        _capsule = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(Height / 2), Child = layout };
        _window.Content = _capsule;
        ApplyTheme();
    }

    public void Show(string text, bool listening = false, bool working = true)
    {
        if (_disposed) return;
        _label.Text = text;
        _label.Measure(new Windows.Foundation.Size(double.PositiveInfinity, Height));
        _width = Math.Clamp((int)Math.Ceiling(_label.DesiredSize.Width) + (listening ? 115 : 72), NormalWidth, MaximumWidth);
        _listening = listening;
        _meter.Visibility = listening ? Visibility.Visible : Visibility.Collapsed;
        ApplyTheme();
        var animate = !listening && working && _settings.AnimationsEnabled;
        _icon.Glyph = listening ? "\uE720" : working ? "\uE895" : "\uE946";
        _icon.Visibility = animate ? Visibility.Collapsed : Visibility.Visible;
        _spinner.IsActive = animate;
        _spinner.Visibility = animate ? Visibility.Visible : Visibility.Collapsed;
        _visible = true;
        Position();
        if (listening && _settings.AnimationsEnabled) _timer.Start();
        else _timer.Stop();
    }

    public void SetLevel(float level)
    {
        _level = float.IsFinite(level) ? Math.Clamp(level, 0, 1) : 0;
        if (_listening && _visible && !_timer.IsRunning) RenderLevel();
    }

    public void Hide()
    {
        if (!_visible) return;
        _visible = false;
        _timer.Stop();
        _spinner.IsActive = false;
        _level = _displayLevel = 0;
        RenderLevel();
        ShowWindow(_hwnd, 0);
    }

    public void Dispose()
    {
        if (_disposed) return;
        Hide();
        _disposed = true;
        _subclass.Dispose();
        _window.Close();
    }

    private void RenderLevel()
    {
        _displayLevel = _settings.AnimationsEnabled ? Math.Max(_level, _displayLevel * .78f) : _level;
        for (var index = 0; index < _bars.Length; index++)
            _bars[index].Height = 4 + 16 * Math.Sqrt(_displayLevel) * (1 - .26 * Math.Abs(2 - index));
    }

    private void ApplyTheme()
    {
        var contrast = _accessibility.HighContrast;
        _capsule.Background = new SolidColorBrush(contrast ? _settings.GetColorValue(UIColorType.Background) : ColorHelper.FromArgb(255, 21, 28, 33));
        var foreground = contrast ? _settings.GetColorValue(UIColorType.Foreground) : Colors.White;
        _label.Foreground = new SolidColorBrush(foreground);
        _accent.Color = contrast ? foreground : ColorHelper.FromArgb(255, 122, 226, 207);
        _icon.Foreground = _accent;
        _spinner.Foreground = _accent;
        _capsule.BorderBrush = new SolidColorBrush(contrast ? foreground : ColorHelper.FromArgb(255, 63, 92, 96));
    }

    private void Position()
    {
        var monitor = MonitorFromPoint(new Point(), 1);
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return;
        var scale = GetDpiForWindow(_hwnd) / 96.0;
        if (scale <= 0) scale = 1;
        var width = (int)Math.Round(_width * scale);
        var height = (int)Math.Round(Height * scale);
        var x = info.Work.Left + (info.Work.Right - info.Work.Left - width) / 2;
        var y = info.Work.Bottom - height - (int)Math.Round(18 * scale);
        var region = CreateRoundRectRgn(0, 0, width + 1, height + 1, height, height);
        if (region != 0 && SetWindowRgn(_hwnd, region, true) == 0) DeleteObject(region);
        SetWindowPos(_hwnd, -1, x, y, width, height, 0x0010 | 0x0040);
    }

    private nint? OnMessage(uint message, nuint wParam, nint lParam)
    {
        if (message == 0x0084) return -1; // HTTRANSPARENT
        if (message == 0x0021) return 3; // MA_NOACTIVATE
        if (_visible && message is 0x001A or 0x007E or 0x02E0)
            _window.DispatcherQueue.TryEnqueue(() => { if (_visible) { ApplyTheme(); Position(); } });
        return null;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public uint Size; public Rect Monitor, Work; public uint Flags; }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(nint hwnd, int index, int value);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(Point point, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(nint hwnd, nint region, bool redraw);
    [DllImport("gdi32.dll")] private static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
}
