using System.ComponentModel;
using System.Runtime.InteropServices;
using OpenTypeless.Core;

namespace OpenTypeless.Desktop;

public sealed class NativeTray : IDisposable
{
    private const uint TrayMessage = 0x8001;
    private const uint Select = 0x0400;
    private const uint KeySelect = 0x0401;
    private const uint ContextMenu = 0x007B;
    private const uint MouseUp = 0x0202;
    private const uint MouseRightUp = 0x0205;
    private readonly nint _window;
    private readonly uint _taskbarCreated;
    private readonly WindowSubclass _subclass;
    private readonly nint _customIcon;
    private TrayData _iconData;
    private bool _disposed;

    public NativeTray(nint hwnd)
    {
        _window = hwnd;
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        // Explorer restarts as a medium-integrity process and broadcasts this registered message.
        ChangeWindowMessageFilterEx(hwnd, _taskbarCreated, 1, 0);
        ChangeWindowMessageFilterEx(hwnd, TrayMessage, 1, 0);
        var executable = Environment.ProcessPath;
        if (executable is not null) ExtractIconEx(executable, 0, 0, out _customIcon, 1);
        _iconData = new()
        {
            Size = (uint)Marshal.SizeOf<TrayData>(), Window = hwnd, Id = 1,
            Flags = 0x87, Callback = TrayMessage,
            Icon = _customIcon != 0 ? _customIcon : LoadIcon(0, 32512),
            Tooltip = "OpenTypeless", Info = "", Title = ""
        };
        _subclass = new WindowSubclass(hwnd, OnMessage);
        if (!AddIcon())
        {
            Dispose();
            throw new Win32Exception(L10n.Get("Desktop.TrayIconCreationFailed"));
        }
    }

    public bool CanCancel { get; set; }
    public event Action? OpenRequested;
    public event Action? CancelRequested;
    public event Action? QuitRequested;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ShellNotifyIcon(2, ref _iconData);
        _subclass.Dispose();
        if (_customIcon != 0) DestroyIcon(_customIcon);
    }

    private bool AddIcon()
    {
        if (!ShellNotifyIcon(0, ref _iconData)) return false;
        _iconData.Version = 4;
        ShellNotifyIcon(4, ref _iconData);
        return true;
    }

    private nint? OnMessage(uint message, nuint wParam, nint lParam)
    {
        if (message == _taskbarCreated) AddIcon();
        if (message != TrayMessage) return null;
        switch ((uint)lParam & 0xFFFFu)
        {
            case Select or KeySelect or MouseUp: OpenRequested?.Invoke(); break;
            case ContextMenu or MouseRightUp: ShowMenu(); break;
        }
        return 0;
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        if (menu == 0) return;
        uint command;
        try
        {
            AppendMenu(menu, 0, 1, L10n.Get("Desktop.TrayOpen"));
            if (CanCancel) AppendMenu(menu, 0, 2, L10n.Get("Desktop.TrayCancel"));
            AppendMenu(menu, 0x800, 0, null);
            AppendMenu(menu, 0, 3, L10n.Get("Desktop.TrayQuit"));
            if (!GetCursorPos(out var point)) return;
            SetForegroundWindow(_window);
            command = TrackPopupMenu(menu, 0x0102, point.X, point.Y, 0, _window, 0);
            PostMessage(_window, 0, 0, 0);
        }
        finally { DestroyMenu(menu); }

        switch (command)
        {
            case 1: OpenRequested?.Invoke(); break;
            case 2: CancelRequested?.Invoke(); break;
            case 3: QuitRequested?.Invoke(); break;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TrayData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Callback;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tooltip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW")] private static extern bool ShellNotifyIcon(uint message, ref TrayData data);
    [DllImport("shell32.dll", EntryPoint = "ExtractIconExW", CharSet = CharSet.Unicode)] private static extern uint ExtractIconEx(string file, int index, nint large, out nint small, uint count);
    [DllImport("user32.dll", EntryPoint = "LoadIconW")] private static extern nint LoadIcon(nint instance, nint name);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string value);
    [DllImport("user32.dll")] private static extern bool ChangeWindowMessageFilterEx(nint hwnd, uint message, uint action, nint filter);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(nint menu, uint flags, nuint id, string? title);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint area);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(nint hwnd, uint message, nuint wParam, nint lParam);
}
