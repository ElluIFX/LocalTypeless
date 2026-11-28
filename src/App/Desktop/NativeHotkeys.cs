using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using OpenTypeless.Core;

namespace OpenTypeless.Desktop;

public sealed class NativeHotkeys : IDisposable
{
    private const byte Escape = 0x1B;
    private readonly DispatcherQueue _dispatcher;
    private readonly nint _window;
    private readonly HookProc _keyboardProc;
    private readonly HookProc _mouseProc;
    private readonly Dictionary<int, Binding> _bindings = [];
    private readonly bool[] _observed = new bool[256];
    private readonly bool[] _down = new bool[256];
    private readonly bool[] _consumed = new bool[256];
    private readonly bool[] _capturedMouse = new bool[7];
    private readonly bool[] _capturedKeyboard = new bool[256];
    private readonly object _gate = new();
    private readonly Thread _thread;
    private readonly uint _threadId;
    private readonly ManualResetEventSlim _stop = new();
    private readonly WindowSubclass _subclass;
    private const uint Reinstall = 0x8001;
    private bool _disposed;
    private bool _suspended;
    private uint _suspensionVersion;

    public NativeHotkeys(nint hwnd)
    {
        if (hwnd == 0) throw new ArgumentException("A window handle is required.", nameof(hwnd));
        _window = hwnd;
        _dispatcher = DispatcherQueue.GetForCurrentThread() ?? throw new InvalidOperationException("A dispatcher queue is required.");
        _keyboardProc = HandleKeyboard;
        _mouseProc = HandleMouse;
        var ready = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() => HookLoop(ready)) { IsBackground = true, Name = "OpenTypeless shortcuts" };
        _thread.Start();
        _threadId = ready.Task.GetAwaiter().GetResult();
        _subclass = new WindowSubclass(hwnd, (message, wParam, _) =>
        {
            if ((message == 0x0218 && wParam == 18) || (message == 0x02B1 && wParam == 8))
                PostThreadMessage(_threadId, Reinstall, 0, 0);
            return null;
        });
        if (!WTSRegisterSessionNotification(hwnd, 0))
            DiagnosticLog.Write("shortcuts.session-notification", Marshal.GetLastWin32Error().ToString());
    }

    public event Action<int, bool, long>? Edge;
    public event Action<uint, bool>? CaptureMouseEdge;
    public event Action<uint, bool>? CaptureKeyboardEdge;
    public event Action<bool>? AvailabilityChanged;
    public event Action? InputReset;

    public bool IsSuspended
    {
        get { lock (_gate) return _suspended; }
        set
        {
            lock (_gate)
            {
                if (_suspended == value) return;
                _suspended = value;
                _suspensionVersion++;
                foreach (var binding in _bindings.Values)
                {
                    binding.Active = false;
                    binding.Blocked = binding.Keys.All(IsDown);
                }
            }
        }
    }

    public bool TrySet(int id, Hotkey shortcut, out string? error)
    {
        error = null;
        if (shortcut.UsesPrimaryMouseButtons)
        {
            error = L10n.Get("Core.PrimaryMouseButtonsReserved");
            return false;
        }
        var keys = new HashSet<byte>();
        const uint modifierMask = 0xFu;
        if ((shortcut.Modifiers & ~modifierMask) != 0 || shortcut.Keys.Any(key => key is 0 or > 254))
        {
            error = L10n.Get("Desktop.InvalidShortcutKey");
            return false;
        }

        foreach (var key in shortcut.Keys) keys.Add(Group((byte)key));
        if ((shortcut.Modifiers & 1) != 0) keys.Add(0x12);
        if ((shortcut.Modifiers & 2) != 0) keys.Add(0x11);
        if ((shortcut.Modifiers & 4) != 0) keys.Add(0x10);
        if ((shortcut.Modifiers & 8) != 0) keys.Add(0x5B);

        if (keys.Count == 0 || keys.Contains(Escape))
        {
            error = L10n.Get("Desktop.ShortcutEscapeReserved");
            return false;
        }

        lock (_gate)
        {
            if (_bindings.TryGetValue(id, out var previous) && previous.Keys.SetEquals(keys)) return true;
            foreach (var (otherId, other) in _bindings)
            {
                if (otherId == id) continue;
                if (!other.Keys.IsSubsetOf(keys) && !keys.IsSubsetOf(other.Keys)) continue;
                error = L10n.Get("Desktop.ShortcutOverlaps");
                return false;
            }

            SetBinding(id, keys);
            return true;
        }
    }

    private void SetBinding(int id, HashSet<byte> keys)
    {
        _bindings[id] = new Binding(keys);
        UpdateObservedKeys();
        _bindings[id].Blocked = keys.All(IsDown);
    }

    public void SetCancelEnabled(int id, bool enabled)
    {
        lock (_gate)
        {
            if (_bindings.TryGetValue(id, out var binding) && !binding.IsCancel)
                throw new ArgumentException("The cancellation ID is already assigned.", nameof(id));
            if (enabled && binding is null) SetBinding(id, [Escape]);
            else if (!enabled && binding is not null) Remove(id);
        }
    }

    public void Remove(int id)
    {
        lock (_gate)
            if (_bindings.Remove(id)) UpdateObservedKeys();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _bindings.Clear();
        }
        WTSUnRegisterSessionNotification(_window);
        _subclass.Dispose();
        _stop.Set();
        PostThreadMessage(_threadId, 0x0012, 0, 0);
        _thread.Join();
        _stop.Dispose();
    }

    private void UpdateObservedKeys()
    {
        for (var key = 1; key < 255; key++)
        {
            var observed = key is not (0x10 or 0x11 or 0x12) &&
                           _bindings.Values.Any(binding => binding.Keys.Contains(Group((byte)key)));
            if (observed && !_observed[key]) _down[key] = (GetAsyncKeyState(key) & 0x8000) != 0;
            else if (!observed) _down[key] = false;
            _observed[key] = observed;
        }
    }

    private void HookLoop(TaskCompletionSource<uint> ready)
    {
        PeekMessage(out _, 0, 0, 0, 0); // Create a thread message queue before publishing its ID.
        var module = GetModuleHandle(null);
        ready.SetResult(GetCurrentThreadId());
        var unavailable = false;
        while (!_stop.IsSet)
        {
            var keyboard = SetWindowsHookEx(13, _keyboardProc, module, 0);
            var mouse = keyboard == 0 ? 0 : SetWindowsHookEx(14, _mouseProc, module, 0);
            var error = Marshal.GetLastWin32Error();
            try
            {
                if (mouse != 0)
                {
                    if (unavailable)
                    {
                        DiagnosticLog.Write("shortcuts.install", "recovered");
                        _dispatcher.TryEnqueue(() => AvailabilityChanged?.Invoke(true));
                        unavailable = false;
                    }
                    int result;
                    Message message;
                    do
                    {
                        result = GetMessage(out message, 0, 0, 0);
                    } while (result > 0 && message.Id != Reinstall);
                    if (result == 0) return;
                    error = Marshal.GetLastWin32Error();
                    ResetInputs();
                    if (result > 0)
                    {
                        DiagnosticLog.Write("shortcuts.resume", "reinstall");
                        continue;
                    }
                }
                if (!unavailable)
                {
                    DiagnosticLog.Write("shortcuts.install", $"Win32 {error}");
                    _dispatcher.TryEnqueue(() => AvailabilityChanged?.Invoke(false));
                    unavailable = true;
                }
            }
            finally
            {
                if (mouse != 0) UnhookWindowsHookEx(mouse);
                if (keyboard != 0) UnhookWindowsHookEx(keyboard);
            }
            _stop.Wait(TimeSpan.FromSeconds(3));
        }
    }

    private void ResetInputs()
    {
        lock (_gate)
        {
            _suspensionVersion++;
            Array.Clear(_observed);
            Array.Clear(_down);
            Array.Clear(_consumed);
            Array.Clear(_capturedMouse);
            Array.Clear(_capturedKeyboard);
            UpdateObservedKeys();
            foreach (var binding in _bindings.Values)
            {
                binding.Active = false;
                binding.Blocked = binding.Keys.All(IsDown);
            }
        }
        _dispatcher.TryEnqueue(() => InputReset?.Invoke());
    }

    private nint HandleKeyboard(int code, nuint message, nint data)
    {
        if (code == 0 && message is 0x0100 or 0x0101 or 0x0104 or 0x0105)
        {
            var key = Marshal.ReadInt32(data);
            var flags = Marshal.ReadInt32(data, 8);
            if (key is > 0 and < 255 && (flags & 0x10) == 0)
            {
                var physical = key switch
                {
                    0x10 => Marshal.ReadInt32(data, 4) == 0x36 ? (byte)0xA1 : (byte)0xA0,
                    0x11 => (flags & 1) != 0 ? (byte)0xA3 : (byte)0xA2,
                    0x12 => (flags & 1) != 0 ? (byte)0xA5 : (byte)0xA4,
                    _ => (byte)key
                };
                var isDown = message is 0x0100 or 0x0104;
                lock (_gate)
                    if (!_disposed && (CaptureButton(physical, isDown, _capturedKeyboard, CaptureKeyboardEdge) ||
                        Process(physical, isDown))) return 1;
            }
        }

        return CallNextHookEx(0, code, message, data);
    }

    private nint HandleMouse(int code, nuint message, nint data)
    {
        if (code == 0 && message is 0x0207 or 0x0208 or 0x020B or 0x020C)
        {
            var flags = Marshal.ReadInt32(data, 12);
            byte key = message switch
            {
                0x0207 or 0x0208 => 4,
                _ => (Marshal.ReadInt32(data, 8) >> 16) == 1 ? (byte)5 : (byte)6
            };
            var isDown = message is 0x0207 or 0x020B;
            lock (_gate)
            {
                if (!_disposed && (CaptureButton(key, isDown, _capturedMouse, CaptureMouseEdge) ||
                    (flags & 1) == 0 && Process(key, isDown))) return 1;
            }
        }

        return CallNextHookEx(0, code, message, data);
    }

    private bool CaptureButton(byte key, bool isDown, bool[] capturedButtons, Action<uint, bool>? capture)
    {
        var captured = capturedButtons[key];
        if (!isDown) capturedButtons[key] = false;
        var capturing = _suspended && capture is not null && GetForegroundWindow() == _window;
        if (capturing && captured != isDown)
        {
            capturedButtons[key] = isDown;
            if (_observed[key]) _down[key] = isDown;
            var version = _suspensionVersion;
            _dispatcher.TryEnqueue(DispatcherQueuePriority.High, () =>
            {
                lock (_gate)
                    if (_disposed || !_suspended || version != _suspensionVersion || GetForegroundWindow() != _window) return;
                capture?.Invoke(key, isDown);
            });
        }
        else if (!isDown && captured && _observed[key]) _down[key] = false;
        return captured || capturing && isDown;
    }

    private bool Process(byte physical, bool isDown)
    {
        var consumed = _consumed[physical];
        if (!isDown) _consumed[physical] = false;
        if (!_observed[physical] || _down[physical] == isDown) return consumed;
        _down[physical] = isDown;
        if (_suspended) return consumed;

        var key = Group(physical);
        foreach (var (id, binding) in _bindings)
        {
            if (!binding.Keys.Contains(key)) continue;
            var allDown = binding.Keys.All(IsDown);
            if (!allDown)
            {
                binding.Blocked = false;
                if (!binding.Active) continue;
                binding.Active = false;
                PostEdge(id, binding, false);
            }
            else if (!binding.Active && !binding.Blocked && isDown && (binding.IsCancel || !HasExtraModifier(binding.Keys)))
            {
                binding.Active = true;
                _consumed[physical] = consumed = true;
                PostEdge(id, binding, true);
            }
        }

        return consumed;
    }

    private void PostEdge(int id, Binding binding, bool isDown)
    {
        var version = _suspensionVersion;
        var timestamp = Stopwatch.GetTimestamp();
        _dispatcher.TryEnqueue(() =>
        {
            lock (_gate)
                if (_suspended || version != _suspensionVersion || !_bindings.TryGetValue(id, out var current) ||
                    !ReferenceEquals(binding, current)) return;
            Edge?.Invoke(id, isDown, timestamp);
        });
    }

    private static bool HasExtraModifier(HashSet<byte> keys) => HasExtra(0x10, keys) || HasExtra(0x11, keys) ||
        HasExtra(0x12, keys) || HasExtra(0x5B, keys);

    private static bool HasExtra(byte modifier, HashSet<byte> keys)
    {
        if (keys.Contains(modifier)) return false;
        return (GetAsyncKeyState(modifier) & 0x8000) != 0 || modifier == 0x5B && (GetAsyncKeyState(0x5C) & 0x8000) != 0;
    }

    private bool IsDown(byte key) => key switch
    {
        0x10 => _down[0xA0] || _down[0xA1],
        0x11 => _down[0xA2] || _down[0xA3],
        0x12 => _down[0xA4] || _down[0xA5],
        0x5B => _down[0x5B] || _down[0x5C],
        _ => _down[key]
    };

    private static byte Group(byte key) => key switch
    {
        0xA0 or 0xA1 => 0x10,
        0xA2 or 0xA3 => 0x11,
        0xA4 or 0xA5 => 0x12,
        0x5C => 0x5B,
        _ => key
    };

    private sealed class Binding(HashSet<byte> keys)
    {
        public HashSet<byte> Keys { get; } = keys;
        public bool IsCancel => Keys.Contains(Escape);
        public bool Active { get; set; }
        public bool Blocked { get; set; }
    }

    private delegate nint HookProc(int code, nuint message, nint data);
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

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)] private static extern nint SetWindowsHookEx(int id, HookProc hook, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nuint message, nint data);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSRegisterSessionNotification(nint window, uint flags);
    [DllImport("wtsapi32.dll")] private static extern bool WTSUnRegisterSessionNotification(nint window);
    [DllImport("user32.dll", EntryPoint = "GetMessageW")] private static extern int GetMessage(out Message message, nint hwnd, uint min, uint max);
    [DllImport("user32.dll", EntryPoint = "PeekMessageW")] private static extern bool PeekMessage(out Message message, nint hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll", EntryPoint = "PostThreadMessageW")] private static extern bool PostThreadMessage(uint id, uint message, nuint wParam, nint lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}
