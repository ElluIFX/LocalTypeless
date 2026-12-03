using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using LocalTypeless.Core;
using Windows.UI.ViewManagement;

namespace LocalTypeless.Desktop;

internal enum OverlayOutcome { Neutral, Success, Warning, Error, InputFailed, Copied }

internal sealed class StatusOverlay : IDisposable
{
    private enum OverlayAction { None, Cancel, Copy }

    private const float Height = 44;
    private const float CollapsedHeight = 32;
    private const float CollapsedWidth = 64;
    private const float MinimumWidth = 96;
    private const float MaximumWidth = 376;
    private const float ActionButtonSize = 22;
    private const float ActionRightMargin = 11;
    private const float ActionLabelPadding = 88;
    private const float PreviewPadding = 12;
    private const float PreviewHeaderHeight = 34;
    private const float PreviewMinimumHeight = 64;
    private const float PreviewCornerRadius = 13;
    private const float PreviewAspectRatio = 1.5f;
    private const float CaptionHorizontalPadding = 17;
    private const float CaptionVerticalPadding = 11;
    private const int ShadowInset = 16;
    private const int BottomMargin = 18;
    private const int ShadowLayers = 12;
    private const int MeterSteps = 48;
    private const uint BaseExtendedStyle = 0x08080088; // No activate, layered, tool window, topmost.
    private const uint WsExTransparent = 0x00000020;
    private const uint MonitorDefaultToNearest = 2;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoRedraw = 0x0008;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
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
    private readonly Font _previewFont;
    private readonly StringFormat _previewLayout = new(StringFormat.GenericDefault)
    {
        Trimming = StringTrimming.EllipsisCharacter,
        FormatFlags = StringFormatFlags.LineLimit
    };
    private readonly GraphicsPath _outline = new();
    private readonly GraphicsPath _detail = new();
    private readonly SolidBrush[] _shadow = Enumerable.Range(0, ShadowLayers)
        .Select(index => new SolidBrush(Color.FromArgb(2 + index * 2, Color.Black))).ToArray();
    private readonly SolidBrush _fill = new(Color.Transparent);
    private readonly SolidBrush _ink = new(Color.Transparent);
    private readonly SolidBrush _previewInk = new(Color.Transparent);
    private readonly SolidBrush _captionShadow = new(Color.FromArgb(180, Color.Black));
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
    private Color _actionFillRest, _actionFillHover, _actionFillPressed, _actionGlyphColor;

    private LayeredOverlaySurface? _surface;
    private nint _monitor;
    private Point _origin;
    private float _scale = 1;
    private int _maximumPreviewWidth;
    private float _minimumPreviewWidth;
    private RectangleF _capsule;
    private RectangleF _actionButtonRect;
    private ElementTheme _theme;
    private AppMaterial _material;
    private string _text = "";
    private string? _preview;
    private CaptionDisplay? _caption;
    private Font? _captionFont;
    private string _fittedCaption = "";
    private float _maximumCaptionWidth, _maximumCaptionHeight;
    private bool _visible, _recording, _working, _dismissing;
    private OverlayAction _action;
    private bool HasAction => _action != OverlayAction.None;
    private bool _clickThrough = true;
    private bool _actionHovered, _actionPressed, _trackingLeave, _copied;
    private float _actionProgress;
    private long _actionAnimStart;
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

