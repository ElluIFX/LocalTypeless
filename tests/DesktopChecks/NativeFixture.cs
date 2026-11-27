using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenTypeless.DesktopChecks;

internal static class NativeFixture
{
    private const uint FocusSecond = 0x8001;
    private const uint FocusFirst = 0x8002;
    private const uint ResetFirst = 0x8003;
    private const uint Close = 0x0010;
    private const uint SetSelection = 0x00B1;

    public static nint ForegroundWindow => GetForegroundWindow();

    public static bool BelongsTo(nint window, int process) =>
        GetWindowThreadProcessId(window, out var owner) != 0 && owner == (uint)process;

    public static void RequestForeground(nint window) => SetForegroundWindow(window);
    public static void RequestFixtureFocus(nint window) => PostMessage(window, FocusFirst, 0, 0);
    public static void RequestReset(nint window) => PostMessage(window, ResetFirst, 0, 0);
    public static void RequestSecondField(nint window) => PostMessage(window, FocusSecond, 0, 0);
    public static void RequestClose(nint window) => PostMessage(window, Close, 0, 0);

    public static nint FindOwnWindow(string title)
    {
        nint found = 0;
        EnumThreadWindows(GetCurrentThreadId(), (window, _) =>
        {
            var text = new StringBuilder(256);
            GetWindowText(window, text, text.Capacity);
            if (!string.Equals(text.ToString(), title, StringComparison.Ordinal)) return true;
            found = window;
            return false;
        }, 0);
        return found;
    }

    public static bool IsVisible(nint window) => window != 0 && IsWindowVisible(window);

    public static nint CreateClipboardOwner() => CreateWindowEx(0, "STATIC", "OpenTypeless clipboard fixture",
        0, 0, 0, 0, 0, 0, 0, GetModuleHandle(0), 0);

    public static void DestroyClipboardOwner(nint window) => DestroyWindow(window);

    public static string ReadFixtureText(nint control)
    {
        var buffer = new StringBuilder(1024);
        ReadWindowText(control, 0x000D, (nuint)buffer.Capacity, buffer);
        return buffer.ToString();
    }

    public static nint FocusedWindow(nint window)
    {
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        var thread = GetWindowThreadProcessId(window, out _);
        return thread != 0 && GetGUIThreadInfo(thread, ref info) ? info.Focus : 0;
    }

    public static int Run(string initialText, string selection)
    {
        var instance = GetModuleHandle(0);
        var window = CreateWindowEx(0, "STATIC", "OpenTypeless — desktop fixture", 0x00CF0000,
            80, 80, 480, 240, 0, 0, instance, 0);
        if (window == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        const uint ChildVisibleEdit = 0x50810004;
        if (LoadLibrary("Msftedit.dll") == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        var first = CreateWindowEx(0, "RICHEDIT50W", initialText, ChildVisibleEdit, 12, 12, 440, 100, window, 0, instance, 0);
        var second = CreateWindowEx(0, "RICHEDIT50W", "Untouched", ChildVisibleEdit, 12, 124, 440, 50, window, 0, instance, 0);
        if (first == 0 || second == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        var start = initialText.IndexOf(selection, StringComparison.Ordinal);
        void SeedSelection()
        {
            SetWindowText(first, initialText);
            SendMessage(first, SetSelection, (nuint)start, start + selection.Length);
        }

        var subclass = new SubclassProcedure((hwnd, message, wParam, lParam, id, data) =>
        {
            if (message == FocusFirst)
            {
                SetForegroundWindow(hwnd);
                SetFocus(first);
                return 0;
            }
            if (message == ResetFirst) { SeedSelection(); return 0; }
            if (message == FocusSecond) { SetFocus(second); return 0; }
            if (message == Close) { PostQuitMessage(0); return 0; }
            return DefSubclassProc(hwnd, message, wParam, lParam);
        });
        if (!SetWindowSubclass(window, subclass, 1, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());

        try
        {
            ShowWindow(window, 5);
            SetForegroundWindow(window);
            SetFocus(first);
            SeedSelection();
            Console.WriteLine($"{window} {first} {second}");
            while (GetMessage(out var message, 0, 0, 0) > 0)
            {
                TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
        }
        finally
        {
            RemoveWindowSubclass(window, subclass, 1);
            DestroyWindow(window);
            GC.KeepAlive(subclass);
        }
        return 0;
    }

    private delegate nint SubclassProcedure(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    private delegate bool WindowEnumerator(nint window, nint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int CaretLeft, CaretTop, CaretRight, CaretBottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowEx(uint exStyle, string className, string text, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, WindowEnumerator callback, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hwnd, StringBuilder title, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowText(nint hwnd, string text);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint SetFocus(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(nint hwnd, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendMessage(nint hwnd, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode)] private static extern nint ReadWindowText(nint hwnd, uint message, nuint wParam, StringBuilder text);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int exitCode);
    [DllImport("user32.dll", EntryPoint = "GetMessageW")] private static extern int GetMessage(out Message message, nint hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")] private static extern nint DispatchMessage(ref Message message);
    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW")] private static extern nint GetModuleHandle(nint name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint LoadLibrary(string name);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("comctl32.dll", SetLastError = true)] private static extern bool SetWindowSubclass(nint hwnd, SubclassProcedure procedure, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProcedure procedure, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);
}
