using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace OpenTypeless.Desktop;

internal sealed class LayeredOverlaySurface : IDisposable
{
    private readonly Bitmap _bitmap;
    private readonly nint _memoryDc, _dib, _previous;

    public Size Size { get; }
    public Graphics Graphics { get; }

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
            Graphics = System.Drawing.Graphics.FromImage(_bitmap);
            Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            Graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        }
        catch
        {
            Graphics?.Dispose();
            _bitmap?.Dispose();
            ReleaseNativeSurface();
            throw;
        }
    }

    public void Present(nint hwnd, Point origin, byte opacity)
    {
        Graphics.Flush(FlushIntention.Sync);
        var size = Size;
        var source = Point.Empty;
        var blend = new BlendFunction { Opacity = opacity, AlphaFormat = 1 };
        if (!UpdateLayeredWindow(hwnd, 0, in origin, in size, _memoryDc, in source, 0, in blend, 2))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public void Dispose()
    {
        Graphics.Dispose();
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
