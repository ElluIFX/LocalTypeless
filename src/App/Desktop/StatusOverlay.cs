using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenTypeless.Core;
using Windows.UI.ViewManagement;
using WinRT;

namespace OpenTypeless.Desktop;

public sealed class StatusOverlay : IDisposable
{
    private const int Height = 48;
    private const int CollapsedHeight = 34;
    private const int CollapsedWidth = 68;
    private const int NormalWidth = 258;
    private const int MaximumWidth = 340;
    private readonly Window _window;
    private readonly nint _hwnd;
    private readonly WindowSubclass _subclass;
    private readonly DispatcherQueueTimer _timer;
    private readonly UISettings _settings = new();
    private readonly AccessibilitySettings _accessibility = new();
    private readonly Grid _frame;
    private readonly Border _capsule;
    private readonly TextBlock _label;
    private readonly FontIcon _icon;
    private readonly ProgressRing _spinner;
    private readonly StackPanel _meter;
    private readonly Rectangle[] _bars = new Rectangle[5];
    private readonly SolidColorBrush _accent = new(ColorHelper.FromArgb(255, 122, 226, 207));
    private readonly SolidColorBrush _surface = new();
    private readonly SolidColorBrush _stroke = new();
    private readonly SolidColorBrush _textColor = new();
    private DesktopAcrylicController? _acrylic;
    private SystemBackdropConfiguration? _backdropConfiguration;
    private int _width;
    private Rect _windowBounds;
    private double _renderedWidth = CollapsedWidth, _renderedHeight = CollapsedHeight, _renderedOpacity;
    private double _initialWidth, _initialHeight, _initialOpacity;
    private long _transitionStart;
    private TimeSpan _transitionDuration;
    private bool _listening, _visible, _dismissing, _disposed, _useAcrylic = true;
    private float _level, _displayLevel;

    public StatusOverlay()
    {
        _window = new Window { Title = L10n.Get("Desktop.OverlayTitle") };
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_window);
        var presenter = (OverlappedPresenter)_window.AppWindow.Presenter;
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = false;
        presenter.IsMinimizable = false;
        presenter.IsMaximizable = false;
        var style = GetWindowLong(_hwnd, -20);
        SetWindowLong(_hwnd, -20, (style & ~0x00040000) | 0x08000080);
        _subclass = new WindowSubclass(_hwnd, OnMessage);
        _timer = _window.DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(16);
        _timer.Tick += (_, _) => Tick();

        _label = new TextBlock
        {
            FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = _textColor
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
        _capsule = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(CollapsedHeight / 2),
            Width = CollapsedWidth, Height = CollapsedHeight, Child = layout, BorderBrush = _stroke,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
        _frame = new Grid { Background = _surface, Children = { _capsule } };
        _window.Content = _frame;
        _frame.ActualThemeChanged += (_, _) => ApplyTheme();
        ApplyTheme();
    }

    public void SetTheme(ElementTheme theme, bool useAcrylic)
    {
        _useAcrylic = useAcrylic;
        _frame.RequestedTheme = theme;
        ApplyTheme();
    }

    public void Show(string text, bool listening = false, bool working = true)
    {
        if (_disposed) return;
        var wasVisible = _visible;
        var previousWidth = _width;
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
        var reopening = _dismissing;
        _dismissing = false;
        _visible = true;
        if (!wasVisible || reopening || previousWidth != _width)
            Animate(wasVisible ? 220 : 260);
        if (!_window.AppWindow.IsVisible)
        {
            _window.AppWindow.Show(activateWindow: false);
            SetWindowPos(_hwnd, -1, 0, 0, 0, 0, 0x0013);
        }
        UpdateTimer();
    }

    public void SetLevel(float level)
    {
        _level = float.IsFinite(level) ? Math.Clamp(level, 0, 1) : 0;
        if (_listening && _visible && !_timer.IsRunning) RenderLevel();
    }

    public void Hide()
    {
        if (!_visible || _dismissing) return;
        _dismissing = true;
        _listening = false;
        _spinner.IsActive = false;
        Animate(220);
    }

    private void FinishHide()
    {
        _visible = false;
        _dismissing = false;
        _timer.Stop();
        _spinner.IsActive = false;
        _level = _displayLevel = 0;
        RenderLevel();
        _window.AppWindow.Hide();
        _transitionStart = 0;
        _renderedWidth = CollapsedWidth;
        _renderedHeight = CollapsedHeight;
        _renderedOpacity = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (_visible) FinishHide();
        _disposed = true;
        _acrylic?.Dispose();
        _subclass.Dispose();
        _window.Close();
    }

    private void Animate(int milliseconds)
    {
        _initialWidth = _renderedWidth;
        _initialHeight = _renderedHeight;
        _initialOpacity = _renderedOpacity;
        _transitionDuration = TimeSpan.FromMilliseconds(milliseconds);
        _transitionStart = Stopwatch.GetTimestamp();
        Tick();
        UpdateTimer();
    }

