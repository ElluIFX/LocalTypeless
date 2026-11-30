using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using LocalTypeless.Core;

namespace LocalTypeless.Desktop;

public enum TrayCommand : uint { Open = 1, CopyLatest, Cancel, ToggleShortcuts, Speech, Settings, Quit }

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
    private readonly DispatcherQueueTimer _retry;
    private readonly nint _customIcon;
    private TrayData _iconData;
    private bool _disposed;
    private bool _version4;

    public NativeTray(nint hwnd, DispatcherQueue dispatcher)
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
            Tooltip = "LocalTypeless", Info = "", Title = ""
        };
        _subclass = new WindowSubclass(hwnd, OnMessage);
        _retry = dispatcher.CreateTimer();
        _retry.Interval = TimeSpan.FromSeconds(1);
        _retry.Tick += (_, _) => EnsureIcon();
        EnsureIcon();
    }

    public bool CanCancel { get; set; }
    public bool CanCopyLatest { get; set; }
    public bool CanToggleShortcuts { get; set; }
    public bool ShortcutsPaused { get; set; }
    public event Action<TrayCommand>? Invoked;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _retry.Stop();
        ShellNotifyIcon(2, ref _iconData);
        _subclass.Dispose();
        if (_customIcon != 0) DestroyIcon(_customIcon);
    }

    private void EnsureIcon()
    {
        if (!ShellNotifyIcon(0, ref _iconData) && !ShellNotifyIcon(1, ref _iconData))
        {
            if (!_retry.IsRunning)
            {
                DiagnosticLog.Write("tray.icon", "waiting-for-shell");
                _retry.Start();
            }
            return;
        }
        _iconData.Version = 4;
        _version4 = ShellNotifyIcon(4, ref _iconData);
        _retry.Stop();
    }

    private nint? OnMessage(uint message, nuint wParam, nint lParam)
    {
        if (message == _taskbarCreated) EnsureIcon();
        if (message != TrayMessage) return null;
        switch ((uint)lParam & 0xFFFFu)
        {
            case Select or KeySelect: Invoked?.Invoke(TrayCommand.Open); break;
            case MouseUp when !_version4: Invoked?.Invoke(TrayCommand.Open); break;
            case ContextMenu when _version4:
                ShowMenu(new Point { X = (short)(wParam & 0xFFFF), Y = (short)((wParam >> 16) & 0xFFFF) });
                break;
            case MouseRightUp when !_version4:
                if (GetCursorPos(out var point)) ShowMenu(point);
                break;
        }
        return 0;
    }

    private void ShowMenu(Point point)
    {
        var menu = CreatePopupMenu();
        if (menu == 0) return;
        uint command;
        try
        {
            Add(TrayCommand.Open, "TrayOpen");
            SetMenuDefaultItem(menu, (uint)TrayCommand.Open, false);
            AppendMenu(menu, 0x800, 0, null);
            Add(TrayCommand.CopyLatest, "TrayCopyLatest", CanCopyLatest);
            Add(TrayCommand.Cancel, "TrayCancel", CanCancel);
            Add(TrayCommand.ToggleShortcuts, ShortcutsPaused ? "TrayResumeShortcuts" : "TrayPauseShortcuts", CanToggleShortcuts);
            AppendMenu(menu, 0x800, 0, null);
            Add(TrayCommand.Speech, "TraySpeech");
            Add(TrayCommand.Settings, "TraySettings");
            AppendMenu(menu, 0x800, 0, null);
            Add(TrayCommand.Quit, "TrayQuit");
            SetForegroundWindow(_window);
            command = TrackPopupMenu(menu, 0x0102, point.X, point.Y, 0, _window, 0);
            PostMessage(_window, 0, 0, 0);
        }
        finally { DestroyMenu(menu); }

        if (command != 0) Invoked?.Invoke((TrayCommand)command);

        void Add(TrayCommand action, string label, bool enabled = true) =>
            AppendMenu(menu, enabled ? 0u : 1u, (nuint)action, L10n.Get("Desktop." + label));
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
    [DllImport("user32.dll")] private static extern bool SetMenuDefaultItem(nint menu, uint item, bool byPosition);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(nint menu, uint flags, nuint id, string? title);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint area);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(nint hwnd, uint message, nuint wParam, nint lParam);
}
