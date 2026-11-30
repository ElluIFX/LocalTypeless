using System.Runtime.InteropServices;

namespace LocalTypeless.Desktop;

public static class DesktopClipboard
{
    private const uint UnicodeText = 13;
    private const int ContextLimit = 16_384;

    public static uint Sequence => GetClipboardSequenceNumber();

    public static string? ReadText(uint? expectedSequence = null)
    {
        if (!OpenClipboard(0)) return null;
        try
        {
            if (expectedSequence.HasValue && Sequence != expectedSequence.Value) return null;
            var handle = GetClipboardData(UnicodeText);
            if (handle == 0) return null;
            var address = GlobalLock(handle);
            if (address == 0) return null;
            try
            {
                var units = (int)Math.Min(GlobalSize(handle) / sizeof(char), (nuint)ContextLimit);
                var text = Marshal.PtrToStringUni(address, units);
                var end = text.IndexOf('\0');
                return end < 0 ? text : text[..end];
            }
            finally { GlobalUnlock(handle); }
        }
        finally { CloseClipboard(); }
    }

    public static bool WriteText(string text, nint owner = default)
    {
        if (owner == 0) owner = GetActiveWindow();
        if (owner == 0 || text.Contains('\0')) return false;
        var data = (text + '\0').ToCharArray();
        var handle = GlobalAlloc(0x0002, checked((nuint)data.Length * sizeof(char)));
        if (handle == 0) return false;
        try
        {
            var address = GlobalLock(handle);
            if (address == 0) return false;
            try { Marshal.Copy(data, 0, address, data.Length); }
            finally { GlobalUnlock(handle); }

            if (!OpenClipboard(owner)) return false;
            try
            {
                if (!EmptyClipboard() || SetClipboardData(UnicodeText, handle) == 0) return false;
                handle = 0; // Ownership transferred to the system.
                return true;
            }
            finally { CloseClipboard(); }
        }
        finally { if (handle != 0) GlobalFree(handle); }
    }

    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint hwnd);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("user32.dll")] private static extern nint GetActiveWindow();
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint memory);
}
