using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace LocalTypeless.Desktop;

internal sealed class LayeredOverlaySurface : IDisposable
{
    private readonly Bitmap _bitmap;
    private readonly Bitmap _background;
    private readonly Graphics _graphics, _backgroundGraphics;
    private readonly nint _memoryDc, _dib, _previous;

    public Size Size { get; }

    public LayeredOverlaySurface(Size size)
    {
        Size = size;
        _memoryDc = CreateCompatibleDC(0);
        if (_memoryDc == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        var header = new BitmapInfoHeader
        {
            Size = Marshal.SizeOf<BitmapInfoHeader>(), Width = size.Width, Height = -size.Height, Planes = 1, BitCount = 32
        };
        _dib = CreateDIBSection(_memoryDc, in header, 0, out var bits, 0, 0);
        if (_dib == 0)
        {
            var error = Marshal.GetLastWin32Error();
            DeleteDC(_memoryDc);
            throw new Win32Exception(error);
        }
        _previous = SelectObject(_memoryDc, _dib);
        try
        {
            if (_previous == 0 || _previous == -1) throw new Win32Exception(Marshal.GetLastWin32Error());
            _bitmap = new Bitmap(size.Width, size.Height, 4 * size.Width, PixelFormat.Format32bppPArgb, bits);
            _graphics = Graphics.FromImage(_bitmap);
            _background = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            _backgroundGraphics = Graphics.FromImage(_background);
            Configure(_graphics);
            Configure(_backgroundGraphics);
        }
        catch
        {
            _backgroundGraphics?.Dispose();
            _background?.Dispose();
            _graphics?.Dispose();
            _bitmap?.Dispose();
            ReleaseNativeSurface();
            throw;
        }
    }

    private static void Configure(Graphics graphics)
    {
        graphics.PageUnit = GraphicsUnit.Pixel;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
    }

    public Graphics BeginBackground(float scale)
    {
        _backgroundGraphics.ResetTransform();
        _backgroundGraphics.Clear(Color.Transparent);
        _backgroundGraphics.ScaleTransform(scale, scale);
        return _backgroundGraphics;
    }

    public Graphics BeginFrame(float scale, bool useBackground)
    {
        _graphics.ResetTransform();
        if (useBackground)
        {
            // Copy the premultiplied alpha, including pixels outside the capsule.
            _graphics.CompositingMode = CompositingMode.SourceCopy;
            _graphics.DrawImage(_background, new Rectangle(Point.Empty, Size), 0, 0, Size.Width, Size.Height, GraphicsUnit.Pixel);
            _graphics.CompositingMode = CompositingMode.SourceOver;
        }
        else _graphics.Clear(Color.Transparent);
        _graphics.ScaleTransform(scale, scale);
        return _graphics;
    }

    public void Present(nint hwnd, Point origin, byte opacity)
    {
        _graphics.Flush(FlushIntention.Sync);
        var size = Size;
        var source = Point.Empty;
        var blend = new BlendFunction { Opacity = opacity, AlphaFormat = 1 };
        if (!UpdateLayeredWindow(hwnd, 0, in origin, in size, _memoryDc, in source, 0, in blend, 2))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public void Dispose()
    {
        _backgroundGraphics.Dispose();
        _background.Dispose();
        _graphics.Dispose();
        _bitmap.Dispose();
        ReleaseNativeSurface();
    }

    private void ReleaseNativeSurface()
    {
        if (_previous != 0 && _previous != -1) SelectObject(_memoryDc, _previous);
        DeleteObject(_dib);
        DeleteDC(_memoryDc);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size, Width, Height;
        public ushort Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlendFunction { public byte Operation, Flags, Opacity, AlphaFormat; }

    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateCompatibleDC(nint hdc);
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateDIBSection(nint hdc, in BitmapInfoHeader info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint SelectObject(nint hdc, nint item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint hdc);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(nint hwnd, nint destination, in Point position, in Size dimensions,
        nint source, in Point sourceOrigin, uint colorKey, in BlendFunction blend, uint flags);
}