    private void Tick()
    {
        if (_transitionStart != 0)
        {
            var progress = _settings.AnimationsEnabled
                ? Math.Min(1, Stopwatch.GetElapsedTime(_transitionStart) / _transitionDuration) : 1;
            var eased = _dismissing ? progress * progress : 1 - Math.Pow(1 - progress, 3);
            _renderedWidth = Interpolate(_initialWidth, _dismissing ? CollapsedWidth : _width, eased);
            _renderedHeight = Interpolate(_initialHeight, _dismissing ? CollapsedHeight : Height, eased);
            _renderedOpacity = Interpolate(_initialOpacity, _dismissing ? 0 : 1, eased);
            _label.Opacity = _meter.Opacity = _renderedOpacity;
            _capsule.Width = _renderedWidth;
            _capsule.Height = _renderedHeight;
            _capsule.CornerRadius = new CornerRadius(_renderedHeight / 2);
            Position();
            if (progress >= 1)
            {
                _transitionStart = 0;
                if (_dismissing) FinishHide();
                else UpdateTimer();
            }
        }
        if (_listening) RenderLevel();
    }

    private void UpdateTimer()
    {
        if (_visible && _settings.AnimationsEnabled && (_transitionStart != 0 || _listening))
        {
            if (!_timer.IsRunning) _timer.Start();
        }
        else _timer.Stop();
    }

    private static double Interpolate(double start, double end, double amount) => start + (end - start) * amount;

    private void RenderLevel()
    {
        _displayLevel = _settings.AnimationsEnabled ? Math.Max(_level, _displayLevel * .88f) : _level;
        for (var index = 0; index < _bars.Length; index++)
            _bars[index].Height = 4 + 16 * Math.Sqrt(_displayLevel) * (1 - .26 * Math.Abs(2 - index));
    }

    private void ApplyTheme()
    {
        var contrast = _accessibility.HighContrast;
        var dark = _frame.ActualTheme == ElementTheme.Dark;
        var background = dark ? ColorHelper.FromArgb(255, 31, 29, 38) : ColorHelper.FromArgb(255, 250, 248, 255);
        var foreground = contrast ? _settings.GetColorValue(UIColorType.Foreground) :
            dark ? Colors.White : ColorHelper.FromArgb(255, 30, 26, 40);
        var blur = _useAcrylic && !contrast && _settings.AdvancedEffectsEnabled && DesktopAcrylicController.IsSupported();
        if (!blur && _acrylic is not null)
        {
            _acrylic.Dispose();
            _acrylic = null;
            _backdropConfiguration = null;
        }
        if (blur && _acrylic is null) EnableAcrylic();
        if (_backdropConfiguration is not null)
        {
            _backdropConfiguration.Theme = dark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;
            _acrylic!.FallbackColor = background;
            _acrylic.TintColor = background;
        }
        _surface.Color = contrast ? _settings.GetColorValue(UIColorType.Background) :
            _acrylic is null ? background : ColorHelper.FromArgb(184, background.R, background.G, background.B);
        _textColor.Color = foreground;
        _accent.Color = contrast ? foreground :
            dark ? ColorHelper.FromArgb(255, 191, 180, 248) : ColorHelper.FromArgb(255, 101, 83, 169);
        _icon.Foreground = _accent;
        _spinner.Foreground = _accent;
        _stroke.Color = contrast ? foreground :
            dark ? ColorHelper.FromArgb(210, 132, 123, 159) : ColorHelper.FromArgb(220, 161, 151, 184);
    }

    private void EnableAcrylic()
    {
        var controller = new DesktopAcrylicController
        {
            Kind = DesktopAcrylicKind.Thin,
            TintOpacity = 0.22f,
            LuminosityOpacity = 0.86f
        };
        var configuration = new SystemBackdropConfiguration { IsInputActive = true };
        try
        {
            controller.SetSystemBackdropConfiguration(configuration);
            if (controller.AddSystemBackdropTarget(_window.As<ICompositionSupportsSystemBackdrop>()))
            {
                _acrylic = controller;
                _backdropConfiguration = configuration;
                return;
            }
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException)
        {
            Debug.WriteLine(exception);
        }
        controller.Dispose();
    }

    private void Position()
    {
        var monitor = MonitorFromPoint(new Point(), 1);
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return;
        var scale = GetDpiForWindow(_hwnd) / 96.0;
        if (scale <= 0) scale = 1;
        var width = (int)Math.Round(_renderedWidth * scale);
        var height = (int)Math.Round(_renderedHeight * scale);
        var viewportWidth = (int)Math.Round(MaximumWidth * scale);
        var viewportHeight = (int)Math.Round(Height * scale);
        var x = info.Work.Left + (info.Work.Right - info.Work.Left - viewportWidth) / 2;
        var y = info.Work.Bottom - viewportHeight - (int)Math.Round(18 * scale);
        var bounds = new Rect { Left = x, Top = y, Right = x + viewportWidth, Bottom = y + viewportHeight };
        var left = (viewportWidth - width) / 2;
        var top = viewportHeight - height;
        // Keep the WinUI render target at a fixed size so resizing the clip cannot expose stale pixels.
        var region = CreateRoundRectRgn(left, top, left + width + 1, viewportHeight + 1, height, height);
        if (region != 0 && SetWindowRgn(_hwnd, region, true) == 0) DeleteObject(region);
        if (!_windowBounds.Equals(bounds))
        {
            if (SetWindowPos(_hwnd, -1, x, y, viewportWidth, viewportHeight, 0x0010))
                _windowBounds = bounds;
        }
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
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(nint hwnd, nint region, bool redraw);
    [DllImport("gdi32.dll")] private static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
}