    public StatusOverlay(DispatcherQueue dispatcher)
    {
        _previewFont = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh"
            ? new Font(_labelFont.FontFamily, 13, FontStyle.Bold, GraphicsUnit.Pixel)
            : new Font("Segoe UI Semibold", 13, FontStyle.Regular, GraphicsUnit.Pixel);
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
                    return HasAction && _visible && !_dismissing && IsScreenPointInActionButton(lParam) ? 1 : -1;
                if (message == 0x0021) return 3; // MA_NOACTIVATE
                if (message == 0x0020 && HasAction && ((int)(lParam & 0xFFFF) == 1)) // WM_SETCURSOR on HTCLIENT
                {
                    if (_handCursor != 0) SetCursor(_handCursor);
                    return 1;
                }
                if (message == 0x0200 && HasAction) // WM_MOUSEMOVE
                {
                    var hovered = IsClientPointInActionButton(lParam);
                    if (hovered && !_trackingLeave) TrackMouseLeave();
                    if (hovered != _actionHovered)
                    {
                        _actionHovered = hovered;
                        Render();
                    }
                    return 0;
                }
                if (message == 0x02A3) // WM_MOUSELEAVE
                {
                    _trackingLeave = false;
                    if (_actionHovered)
                    {
                        _actionHovered = false;
                        Render();
                    }
                    return 0;
                }
                if (message == 0x0201 && HasAction) // WM_LBUTTONDOWN
                {
                    if (IsClientPointInActionButton(lParam))
                    {
                        _actionHovered = _actionPressed = true;
                        SetCapture(_window);
                        Render();
                    }
                    return 0;
                }
                if (message == 0x0202 && _actionPressed) // WM_LBUTTONUP
                {
                    var currentAction = _action;
                    var preview = _preview;
                    _actionHovered = IsClientPointInActionButton(lParam);
                    _actionPressed = false;
                    ReleaseCapture();
                    if (_actionHovered)
                    {
                        dispatcher.TryEnqueue(() =>
                        {
                            if (!_visible || _dismissing || _action != currentAction) return;
                            if (currentAction == OverlayAction.Cancel) CancelRequested?.Invoke();
                            else if (preview is not null && ReferenceEquals(_preview, preview) &&
                                DesktopClipboard.WriteText(preview, _window))
                            {
                                _copied = true;
                                if (Render())
                                {
                                    SetWindowText(_window, L10n.Get("Desktop.OverlayCopied"));
                                    NotifyWinEvent(0x800C, _window, 0, 0);
                                }
                            }
                        });
                    }
                    Render();
                    return 0;
                }
                if (message == 0x0215 && _actionPressed) // WM_CAPTURECHANGED
                {
                    _actionPressed = false;
                    Render();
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
        if (_visible) return;
        var monitor = FocusMonitor();
        if (_recordingFrameReady && _monitor == monitor) return;
        _recordingFrameReady = false;
        if (!RefreshEnvironment(monitor)) return;
        _text = text;
        _recording = true;
        _current = GetTargetMotion();
        _recordingFrameReady = Render();
        _recording = false;
    }

    public void Show(string text, bool listening = false, bool working = true, OverlayOutcome outcome = OverlayOutcome.Neutral,
        bool cancellable = false, string? preview = null)
    {
        var monitor = FocusMonitor();
        _caption = null;
        if (listening || string.IsNullOrWhiteSpace(preview)) preview = null;
        var alreadyVisible = _visible;
        var changedText = text != _text;
        var changedPreview = preview != _preview;
        var nextAction = preview is not null ? OverlayAction.Copy :
            !listening && cancellable ? OverlayAction.Cancel : OverlayAction.None;
        var changedAction = nextAction != _action || changedPreview;
        var revealPreparedFrame = !alreadyVisible && listening && !changedText && nextAction == OverlayAction.None &&
            _recordingFrameReady && _monitor == monitor && _scale == GetDpiForWindow(_window) / 96f;
        _recordingFrameReady = false;
        _text = text;
        _preview = preview;
        if (_recording != listening) ResetMeter();
        _recording = listening;
        _working = !listening && working && preview is null;
        _outcome = outcome;
        _dismissing = false;
        _visible = true;
        if (changedAction)
        {
            _action = nextAction;
            _copied = false;
            _minimumPreviewWidth = alreadyVisible && preview is not null ? _current.Width + PreviewPadding : 0;
            ResetActionPointer();
            SetClickThrough(!HasAction);
        }
        if (revealPreparedFrame)
        {
            SetWindowText(_window, text);
            if (ShowTopmost()) NotifyWinEvent(0x800C, _window, 0, 0);
            return;
        }
        if (!alreadyVisible) _current = new(CollapsedWidth, CollapsedHeight, 0);
        if (!RefreshEnvironment(monitor)) return;
        if (changedAction)
        {
            _actionAnimStart = HasAction && _animate ? Stopwatch.GetTimestamp() : 0;
            _actionProgress = HasAction && !_animate ? 1f : 0f;
        }
        var announce = changedText || changedPreview || !alreadyVisible;
        if (announce) SetWindowText(_window, text);
        MoveTo(GetTargetMotion(), alreadyVisible ? 210 : 230);
        if (!_visible || !ShowTopmost()) return;
        if (announce) NotifyWinEvent(0x800C, _window, 0, 0); // EVENT_OBJECT_NAMECHANGE
    }

    public void ShowCaption(string text, int opacity, int fontSize, int width)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            Hide();
            return;
        }
        var caption = new CaptionDisplay(text, opacity, fontSize, width);
        var monitor = FocusMonitor();
        if (_caption == caption && _visible && !_dismissing && _monitor == monitor)
        {
            ShowTopmost();
            return;
        }
        var alreadyVisible = _visible;
        var firstCaption = _caption is null || !alreadyVisible;
        _caption = caption;
        if (_captionFont?.Size != fontSize)
        {
            _captionFont?.Dispose();
            _captionFont = new Font(_labelFont.FontFamily, fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
        }
        _visible = true;
        _recording = _working = _dismissing = _recordingFrameReady = false;
        _preview = null;
        _outcome = OverlayOutcome.Neutral;
        _action = OverlayAction.None;
        _actionAnimStart = 0;
        _actionProgress = 0;
        ResetActionPointer();
        SetClickThrough(true);
        if (!alreadyVisible) _current = new(CollapsedWidth, CollapsedHeight, 0);
        if (!RefreshEnvironment(monitor)) return;
        if (firstCaption) SetWindowText(_window, L10n.Get("Desktop.LiveCaptions"));
        MoveTo(GetTargetMotion(), alreadyVisible ? 210 : 230);
        if (_visible) ShowTopmost();
    }

