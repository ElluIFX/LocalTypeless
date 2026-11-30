using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using LocalTypeless.Core;
using Windows.UI.ViewManagement;

namespace LocalTypeless.Desktop;

internal enum OverlayOutcome { Neutral, Success, Warning, Error }
internal enum OverlayAction { None, Cancel, Copy }

internal sealed class StatusOverlay : IDisposable
{
    private const float Height = 44;
    private const float CollapsedHeight = 32;
    private const float CollapsedWidth = 64;
    private const float MinimumWidth = 96;
    private const float MaximumWidth = 376;
    private const float CancelButtonSize = 22;
    private const float CancelRightMargin = 11;
    private const int ShadowInset = 16;
    private const int BottomMargin = 18;
    private const int ShadowLayers = 12;
    private const int MeterSteps = 48;
    private const uint BaseExtendedStyle = 0x08080088; // No activate, layered, tool window, topmost.
    private const uint WsExTransparent = 0x00000020;
    private static readonly TimeSpan MotionFrame = TimeSpan.FromMilliseconds(16);
    private static readonly TimeSpan ActivityFrame = TimeSpan.FromMilliseconds(33);

    private readonly nint _window;
    private readonly nint _handCursor;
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
    private readonly GraphicsPath _outline = new();
    private readonly GraphicsPath _detail = new();
    private readonly SolidBrush[] _shadow = Enumerable.Range(0, ShadowLayers)
        .Select(index => new SolidBrush(Color.FromArgb(2 + index * 2, Color.Black))).ToArray();
    private readonly SolidBrush _fill = new(Color.Transparent);
    private readonly SolidBrush _ink = new(Color.Transparent);
    private readonly SolidBrush _accent = new(Color.Transparent);
    private readonly Pen _border = new(Color.Transparent);
    private readonly Pen _indicator = new(Color.Transparent, 1.55f)
    {
        StartCap = LineCap.Round,
        EndCap = LineCap.Round,
        LineJoin = LineJoin.Round
    };
    private readonly Pen _toneIndicator = new(Color.Transparent, 1.65f)
    {
        StartCap = LineCap.Round,
        EndCap = LineCap.Round,
        LineJoin = LineJoin.Round
    };
    private Color _successColor, _warningColor, _errorColor, _neutralColor;
    private Color _cancelFillRest, _cancelFillHover, _cancelFillPressed, _cancelGlyphColor;

    private LayeredOverlaySurface? _surface;
    private Point _origin;
    private float _scale = 1;
    private RectangleF _capsule;
    private RectangleF _cancelButtonRect;
    private ElementTheme _theme;
    private AppMaterial _material;
    private string _text = "";
    private bool _visible, _recording, _working, _dismissing;
    private OverlayAction _action;
    private bool HasAction => _action != OverlayAction.None;
    private bool _clickThrough = true;
    private bool _cancelHovered, _cancelPressed, _trackingLeave;
    private float _cancelProgress;
    private long _cancelAnimStart;
    private OverlayOutcome _outcome;
    private bool _recordingFrameReady;
    private bool _animate, _contrast, _backgroundValid, _environmentUpdateQueued;
    private Motion _current = new(CollapsedWidth, CollapsedHeight, 0);
    private Motion _from, _to;
    private float _level, _peakLevel, _displayLevel;
    private int _meter;
    private long _started, _meterUpdated;
    private double _duration;

    public event Action? CancelRequested;
    public event Action? CopyRequested;

