using System.ComponentModel;
using System.Runtime.InteropServices;

namespace LocalTypeless.Desktop;

internal sealed class WindowSubclass : IDisposable
{
    private static int _nextId;
    private readonly SubclassProc _procedure;
    private readonly nuint _id = (nuint)Interlocked.Increment(ref _nextId);
    private nint _window;

    public WindowSubclass(nint window, Func<uint, nuint, nint, nint?> handler)
    {
        _window = window;
        _procedure = (hwnd, message, wParam, lParam, _, _) =>
        {
            if (message == 0x0082) Dispose();
            return handler(message, wParam, lParam) ?? DefSubclassProc(hwnd, message, wParam, lParam);
        };
        if (!SetWindowSubclass(window, _procedure, _id, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public void Dispose()
    {
        if (_window == 0) return;
        RemoveWindowSubclass(_window, _procedure, _id);
        _window = 0;
    }

    private delegate nint SubclassProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProc procedure, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc procedure, nuint id);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);
}