    private bool ShowTopmost()
    {
        const int hwndTopmost = -1;
        if (SetWindowPos(_window, hwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow))
            return true;
        DiagnosticLog.Failure("overlay.show", new Win32Exception(Marshal.GetLastWin32Error()));
        HideImmediately();
        return false;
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
        _recording = _working = false;
        _action = OverlayAction.None;
        ResetActionPointer();
        _actionAnimStart = 0;
        _actionProgress = 0;
        SetClickThrough(true);
        _dismissing = true;
        MoveTo(new(CollapsedWidth, CollapsedHeight, 0), 165);
    }

    public bool IsPointerOver() => _visible && !_dismissing && GetCursorPos(out var cursor) &&
        _outline.IsVisible((cursor.X - _origin.X) / _scale, (cursor.Y - _origin.Y) / _scale);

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
        if (HasAction && _actionAnimStart != 0)
        {
            var progress = _animate ? Math.Clamp((float)(Stopwatch.GetElapsedTime(_actionAnimStart, now).TotalMilliseconds / 180.0), 0f, 1f) : 1f;
            if (progress >= 1f)
            {
                _actionAnimStart = 0;
                _actionProgress = 1f;
            }
            else
            {
                _actionProgress = 1f - MathF.Pow(1f - progress, 3f);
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
        if (!_visible || (_started == 0 && _actionAnimStart == 0 && !(_working && _animate) && !MeterNeedsFrame))
        {
            _timer.Stop();
            return;
        }
        var interval = _started == 0 && _actionAnimStart == 0 ? ActivityFrame : MotionFrame;
        if (_timer.IsRunning && _timer.Interval == interval) return;
        _timer.Stop();
        _timer.Interval = interval;
        _meterUpdated = Stopwatch.GetTimestamp();
        _timer.Start();
    }

    private Motion GetTargetMotion()
    {
        using var bitmap = new Bitmap(1, 1);
        using var graphics = Graphics.FromImage(bitmap);
        if (_caption is { } caption && _captionFont is { } font)
        {
            graphics.PageUnit = GraphicsUnit.Pixel;
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            var desired = graphics.MeasureString(caption.Text, font, PointF.Empty, _previewLayout);
            var captionWidth = Math.Clamp(MathF.Ceiling(desired.Width) + 2 * CaptionHorizontalPadding,
                Math.Min(126, _maximumCaptionWidth), _maximumCaptionWidth);
            var textSize = CaptionBounds(new RectangleF(0, 0, captionWidth, _maximumCaptionHeight)).Size;
            _fittedCaption = caption.Text;
            var measuredCaption = MeasureCaption(graphics, font, textSize, out var fittedCharacters);
            while (fittedCharacters < _fittedCaption.Length && _fittedCaption.IndexOf('\n') is var lineEnd && lineEnd >= 0)
            {
                _fittedCaption = _fittedCaption[(lineEnd + 1)..];
                measuredCaption = MeasureCaption(graphics, font, textSize, out fittedCharacters);
            }
            if (fittedCharacters > 0 && fittedCharacters < _fittedCaption.Length)
            {
                var index = _fittedCaption.Length - Math.Max(1, fittedCharacters - 1);
                if (index < _fittedCaption.Length && char.IsLowSurrogate(_fittedCaption[index])) index++;
                _fittedCaption = "…" + _fittedCaption[index..];
                measuredCaption = MeasureCaption(graphics, font, textSize, out _);
            }
            return new(captionWidth, Math.Clamp(MathF.Ceiling(measuredCaption.Height) + 2 * CaptionVerticalPadding,
                Math.Min(font.Height + 2 * CaptionVerticalPadding, _maximumCaptionHeight), _maximumCaptionHeight), 1);
        }
        var labelWidth = MathF.Ceiling(graphics.MeasureString(_text, _labelFont, PointF.Empty, _textLayout).Width);
        if (_preview is not { } preview)
        {
            var padding = _recording ? 96 : HasAction ? ActionLabelPadding : 58;
            return new(Math.Clamp(labelWidth + padding, MinimumWidth, MaximumWidth), Height, 1);
        }

        graphics.PageUnit = GraphicsUnit.Pixel;
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        graphics.ScaleTransform(_scale, _scale);
        var minimum = Math.Max(_minimumPreviewWidth, labelWidth + ActionLabelPadding + PreviewPadding);
        var width = Math.Min(_maximumPreviewWidth, (int)MathF.Ceiling(minimum));
        var maximum = _maximumPreviewWidth;
        // Find a width that fits the preview within the height limit.
        while (width < maximum)
        {
            var candidate = (width + maximum) / 2;
            var area = GetPreviewTextBounds(new RectangleF(0, 0, candidate, GetMaximumPreviewHeight(candidate)));
            graphics.MeasureString(preview, _previewFont, area.Size, _previewLayout, out var fitted, out _);
            if (fitted < preview.Length) width = candidate + 1;
            else maximum = candidate;
        }

        var maximumHeight = GetMaximumPreviewHeight(width);
        var textArea = GetPreviewTextBounds(new RectangleF(0, 0, width, maximumHeight));
        var measured = graphics.MeasureString(preview, _previewFont, textArea.Size, _previewLayout, out var characters, out _);
        var height = characters == preview.Length
            ? Math.Clamp(MathF.Ceiling(measured.Height) + PreviewHeaderHeight + PreviewPadding, PreviewMinimumHeight, maximumHeight)
            : maximumHeight;
        return new(width, height, 1);
    }

    private static float GetMaximumPreviewHeight(float width) => Math.Max(PreviewMinimumHeight, width / PreviewAspectRatio);

    private SizeF MeasureCaption(Graphics graphics, Font font, SizeF size, out int fitted) =>
        graphics.MeasureString(_fittedCaption, font, size, _previewLayout, out fitted, out _);

    private static RectangleF CaptionBounds(RectangleF card) => new(
        card.Left + CaptionHorizontalPadding, card.Top + CaptionVerticalPadding,
        Math.Max(0, card.Width - 2 * CaptionHorizontalPadding), Math.Max(0, card.Height - 2 * CaptionVerticalPadding));

    private static RectangleF GetPreviewTextBounds(RectangleF card) => new(
        card.Left + PreviewPadding, card.Top + PreviewHeaderHeight,
        Math.Max(0, card.Width - 2 * PreviewPadding), Math.Max(0, card.Height - PreviewHeaderHeight - PreviewPadding));

    private void RefreshVisibleEnvironment()
    {
        _recordingFrameReady = false;
        if (!_visible || !RefreshEnvironment(FocusMonitor())) return;
        if ((_preview is not null || _caption is not null) && !_dismissing)
        {
            var target = GetTargetMotion();
            if (target != _to)
            {
                MoveTo(target, 210);
                return;
            }
        }
        Tick(redraw: true);
    }

    private static nint FocusMonitor()
    {
        var window = NativeInput.TryReadGuiThread(0, out var thread) && thread.Focus != 0
            ? thread.Focus : GetForegroundWindow();
        var monitor = window == 0 ? 0 : MonitorFromWindow(window, MonitorDefaultToNearest);
        return monitor != 0 ? monitor :
            MonitorFromPoint(GetCursorPos(out var point) ? point : Point.Empty, MonitorDefaultToNearest);
    }

    private bool RefreshEnvironment(nint monitor)
    {
        try
        {
            var bounds = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref bounds)) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (MonitorFromWindow(_window, MonitorDefaultToNearest) != monitor)
            {
                // Move the per-monitor-aware HWND before querying its DPI and rendering the new surface.
                var centerX = bounds.Work.Left + (bounds.Work.Right - bounds.Work.Left) / 2;
                var centerY = bounds.Work.Top + (bounds.Work.Bottom - bounds.Work.Top) / 2;
                if (!SetWindowPos(_window, 0, centerX, centerY, 1, 1, SwpNoZOrder | SwpNoRedraw | SwpNoActivate))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            var dpi = GetDpiForWindow(_window);
            _monitor = monitor;
            _scale = dpi == 0 ? 1f : dpi / 96f;
            _maximumPreviewWidth = Math.Max(1, (int)((bounds.Monitor.Right - bounds.Monitor.Left) / (8 * _scale)));
            var width = _preview is null ? Math.Max(MaximumWidth, _current.Width) : _maximumPreviewWidth;
            var height = Math.Max(_current.Height, _preview is null ? Height : GetMaximumPreviewHeight(width));
            if (_caption is { } caption)
            {
                _maximumCaptionWidth = Math.Max(90, (bounds.Work.Right - bounds.Work.Left) / _scale * caption.Width / 100);
                _maximumCaptionHeight = Math.Clamp((bounds.Work.Bottom - bounds.Work.Top) / _scale * .38f, 82, 360);
                width = Math.Max(_current.Width, _maximumCaptionWidth);
                height = Math.Max(_current.Height, _maximumCaptionHeight);
            }
            var size = new Size((int)Math.Ceiling((width + 2 * ShadowInset) * _scale),
                (int)Math.Ceiling((height + 2 * ShadowInset) * _scale));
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
            var inputFailed = _outcome == OverlayOutcome.InputFailed;
            var dark = inputFailed || _theme == ElementTheme.Dark || (_theme == ElementTheme.Default &&
                FromSystemColor(UIColorType.Background).GetBrightness() < 0.5);
            var fill = _contrast ? FromSystemColor(UIColorType.Background) : inputFailed ? Color.FromArgb(74, 45, 9) :
                dark ? Color.FromArgb(30, 35, 37) : Color.FromArgb(247, 250, 249);
            var ink = _contrast ? FromSystemColor(UIColorType.Foreground) : dark ? Color.FromArgb(244, 248, 247) : Color.FromArgb(24, 30, 31);
            _warningColor = _contrast ? ink : dark ? Color.FromArgb(247, 200, 74) : Color.FromArgb(182, 108, 0);
            var labelInk = inputFailed ? _warningColor : ink;
            var accent = inputFailed || _contrast ? labelInk : dark ? Color.FromArgb(94, 234, 212) : Color.FromArgb(15, 118, 110);
            _fill.Color = !_contrast && _material == AppMaterial.Acrylic ? Color.FromArgb(244, fill) : fill;
            _ink.Color = labelInk;
            _previewInk.Color = _contrast ? ink : Color.White;
            _accent.Color = _indicator.Color = accent;
            _successColor = _contrast ? ink : dark ? Color.FromArgb(115, 214, 118) : Color.FromArgb(16, 124, 16);
            _errorColor = _contrast ? ink : dark ? Color.FromArgb(255, 138, 148) : Color.FromArgb(196, 43, 28);
            _neutralColor = _contrast ? ink : Color.FromArgb(dark ? 170 : 110, ink);
            _actionFillRest = _contrast ? Color.Transparent : Color.FromArgb(dark ? 26 : 18, labelInk);
            _actionFillHover = _contrast ? FromSystemColor(UIColorType.Accent) : Color.FromArgb(dark ? 54 : 36, labelInk);
            _actionFillPressed = _contrast ? FromSystemColor(UIColorType.Accent) : Color.FromArgb(dark ? 82 : 58, labelInk);
            _actionGlyphColor = inputFailed || _contrast ? labelInk : Color.FromArgb(dark ? 215 : 185, ink);
            _border.Color = _contrast ? ink : Color.FromArgb(inputFailed ? 130 : dark ? 78 : 50, accent);
            if (_caption is { } currentCaption && !_contrast)
            {
                _fill.Color = Color.FromArgb(currentCaption.Opacity * 255 / 100, 24, 29, 32);
                _ink.Color = Color.FromArgb(247, 249, 250);
                _border.Color = Color.FromArgb(currentCaption.Opacity * 76 / 100, 174, 213, 207);
            }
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
                DrawBackground(surface.BeginBackground(_scale), surface.Size);
                _backgroundValid = true;
            }
            var graphics = surface.BeginFrame(_scale, useBackground: stationary);
            if (!stationary) DrawBackground(graphics, surface.Size);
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

    private void DrawBackground(Graphics graphics, Size size)
    {
        var width = _preview is null ? _current.Width : Math.Min(_current.Width, _maximumPreviewWidth);
        var capsule = _capsule = new RectangleF((size.Width / _scale - width) / 2,
            size.Height / _scale - ShadowInset - _current.Height, width, _current.Height);
        if (!_contrast && _caption is not { Opacity: 0 })
        {
            for (var index = 0; index < _shadow.Length; index++)
            {
                var radius = _shadow.Length - index;
                var halo = RectangleF.Inflate(capsule, radius, radius);
                halo.Offset(0, 3);
                _detail.Reset();
                AddBackgroundShape(_detail, halo, radius);
                if (_caption is { } caption)
                {
                    using var shadow = new SolidBrush(Color.FromArgb(_shadow[index].Color.A * caption.Opacity / 100, Color.Black));
                    graphics.FillPath(shadow, _detail);
                }
                else graphics.FillPath(_shadow[index], _detail);
            }
        }
        _outline.Reset();
        AddBackgroundShape(_outline, capsule);
        graphics.FillPath(_fill, _outline);
        graphics.DrawPath(_border, _outline);

        graphics.SetClip(_outline);
        if (_caption is not null && _captionFont is { } captionFont)
        {
            var area = CaptionBounds(capsule);
            if (area.Width > 0 && area.Height >= captionFont.Height)
            {
                if (!_contrast)
                {
                    var shadow = area;
                    shadow.Offset(0.9f, 1.3f);
                    graphics.DrawString(_fittedCaption, captionFont, _captionShadow, shadow, _previewLayout);
                }
                graphics.DrawString(_fittedCaption, captionFont, _ink, area, _previewLayout);
            }
        }
        else if (_preview is { } preview)
        {
            var titleWidth = capsule.Width - PreviewPadding - ActionRightMargin - ActionButtonSize - 8;
            if (titleWidth > 0)
                graphics.DrawString(_text, _labelFont, _ink,
                    new RectangleF(capsule.Left + PreviewPadding, capsule.Top, titleWidth, PreviewHeaderHeight), _textLayout);
            var area = GetPreviewTextBounds(capsule);
            if (area.Width > 0 && area.Height > 0)
                graphics.DrawString(preview, _previewFont, _previewInk, area, _previewLayout);
        }
        else
        {
            if (!_working || !_animate) DrawIndicator(graphics);
            var textWidth = capsule.Width - (_recording ? 92 : HasAction ? 84 : 54);
            if (textWidth > 0)
                graphics.DrawString(_text, _labelFont, _ink,
                    new RectangleF(capsule.Left + 38, capsule.Top, textWidth, capsule.Height), _textLayout);
        }
        graphics.ResetClip();
    }

    private void AddBackgroundShape(GraphicsPath path, RectangleF bounds, float spread = 0)
    {
        if (_preview is null && _caption is null) AddCapsule(path, bounds);
        else
        {
            var radius = Math.Min(PreviewCornerRadius + spread, Math.Min(bounds.Width, bounds.Height) / 2);
            path.AddRoundedRectangle(bounds, new SizeF(radius, radius));
        }
    }

    private void DrawActivity(Graphics graphics)
    {
        if (!_recording && !(_working && _animate) && !(HasAction && _actionProgress > 0.01f)) return;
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
        if (HasAction && _actionProgress > 0.01f) DrawActionButton(graphics);
        graphics.ResetClip();
    }

    private void DrawActionButton(Graphics graphics)
    {
        var rowHeight = _preview is null ? _capsule.Height : PreviewHeaderHeight;
        var rect = _actionButtonRect = new RectangleF(
            _capsule.Right - ActionRightMargin - ActionButtonSize,
            _capsule.Top + (rowHeight - ActionButtonSize) / 2f,
            ActionButtonSize, ActionButtonSize);
        var scale = 0.72f + 0.28f * _actionProgress;
        var cx = rect.Left + rect.Width / 2f;
        var cy = rect.Top + rect.Height / 2f;
        var size = ActionButtonSize * scale;
        var drawRect = new RectangleF(cx - size / 2f, cy - size / 2f, size, size);
        var fillColor = _actionHovered ? (_actionPressed ? _actionFillPressed : _actionFillHover) : _actionFillRest;
        if (fillColor.A > 0)
        {
            using var fillBrush = new SolidBrush(Color.FromArgb((int)Math.Round(fillColor.A * _actionProgress), fillColor));
            graphics.FillEllipse(fillBrush, drawRect);
        }
        if (_contrast)
        {
            using var contrastBorder = new Pen(_ink, 1f);
            graphics.DrawEllipse(contrastBorder, drawRect);
        }
        var glyphAlpha = (int)Math.Round((_actionHovered ? 255 : _actionGlyphColor.A) * _actionProgress);
        using var pen = new Pen(Color.FromArgb(glyphAlpha, _actionGlyphColor), 1.45f)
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
        else if (_copied)
        {
            DrawCheckMark(graphics, pen, cx, cy, scale);
        }
        else
        {
            DrawClipboard(graphics, pen, cx, cy, scale);
        }
    }

    private void ResetActionPointer()
    {
        _actionButtonRect = RectangleF.Empty;
        _actionHovered = _trackingLeave = false;
        if (!_actionPressed) return;
        _actionPressed = false;
        ReleaseCapture();
    }

    private void SetClickThrough(bool clickThrough)
    {
        if (_clickThrough == clickThrough) return;
        _clickThrough = clickThrough;
        var style = BaseExtendedStyle | (clickThrough ? WsExTransparent : 0);
        SetWindowLongPtr(_window, -20, (nint)style);
    }

    private bool IsScreenPointInActionButton(nint lParam)
    {
        var screenX = (short)(lParam.ToInt64() & 0xFFFF);
        var screenY = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
        return IsPointInActionButton((screenX - _origin.X) / _scale, (screenY - _origin.Y) / _scale);
    }

    private bool IsClientPointInActionButton(nint lParam)
    {
        var clientX = (short)(lParam.ToInt64() & 0xFFFF);
        var clientY = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
        return IsPointInActionButton(clientX / _scale, clientY / _scale);
    }

    private bool IsPointInActionButton(float x, float y)
    {
        if (_actionButtonRect.IsEmpty) return false;
        var hit = RectangleF.Inflate(_actionButtonRect, 3f, 3f);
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
                OverlayOutcome.Success or OverlayOutcome.Copied => _successColor,
                OverlayOutcome.Warning or OverlayOutcome.InputFailed => _warningColor,
                OverlayOutcome.Error => _errorColor,
                _ => _neutralColor
            };
            if (_outcome != OverlayOutcome.Copied) graphics.DrawEllipse(_toneIndicator, x - 6.5f, y - 6.5f, 13, 13);
            switch (_outcome)
            {
                case OverlayOutcome.Copied:
                    DrawClipboard(graphics, _toneIndicator, x, y, 1.15f);
                    break;
                case OverlayOutcome.Success:
                    DrawCheckMark(graphics, _toneIndicator, x, y);
                    break;
                case OverlayOutcome.Warning:
                case OverlayOutcome.InputFailed:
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

    private static void DrawCheckMark(Graphics graphics, Pen pen, float x, float y, float scale = 1f) =>
        graphics.DrawLines(pen, [new PointF(x - 3.2f * scale, y + 0.2f * scale),
            new PointF(x - 0.8f * scale, y + 2.6f * scale), new PointF(x + 3.4f * scale, y - 2.3f * scale)]);

    private static void DrawClipboard(Graphics graphics, Pen pen, float x, float y, float scale)
    {
        var width = 8.4f * scale;
        var height = 9.6f * scale;
        var top = y - height / 2f + 0.8f * scale;
        graphics.DrawRectangle(pen, x - width / 2f, top, width, height - 1.2f * scale);
        var clipWidth = 4.2f * scale;
        var clipHeight = 2f * scale;
        graphics.DrawRectangle(pen, x - clipWidth / 2f, top - clipHeight * 0.65f, clipWidth, clipHeight);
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
        _visible = _dismissing = _recording = _working = _copied = false;
        _action = OverlayAction.None;
        _preview = null;
        _caption = null;
        _fittedCaption = "";
        _actionAnimStart = 0;
        _actionProgress = 0;
        ResetActionPointer();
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
        _previewInk.Dispose();
        _captionShadow.Dispose();
        _captionFont?.Dispose();
        _ink.Dispose();
        _fill.Dispose();
        foreach (var brush in _shadow) brush.Dispose();
        _detail.Dispose();
        _outline.Dispose();
        _previewLayout.Dispose();
        _previewFont.Dispose();
        _textLayout.Dispose();
        _labelFont.Dispose();
    }

    private readonly record struct Motion(float Width, float Height, float Opacity);

    private sealed record CaptionDisplay(string Text, int Opacity, int FontSize, int Width);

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
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern nint SetCapture(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref TrackMouseEventStruct eventTrack);
    [DllImport("user32.dll")] private static extern void NotifyWinEvent(uint eventId, nint hwnd, int objectId, int childId);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint hwnd, nint insertAfter,
        int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(Point point, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
}