    public StatusOverlay(DispatcherQueue dispatcher)
    {
        const uint popup = 0x80000000;
        const uint extendedStyle = BaseExtendedStyle | WsExTransparent;
        _window = CreateWindowEx(extendedStyle, "STATIC", L10n.Get("Desktop.OverlayTitle"), popup,
            0, 0, 1, 1, 0, 0, 0, 0);
        if (_window == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        _handCursor = LoadCursor(0, 32649); // IDC_HAND
        try
        {
            _subclass = new WindowSubclass(_window, (message, wParam, lParam) =>
            {
                if (message == 0x0084) // WM_NCHITTEST
                    return HasAction && _visible && !_dismissing && IsScreenPointInCancelButton(lParam) ? 1 : -1;
                if (message == 0x0021) return 3; // MA_NOACTIVATE
                if (message == 0x0020 && HasAction && ((int)(lParam & 0xFFFF) == 1)) // WM_SETCURSOR on HTCLIENT
                {
                    if (_handCursor != 0) SetCursor(_handCursor);
                    return 1;
                }
                if (message == 0x0200 && HasAction) // WM_MOUSEMOVE
                {
                    var hovered = IsClientPointInCancelButton(lParam);
                    if (hovered && !_trackingLeave) TrackMouseLeave();
                    if (hovered != _cancelHovered)
                    {
                        _cancelHovered = hovered;
                        Render();
                    }
                    return 0;
                }
                if (message == 0x02A3) // WM_MOUSELEAVE
                {
                    _trackingLeave = false;
                    if (_cancelHovered || _cancelPressed)
                    {
                        _cancelHovered = false;
                        _cancelPressed = false;
                        Render();
                    }
                    return 0;
                }
                if (message == 0x0201 && HasAction) // WM_LBUTTONDOWN
                {
                    if (IsClientPointInCancelButton(lParam))
                    {
                        _cancelPressed = true;
                        SetCapture(_window);
                        Render();
                    }
                    return 0;
                }
                if (message == 0x0202 && _cancelPressed) // WM_LBUTTONUP
                {
                    var currentAction = _action;
                    var invoke = currentAction != OverlayAction.None && IsClientPointInCancelButton(lParam);
                    _cancelPressed = false;
                    _cancelHovered = false;
                    ReleaseCapture();
                    if (invoke)
                    {
                        dispatcher.TryEnqueue(() =>
                        {
                            if (currentAction == OverlayAction.Cancel) CancelRequested?.Invoke();
                            else if (currentAction == OverlayAction.Copy) CopyRequested?.Invoke();
                        });
                    }
                    else Render();
                    return 0;
                }
                if ((_visible || _recordingFrameReady) && !_environmentUpdateQueued &&
                    message is 0x0015 or 0x001A or 0x007E or 0x02E0 or 0x031A)
                {
                    _environmentUpdateQueued = dispatcher.TryEnqueue(() =>
                    {
                        _environmentUpdateQueued = false;
                        RefreshVisibleEnvironment();
                    });
                }
                return null;
            });
        }
        catch
        {
            DestroyWindow(_window);
            throw;
        }
        _timer = dispatcher.CreateTimer();
        _timer.Tick += (_, _) => Tick();
    }

    public void SetAppearance(ElementTheme theme, AppMaterial material)
    {
        if (theme == _theme && material == _material) return;
        _theme = theme;
        _material = material;
        RefreshVisibleEnvironment();
    }

    public void PrepareRecordingFrame(string text)
    {
        if (_visible || _recordingFrameReady || !RefreshEnvironment()) return;
        _text = text;
        _recording = true;
        _current = new(GetWidth(), Height, 1);
        _recordingFrameReady = Render();
        _recording = false;
    }

    public void Show(string text, bool listening = false, bool working = true, OverlayOutcome outcome = OverlayOutcome.Neutral,
        OverlayAction action = OverlayAction.None)
    {
        var alreadyVisible = _visible;
        var changedText = text != _text;
        var changedOutcome = outcome != _outcome;
        var nextAction = listening ? OverlayAction.None : action;
        var changedAction = nextAction != _action;
        var revealPreparedFrame = !alreadyVisible && listening && !changedText && nextAction == OverlayAction.None && _recordingFrameReady;
        _recordingFrameReady = false;
        _text = text;
        if (_recording != listening) ResetMeter();
        _recording = listening;
        _working = !listening && working;
        _outcome = outcome;
        _dismissing = false;
        _visible = true;
        if (changedAction)
        {
            _action = nextAction;
            _cancelHovered = false;
            _cancelPressed = false;
            _trackingLeave = false;
            SetClickThrough(!HasAction);
            if (HasAction)
            {
                _cancelAnimStart = _animate ? Stopwatch.GetTimestamp() : 0;
                _cancelProgress = _animate ? 0f : 1f;
            }
            else
            {
                _cancelAnimStart = 0;
                _cancelProgress = 0f;
            }
        }
        if (revealPreparedFrame)
        {
            SetWindowText(_window, text);
            ShowWindow(_window, 4);
            NotifyWinEvent(0x800C, _window, 0, 0);
            return;
        }
        if (!alreadyVisible) _current = new(CollapsedWidth, CollapsedHeight, 0);
        if (!RefreshEnvironment()) return;
        if (changedText || changedOutcome || changedAction) _backgroundValid = false;
        if (changedText || !alreadyVisible) SetWindowText(_window, text);
        MoveTo(new(GetWidth(), Height, 1), alreadyVisible ? 210 : 230);
        if (!_visible) return;
        if (!alreadyVisible) ShowWindow(_window, 4); // SW_SHOWNOACTIVATE
        if (changedText || !alreadyVisible) NotifyWinEvent(0x800C, _window, 0, 0); // EVENT_OBJECT_NAMECHANGE
    }

    public void SetLevel(float level)
    {
        if (!_visible || !_recording) return;
        _level = float.IsFinite(level) ? Math.Clamp(level, 0, 1) : 0;
        _peakLevel = Math.Max(_peakLevel, _level);
        if (!_timer.IsRunning && MeterNeedsFrame) ScheduleFrame();
    }

    public void Hide()
    {
        if (!_visible || _dismissing) return;
        _recording = _working = _cancelHovered = _cancelPressed = _trackingLeave = false;
        _action = OverlayAction.None;
        _cancelAnimStart = 0;
        _cancelProgress = 0;
        SetClickThrough(true);
        _dismissing = true;
        MoveTo(new(CollapsedWidth, CollapsedHeight, 0), 165);
    }

    private void MoveTo(Motion target, int milliseconds)
    {
        _from = _current;
        _to = target;
        _backgroundValid = false;
        _started = _from == _to ? 0 : Stopwatch.GetTimestamp();
        _duration = milliseconds;
        Tick(redraw: true);
    }

    private void Tick(bool redraw = false)
    {
        if (!_visible) return;
        var now = Stopwatch.GetTimestamp();
        if (_started != 0)
        {
            var progress = _animate ? Math.Clamp(Stopwatch.GetElapsedTime(_started, now).TotalMilliseconds / _duration, 0, 1) : 1;
            if (progress >= 1)
            {
                _started = 0;
                _current = _to;
            }
            else
            {
                var eased = (float)(_dismissing ? progress * progress : 1 - Math.Pow(1 - progress, 3));
                _current = new(
                    _from.Width + (_to.Width - _from.Width) * eased,
                    _from.Height + (_to.Height - _from.Height) * eased,
                    _from.Opacity + (_to.Opacity - _from.Opacity) * eased);
            }
            redraw = true;
        }
        if (_dismissing && _started == 0)
        {
            HideImmediately();
            return;
        }
        if (_recording)
        {
            var elapsed = _meterUpdated == 0 ? 0 : Stopwatch.GetElapsedTime(_meterUpdated, now).TotalMilliseconds;
            _displayLevel = _animate
                ? Math.Max(Math.Max(_level, _peakLevel), _displayLevel * MathF.Pow(.86f, (float)(elapsed / MotionFrame.TotalMilliseconds)))
                : _level;
            var meter = MeterHeight(_displayLevel);
            redraw |= meter != _meter;
            _meter = meter;
            _peakLevel = 0;
            _meterUpdated = now;
        }
        if (HasAction && _cancelAnimStart != 0)
        {
            var progress = _animate ? Math.Clamp((float)(Stopwatch.GetElapsedTime(_cancelAnimStart, now).TotalMilliseconds / 180.0), 0f, 1f) : 1f;
            if (progress >= 1f)
            {
                _cancelAnimStart = 0;
                _cancelProgress = 1f;
            }
            else
            {
                _cancelProgress = 1f - MathF.Pow(1f - progress, 3f);
            }
            redraw = true;
        }
        if (redraw || (_working && _animate)) Render();
        ScheduleFrame();
    }

    private bool MeterNeedsFrame => _recording &&
        (_meter != MeterHeight(_level) || (_animate && _meter < MeterHeight(_peakLevel)));

    private static int MeterHeight(float level) => (int)MathF.Round(MathF.Sqrt(level) * MeterSteps);

    private void ScheduleFrame()
    {
        if (!_visible || (_started == 0 && _cancelAnimStart == 0 && !(_working && _animate) && !MeterNeedsFrame))
        {
            _timer.Stop();
            return;
        }
        var interval = _started == 0 && _cancelAnimStart == 0 ? ActivityFrame : MotionFrame;
        if (_timer.IsRunning && _timer.Interval == interval) return;
        _timer.Stop();
        _timer.Interval = interval;
        _meterUpdated = Stopwatch.GetTimestamp();
        _timer.Start();
    }

    private float GetWidth()
    {
        using var bitmap = new Bitmap(1, 1);
        using var graphics = Graphics.FromImage(bitmap);
        return Math.Clamp((float)Math.Ceiling(graphics.MeasureString(_text, _labelFont, PointF.Empty, _textLayout).Width)
            + (_recording ? 96 : HasAction ? 88 : 58), MinimumWidth, MaximumWidth);
    }

    private void RefreshVisibleEnvironment()
    {
        _recordingFrameReady = false;
        if (_visible && RefreshEnvironment()) Tick(redraw: true);
    }

    private bool RefreshEnvironment()
    {
        try
        {
            var monitor = MonitorFromPoint(new Point(0, 0), 1);
            var bounds = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref bounds)) throw new Win32Exception(Marshal.GetLastWin32Error());
            var dpi = GetDpiForWindow(_window);
            _scale = dpi == 0 ? 1f : dpi / 96f;
            var size = new Size((int)Math.Ceiling((MaximumWidth + 2 * ShadowInset) * _scale),
                (int)Math.Ceiling((Height + 2 * ShadowInset) * _scale));
            if (_surface?.Size != size)
            {
                _surface?.Dispose();
                _surface = null;
                _surface = new LayeredOverlaySurface(size);
            }
            _origin = new Point((bounds.Work.Left + bounds.Work.Right - size.Width) / 2,
                bounds.Work.Bottom - size.Height - (int)Math.Round((BottomMargin - ShadowInset) * _scale));
            _animate = _appearance.AnimationsEnabled;
            _contrast = _accessibility.HighContrast;
            var dark = _theme == ElementTheme.Dark || (_theme == ElementTheme.Default &&
                FromSystemColor(UIColorType.Background).GetBrightness() < 0.5);
            var fill = _contrast ? FromSystemColor(UIColorType.Background) : dark ? Color.FromArgb(30, 35, 37) : Color.FromArgb(247, 250, 249);
            var ink = _contrast ? FromSystemColor(UIColorType.Foreground) : dark ? Color.FromArgb(244, 248, 247) : Color.FromArgb(24, 30, 31);
            var accent = _contrast ? ink : dark ? Color.FromArgb(94, 234, 212) : Color.FromArgb(15, 118, 110);
            _fill.Color = !_contrast && _material == AppMaterial.Acrylic ? Color.FromArgb(244, fill) : fill;
            _ink.Color = ink;
            _accent.Color = _indicator.Color = accent;
            _successColor = _contrast ? ink : dark ? Color.FromArgb(115, 214, 118) : Color.FromArgb(16, 124, 16);
            _warningColor = _contrast ? ink : dark ? Color.FromArgb(247, 200, 74) : Color.FromArgb(182, 108, 0);
            _errorColor = _contrast ? ink : dark ? Color.FromArgb(255, 138, 148) : Color.FromArgb(196, 43, 28);
            _neutralColor = _contrast ? ink : Color.FromArgb(dark ? 170 : 110, ink);
            _cancelFillRest = _contrast ? Color.Transparent : Color.FromArgb(dark ? 26 : 18, ink);
            _cancelFillHover = _contrast ? FromSystemColor(UIColorType.Accent) : Color.FromArgb(dark ? 54 : 36, ink);
            _cancelFillPressed = _contrast ? FromSystemColor(UIColorType.Accent) : Color.FromArgb(dark ? 82 : 58, ink);
            _cancelGlyphColor = _contrast ? ink : Color.FromArgb(dark ? 215 : 185, ink);
            _border.Color = _contrast ? ink : Color.FromArgb(dark ? 78 : 50, accent);
            _backgroundValid = false;
            return true;
        }
        catch (Exception exception) when (exception is ExternalException or ArgumentException)
        {
            DiagnosticLog.Failure("overlay.render", exception);
            HideImmediately();
            return false;
        }
    }

    private bool Render()
    {
        if (_surface is not { } surface) return false;
        try
        {
            var stationary = _started == 0;
            if (stationary && !_backgroundValid)
            {
                DrawBackground(surface.BeginBackground(_scale));
                _backgroundValid = true;
            }
            var graphics = surface.BeginFrame(_scale, useBackground: stationary);
            if (!stationary) DrawBackground(graphics);
            DrawActivity(graphics);
            surface.Present(_window, _origin, (byte)Math.Clamp((int)Math.Round(255 * _current.Opacity), 0, 255));
            return true;
        }
        catch (Exception exception) when (exception is ExternalException or ArgumentException)
        {
            DiagnosticLog.Failure("overlay.render", exception);
            HideImmediately();
            return false;
        }
    }

    private void DrawBackground(Graphics graphics)
    {
        var capsule = _capsule = new RectangleF(ShadowInset + (MaximumWidth - _current.Width) / 2, ShadowInset + Height - _current.Height,
            _current.Width, _current.Height);
        if (!_contrast)
        {
            for (var index = 0; index < _shadow.Length; index++)
            {
                var radius = _shadow.Length - index;
                var halo = RectangleF.Inflate(capsule, radius, radius);
                halo.Offset(0, 3);
                _detail.Reset();
                AddCapsule(_detail, halo);
                graphics.FillPath(_shadow[index], _detail);
            }
        }
        _outline.Reset();
        AddCapsule(_outline, capsule);
        graphics.FillPath(_fill, _outline);
        graphics.DrawPath(_border, _outline);

        // Keep the label and meter within the growing capsule.
        graphics.SetClip(_outline);
        if (!_working || !_animate) DrawIndicator(graphics);
        var textWidth = Math.Max(0, capsule.Width - (_recording ? 92 : HasAction ? 84 : 54));
        if (textWidth > 0)
            graphics.DrawString(_text, _labelFont, _ink,
                new RectangleF(capsule.Left + 38, capsule.Top, textWidth, capsule.Height), _textLayout);
        graphics.ResetClip();
    }

    private void DrawActivity(Graphics graphics)
    {
        if (!_recording && !(_working && _animate) && !(HasAction && _cancelProgress > 0.01f)) return;
        graphics.SetClip(_outline);
        if (_recording)
        {
            var center = _capsule.Top + _capsule.Height / 2;
            _detail.Reset();
            for (var index = 0; index < 5; index++)
            {
                var height = 4 + 14f * _meter / MeterSteps * (1 - .24f * Math.Abs(2 - index));
                AddCapsule(_detail, new RectangleF(_capsule.Right - 45 + 6 * index, center - height / 2, 2.5f, height), vertical: true);
            }
            graphics.FillPath(_accent, _detail);
        }
        else if (_working && _animate)
        {
            DrawIndicator(graphics);
        }
        if (HasAction && _cancelProgress > 0.01f) DrawActionButton(graphics);
        graphics.ResetClip();
    }

    private void DrawActionButton(Graphics graphics)
    {
        var rect = _cancelButtonRect = new RectangleF(
            _capsule.Right - CancelRightMargin - CancelButtonSize,
            _capsule.Top + (_capsule.Height - CancelButtonSize) / 2f,
            CancelButtonSize, CancelButtonSize);
        var scale = 0.72f + 0.28f * _cancelProgress;
        var cx = rect.Left + rect.Width / 2f;
        var cy = rect.Top + rect.Height / 2f;
        var size = CancelButtonSize * scale;
        var drawRect = new RectangleF(cx - size / 2f, cy - size / 2f, size, size);
        var fillColor = _cancelPressed ? _cancelFillPressed : _cancelHovered ? _cancelFillHover : _cancelFillRest;
        if (fillColor.A > 0)
        {
            using var fillBrush = new SolidBrush(Color.FromArgb((int)Math.Round(fillColor.A * _cancelProgress), fillColor));
            graphics.FillEllipse(fillBrush, drawRect);
        }
        if (_contrast)
        {
            using var contrastBorder = new Pen(_ink, 1f);
            graphics.DrawEllipse(contrastBorder, drawRect);
        }
        var glyphAlpha = (int)Math.Round((_cancelHovered || _cancelPressed ? 255 : _cancelGlyphColor.A) * _cancelProgress);
        using var pen = new Pen(Color.FromArgb(glyphAlpha, _cancelGlyphColor), 1.45f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        if (_action == OverlayAction.Cancel)
        {
            var half = 3.5f * scale;
            graphics.DrawLine(pen, cx - half, cy - half, cx + half, cy + half);
            graphics.DrawLine(pen, cx + half, cy - half, cx - half, cy + half);
        }
        else if (_action == OverlayAction.Copy)
        {
            // Draw a crisp miniature clipboard icon.
            var w = 8.4f * scale;
            var h = 9.6f * scale;
            var left = cx - w / 2f;
            var top = cy - h / 2f + 0.8f * scale;
            graphics.DrawRectangle(pen, left, top, w, h - 1.2f * scale);
            var clipW = 4.2f * scale;
            var clipH = 2.0f * scale;
            graphics.DrawRectangle(pen, cx - clipW / 2f, top - clipH * 0.65f, clipW, clipH);
        }
    }

    private void SetClickThrough(bool clickThrough)
    {
        if (_clickThrough == clickThrough) return;
        _clickThrough = clickThrough;
        var style = BaseExtendedStyle | (clickThrough ? WsExTransparent : 0);
        SetWindowLongPtr(_window, -20, (nint)style);
    }

    private bool IsScreenPointInCancelButton(nint lParam)
    {
        var screenX = (short)(lParam.ToInt64() & 0xFFFF);
        var screenY = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
        return IsLocalLogicalPointInCancelButton((screenX - _origin.X) / _scale, (screenY - _origin.Y) / _scale);
    }

    private bool IsClientPointInCancelButton(nint lParam)
    {
        var clientX = (short)(lParam.ToInt64() & 0xFFFF);
        var clientY = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
        return IsLocalLogicalPointInCancelButton(clientX / _scale, clientY / _scale);
    }

    private bool IsLocalLogicalPointInCancelButton(float x, float y)
    {
        if (_cancelButtonRect.IsEmpty) return false;
        var hit = RectangleF.Inflate(_cancelButtonRect, 3f, 3f);
        return hit.Contains(x, y);
    }

    private void TrackMouseLeave()
    {
        var track = new TrackMouseEventStruct
        {
            Size = (uint)Marshal.SizeOf<TrackMouseEventStruct>(),
            Flags = 0x00000002, // TME_LEAVE
            HwndTrack = _window
        };
        _trackingLeave = TrackMouseEvent(ref track);
    }

    private void DrawIndicator(Graphics graphics)
    {
        var x = _capsule.Left + 21;
        var y = _capsule.Top + _capsule.Height / 2;
        if (_recording)
        {
            _detail.Reset();
            AddCapsule(_detail, new RectangleF(x - 2.6f, y - 7, 5.2f, 9), vertical: true);
            graphics.DrawPath(_indicator, _detail);
            graphics.DrawArc(_indicator, x - 5, y - 4, 10, 9, 8, 164);
            graphics.DrawLine(_indicator, x, y + 5, x, y + 7);
            graphics.DrawLine(_indicator, x - 2.8f, y + 7, x + 2.8f, y + 7);
        }
        else if (_working)
        {
            var angle = _animate ? (float)(Environment.TickCount64 % 720) / 2 : -90;
            graphics.DrawArc(_indicator, x - 6, y - 6, 12, 12, angle, 250);
        }
        else
        {
            _toneIndicator.Color = _outcome switch
            {
                OverlayOutcome.Success => _successColor,
                OverlayOutcome.Warning => _warningColor,
                OverlayOutcome.Error => _errorColor,
                _ => _neutralColor
            };
            graphics.DrawEllipse(_toneIndicator, x - 6.5f, y - 6.5f, 13, 13);
            switch (_outcome)
            {
                case OverlayOutcome.Success:
                    graphics.DrawLines(_toneIndicator,
                        [new PointF(x - 3.2f, y + 0.2f), new PointF(x - 0.8f, y + 2.6f), new PointF(x + 3.4f, y - 2.3f)]);
                    break;
                case OverlayOutcome.Warning:
                case OverlayOutcome.Error:
                    graphics.DrawLine(_toneIndicator, x, y - 3.1f, x, y + 0.8f);
                    graphics.DrawLine(_toneIndicator, x, y + 3.1f, x, y + 3.2f);
                    break;
                default:
                    graphics.DrawLine(_toneIndicator, x - 2.8f, y, x + 2.8f, y);
                    break;
            }
        }
    }

    private static void AddCapsule(GraphicsPath path, RectangleF bounds, bool vertical = false)
    {
        var diameter = vertical ? bounds.Width : bounds.Height;
        path.StartFigure();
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
    }

    private Color FromSystemColor(UIColorType role)
    {
        var color = _appearance.GetColorValue(role);
        return Color.FromArgb(color.R, color.G, color.B);
    }

    private void HideImmediately()
    {
        _visible = _dismissing = _recording = _working = _cancelHovered = _cancelPressed = _trackingLeave = false;
        _action = OverlayAction.None;
        _cancelAnimStart = 0;
        _cancelProgress = 0;
        _cancelButtonRect = RectangleF.Empty;
        SetClickThrough(true);
        _recordingFrameReady = false;
        _outcome = OverlayOutcome.Neutral;
        _timer.Stop();
        ShowWindow(_window, 0);
        _current = new(CollapsedWidth, CollapsedHeight, 0);
        ResetMeter();
        _started = 0;
    }

    private void ResetMeter()
    {
        _level = _peakLevel = _displayLevel = 0;
        _meterUpdated = 0;
        _meter = 0;
    }

    public void Dispose()
    {
        HideImmediately();
        _subclass.Dispose();
        DestroyWindow(_window);
        _surface?.Dispose();
        _toneIndicator.Dispose();
        _indicator.Dispose();
        _border.Dispose();
        _accent.Dispose();
        _ink.Dispose();
        _fill.Dispose();
        foreach (var brush in _shadow) brush.Dispose();
        _detail.Dispose();
        _outline.Dispose();
        _textLayout.Dispose();
        _labelFont.Dispose();
    }

    private readonly record struct Motion(float Width, float Height, float Opacity);

    [StructLayout(LayoutKind.Sequential)] private struct MonitorRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public MonitorRect Monitor, Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] private struct TrackMouseEventStruct { public uint Size, Flags; public nint HwndTrack; public uint HoverTime; }

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint exStyle, string windowClass, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll", EntryPoint = "SetWindowTextW", CharSet = CharSet.Unicode)]
    private static extern bool SetWindowText(nint hwnd, string title);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hwnd, int index, nint newLong);
    [DllImport("user32.dll", EntryPoint = "LoadCursorW")]
    private static extern nint LoadCursor(nint instance, int cursorId);
    [DllImport("user32.dll")] private static extern nint SetCursor(nint cursor);
    [DllImport("user32.dll")] private static extern nint SetCapture(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref TrackMouseEventStruct eventTrack);
    [DllImport("user32.dll")] private static extern void NotifyWinEvent(uint eventId, nint hwnd, int objectId, int childId);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(Point point, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
}
