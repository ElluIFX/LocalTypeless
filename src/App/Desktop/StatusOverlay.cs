using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using OpenTypeless.Core;
using Windows.UI.ViewManagement;

namespace OpenTypeless.Desktop;

internal sealed class StatusOverlay : IDisposable
{
    private const float Height = 44;
    private const float CollapsedHeight = 32;
    private const float CollapsedWidth = 72;
    private const float MinimumWidth = 154;
    private const float MaximumWidth = 376;
    private const int ShadowInset = 16;
    private const int BottomMargin = 18;

    private readonly nint _window;
    private readonly WindowSubclass _subclass;
    private readonly DispatcherQueueTimer _timer;
    private readonly UISettings _appearance = new();
    private readonly AccessibilitySettings _accessibility = new();
    private readonly Font _labelFont = new(
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? "Microsoft YaHei UI" : "Segoe UI Variable Text",
        14, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly StringFormat _textLayout = new(StringFormat.GenericTypographic)
    {
        LineAlignment = StringAlignment.Center,
        Trimming = StringTrimming.EllipsisCharacter,
        FormatFlags = StringFormatFlags.NoWrap
    };

    private LayeredOverlaySurface? _surface;
    private ElementTheme _theme;
    private AppMaterial _material;
    private string _text = "";
    private bool _visible, _recording, _working, _dismissing;
    private Motion _current = new(CollapsedWidth, CollapsedHeight, 0);
    private Motion _from, _to;
    private float _level, _displayLevel;
    private long _started;
    private double _duration;

    public StatusOverlay(DispatcherQueue dispatcher)
    {
        const uint popup = 0x80000000;
        const uint extendedStyle = 0x080800A8; // No activate, layered, tool window, click-through, topmost.
        _window = CreateWindowEx(extendedStyle, "STATIC", L10n.Get("Desktop.OverlayTitle"), popup,
            0, 0, 1, 1, 0, 0, 0, 0);
        if (_window == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            _subclass = new WindowSubclass(_window, (message, _, _) =>
            {
                if (message == 0x0084) return -1; // HTTRANSPARENT
                if (message == 0x0021) return 3; // MA_NOACTIVATE
                if (_visible && message is 0x001A or 0x007E or 0x02E0)
                    dispatcher.TryEnqueue(() => { if (_visible) Render(); });
                return null;
            });
        }
        catch
        {
            DestroyWindow(_window);
            throw;
        }
        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(16);
        _timer.Tick += (_, _) => Tick();
    }

    public void SetAppearance(ElementTheme theme, AppMaterial material)
    {
        if (theme == _theme && material == _material) return;
        _theme = theme;
        _material = material;
        if (_visible) Render();
    }

    public void Show(string text, bool listening = false, bool working = true)
    {
        _text = text;
        _recording = listening;
        _working = !listening && working;
        _dismissing = false;
        SetWindowText(_window, text);
        NotifyWinEvent(0x800C, _window, 0, 0); // EVENT_OBJECT_NAMECHANGE
        var alreadyVisible = _visible;
        _visible = true;
        MoveTo(new(GetWidth(), Height, 1), alreadyVisible ? 160 : 230);
        if (_visible && !alreadyVisible) ShowWindow(_window, 4); // SW_SHOWNOACTIVATE
    }

    public void SetLevel(float level)
    {
        _level = float.IsFinite(level) ? Math.Clamp(level, 0, 1) : 0;
        if (_visible && _recording && !_timer.IsRunning) Render();
    }

    public void Hide()
    {
        if (!_visible || _dismissing) return;
        _recording = _working = false;
        _dismissing = true;
        MoveTo(new(CollapsedWidth, CollapsedHeight, 0), 165);
    }

    private void MoveTo(Motion target, int milliseconds)
    {
        _from = _current;
        _to = target;
        _started = Stopwatch.GetTimestamp();
        _duration = milliseconds;
        Tick();
    }

    private void Tick()
    {
        var animate = _appearance.AnimationsEnabled;
        var progress = !animate || _started == 0 ? 1 :
            Math.Clamp(Stopwatch.GetElapsedTime(_started).TotalMilliseconds / _duration, 0, 1);
        var eased = (float)(_dismissing ? progress * progress : 1 - Math.Pow(1 - progress, 3));
        _current = new(
            _from.Width + (_to.Width - _from.Width) * eased,
            _from.Height + (_to.Height - _from.Height) * eased,
            _from.Opacity + (_to.Opacity - _from.Opacity) * eased);
        if (progress >= 1)
        {
            _started = 0;
            if (_dismissing)
            {
                HideImmediately();
                return;
            }
        }
        Render();
        if (_visible && animate && (_started != 0 || _recording || _working))
        {
            if (!_timer.IsRunning) _timer.Start();
        }
        else _timer.Stop();
    }

    private float GetWidth()
    {
        using var bitmap = new Bitmap(1, 1);
        using var graphics = Graphics.FromImage(bitmap);
        return Math.Clamp((float)Math.Ceiling(graphics.MeasureString(_text, _labelFont, PointF.Empty, _textLayout).Width)
            + (_recording ? 98 : 58), MinimumWidth, MaximumWidth);
    }

    private void Render()
    {
        try
        {
            var monitor = MonitorFromPoint(new Point(0, 0), 1);
            var bounds = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref bounds)) throw new Win32Exception(Marshal.GetLastWin32Error());
            var dpi = GetDpiForWindow(_window);
            var scale = dpi == 0 ? 1f : dpi / 96f;
            var size = new Size((int)Math.Ceiling((MaximumWidth + 2 * ShadowInset) * scale),
                (int)Math.Ceiling((Height + 2 * ShadowInset) * scale));
            if (_surface?.Size != size)
            {
                _surface?.Dispose();
                _surface = null;
                _surface = new LayeredOverlaySurface(size);
            }
            var origin = new Point((bounds.Work.Left + bounds.Work.Right - size.Width) / 2,
                bounds.Work.Bottom - size.Height - (int)Math.Round((BottomMargin - ShadowInset) * scale));
            var graphics = _surface.Graphics;
            graphics.ResetTransform();
            graphics.Clear(Color.Transparent);
            graphics.ScaleTransform(scale, scale);
            DrawCapsule(graphics);
            _surface.Present(_window, origin, (byte)Math.Clamp((int)Math.Round(255 * _current.Opacity), 0, 255));
        }
        catch (Exception exception) when (exception is ExternalException or ArgumentException)
        {
            DiagnosticLog.Failure("overlay.render", exception);
            HideImmediately();
        }
    }

    private void DrawCapsule(Graphics graphics)
    {
        var contrast = _accessibility.HighContrast;
        var dark = _theme == ElementTheme.Dark || (_theme == ElementTheme.Default &&
            FromSystemColor(UIColorType.Background).GetBrightness() < 0.5);
        var fill = contrast ? FromSystemColor(UIColorType.Background) : dark ? Color.FromArgb(33, 32, 39) : Color.FromArgb(249, 248, 252);
        var ink = contrast ? FromSystemColor(UIColorType.Foreground) : dark ? Color.FromArgb(245, 244, 250) : Color.FromArgb(29, 28, 35);
        var accent = contrast ? ink : dark ? Color.FromArgb(199, 186, 250) : Color.FromArgb(95, 74, 157);
        var capsule = new RectangleF(ShadowInset + (MaximumWidth - _current.Width) / 2, ShadowInset + Height - _current.Height,
            _current.Width, _current.Height);
        if (!contrast)
        {
            for (var radius = 12; radius >= 1; radius--)
            {
                var halo = RectangleF.Inflate(capsule, radius, radius);
                halo.Offset(0, 3);
                using var shadow = RoundedCapsule(halo);
                using var shade = new SolidBrush(Color.FromArgb(2 + (12 - radius) * 2, Color.Black));
                graphics.FillPath(shade, shadow);
            }
        }
        using var outline = RoundedCapsule(capsule);
        using var background = new SolidBrush(!contrast && _material == AppMaterial.Acrylic ? Color.FromArgb(244, fill) : fill);
        using var border = new Pen(contrast ? ink : Color.FromArgb(dark ? 78 : 50, accent), 1);
        graphics.FillPath(background, outline);
        graphics.DrawPath(border, outline);

        // Keep the label and meter within the growing capsule.
        graphics.SetClip(outline);
        var center = capsule.Top + capsule.Height / 2;
        DrawIndicator(graphics, capsule.Left + 23, center, accent);
        using var foreground = new SolidBrush(ink);
        var textWidth = Math.Max(0, capsule.Width - (_recording ? 98 : 58));
        if (textWidth > 0)
            graphics.DrawString(_text, _labelFont, foreground,
                new RectangleF(capsule.Left + 41, capsule.Top, textWidth, capsule.Height), _textLayout);
        if (_recording)
        {
            _displayLevel = _appearance.AnimationsEnabled ? Math.Max(_level, _displayLevel * .86f) : _level;
            using var meterBrush = new SolidBrush(accent);
            for (var index = 0; index < 5; index++)
            {
                var height = 4 + 14 * MathF.Sqrt(_displayLevel) * (1 - .24f * Math.Abs(2 - index));
                using var bar = RoundedCapsule(new RectangleF(capsule.Right - 45 + 6 * index, center - height / 2, 2.5f, height),
                    vertical: true);
                graphics.FillPath(meterBrush, bar);
            }
        }
        graphics.ResetClip();
    }

    private void DrawIndicator(Graphics graphics, float x, float y, Color color)
    {
        using var pen = new Pen(color, 1.55f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        if (_recording)
        {
            using var mic = RoundedCapsule(new RectangleF(x - 2.6f, y - 7, 5.2f, 9), vertical: true);
            graphics.DrawPath(pen, mic);
            graphics.DrawArc(pen, x - 5, y - 4, 10, 9, 8, 164);
            graphics.DrawLine(pen, x, y + 5, x, y + 7);
            graphics.DrawLine(pen, x - 2.8f, y + 7, x + 2.8f, y + 7);
        }
        else if (_working)
        {
            var angle = _appearance.AnimationsEnabled ? (float)(Environment.TickCount64 % 720) / 2 : -90;
            graphics.DrawArc(pen, x - 6, y - 6, 12, 12, angle, 250);
        }
        else
        {
            graphics.DrawEllipse(pen, x - 6, y - 6, 12, 12);
            graphics.DrawLine(pen, x, y - 2.8f, x, y + 0.8f);
            graphics.DrawLine(pen, x, y + 3, x, y + 3.1f);
        }
    }

    private static GraphicsPath RoundedCapsule(RectangleF bounds, bool vertical = false)
    {
        var path = new GraphicsPath();
        var diameter = vertical ? bounds.Width : bounds.Height;
        if (vertical)
        {
            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 180);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 0, 180);
        }
        else
        {
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 180);
            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 90, 180);
        }
        path.CloseFigure();
        return path;
    }

    private Color FromSystemColor(UIColorType role)
    {
        var color = _appearance.GetColorValue(role);
        return Color.FromArgb(color.R, color.G, color.B);
    }

    private void HideImmediately()
    {
        _visible = _dismissing = false;
        _timer.Stop();
        ShowWindow(_window, 0);
        _current = new(CollapsedWidth, CollapsedHeight, 0);
        _level = _displayLevel = 0;
        _started = 0;
    }

    public void Dispose()
    {
        HideImmediately();
        _subclass.Dispose();
        DestroyWindow(_window);
        _surface?.Dispose();
        _textLayout.Dispose();
        _labelFont.Dispose();
    }

    private readonly record struct Motion(float Width, float Height, float Opacity);

    [StructLayout(LayoutKind.Sequential)] private struct MonitorRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public MonitorRect Monitor, Work; public uint Flags; }

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint exStyle, string windowClass, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll", EntryPoint = "SetWindowTextW", CharSet = CharSet.Unicode)]
    private static extern bool SetWindowText(nint hwnd, string title);
    [DllImport("user32.dll")] private static extern void NotifyWinEvent(uint eventId, nint hwnd, int objectId, int childId);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(Point point, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
}
