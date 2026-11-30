using System.Diagnostics;
using System.Runtime.InteropServices;
using LocalTypeless.Core;
using Input = LocalTypeless.Desktop.NativeInput.Input;
using NativeInput = LocalTypeless.Desktop.NativeInput;

namespace LocalTypeless.InputHost;

internal sealed class InputHookEngine : IDisposable
{
    private const byte Escape = 0x1B;
    private const int ForwardedMouseTag = 0x4F545052;
    private const uint ReinstallMessage = 0x8001;
    private const uint PressExpiredMessage = 0x8002;

    private readonly nint _ownerWindow;
    private readonly Action<InputHostEvent> _emit;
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
    private readonly Timer _pressTimer;
    private bool _disposed;
    private bool _suspended;
    private uint _suspensionVersion;
    private PendingPress? _pendingPress;
    private int _holdThresholdMilliseconds = AppSettings.DefaultHoldThresholdMilliseconds;
    private long _editorInputRevision;

    public long EditorInputRevision => Interlocked.Read(ref _editorInputRevision);

    public InputHookEngine(nint ownerWindow, Action<InputHostEvent> emit)
    {
        _ownerWindow = ownerWindow;
        _emit = emit;
        _keyboardProc = HandleKeyboard;
        _mouseProc = HandleMouse;
        _pressTimer = new Timer(_ => PostThreadMessage(_threadId, PressExpiredMessage, 0, 0));
        var ready = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() => HookLoop(ready)) { IsBackground = true, Name = "LocalTypeless InputHost Hook" };
        _thread.Start();
        _threadId = ready.Task.GetAwaiter().GetResult();
    }

    public void ApplySync(InputHostCommand command)
    {
        lock (_gate)
        {
            if (_disposed) return;

            if (command.HoldThresholdMilliseconds is { } threshold)
                _holdThresholdMilliseconds = threshold;

            if (command.IsSuspended is { } suspended && _suspended != suspended)
            {
                _suspended = suspended;
                _suspensionVersion++;
                ClearPendingPress();
                foreach (var b in _bindings.Values)
                {
                    b.Active = false;
                    b.Blocked = b.Keys.All(IsDown);
                }
            }

            if (command.Bindings is { } bindings)
            {
                ClearPendingPress();
                _bindings.Clear();
                foreach (var dto in bindings)
                {
                    var keySet = dto.Keys.ToHashSet();
                    _bindings[dto.Id] = new Binding(keySet, dto.Mode);
                }
                UpdateObservedKeys();
                foreach (var b in _bindings.Values)
                    b.Blocked = b.Keys.All(IsDown);
            }

            if (command.CancelId is { } cancelId && command.CancelEnabled is { } cancelEnabled)
            {
                if (cancelEnabled)
                {
                    var keys = new HashSet<byte> { Escape };
                    if (_pendingPress?.Id == cancelId) ClearPendingPress();
                    _bindings[cancelId] = new Binding(keys, TriggerMode.Toggle);
                    UpdateObservedKeys();
                    _bindings[cancelId].Blocked = keys.All(IsDown);
                }
                else if (_bindings.Remove(cancelId))
                {
                    if (_pendingPress?.Id == cancelId) ClearPendingPress();
                    UpdateObservedKeys();
                }
            }
        }
    }

    public void RequestReinstall() => PostThreadMessage(_threadId, ReinstallMessage, 0, 0);

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            ClearPendingPress();
            _disposed = true;
            _pressTimer.Dispose();
            _bindings.Clear();
        }
        _stop.Set();
        PostThreadMessage(_threadId, 0x0012, 0, 0);
        _thread.Join(2000);
        _stop.Dispose();
    }

    private void UpdateObservedKeys()
    {
        for (var key = 1; key < 255; key++)
        {
            var observed = key is not (0x10 or 0x11 or 0x12) &&
                           _bindings.Values.Any(binding => binding.Matches((byte)key));
            if (observed && !_observed[key]) _down[key] = (GetAsyncKeyState(key) & 0x8000) != 0;
            else if (!observed) _down[key] = false;
            _observed[key] = observed;
        }
    }

    private void HookLoop(TaskCompletionSource<uint> ready)
    {
        PeekMessage(out _, 0, 0, 0, 0);
        var module = GetModuleHandle(null);
        ready.SetResult(GetCurrentThreadId());
        var unavailable = false;
        while (!_stop.IsSet)
        {
            var keyboard = SetWindowsHookEx(13, _keyboardProc, module, 0);
            var mouse = keyboard == 0 ? 0 : SetWindowsHookEx(14, _mouseProc, module, 0);
            try
            {
                if (mouse != 0)
                {
                    if (unavailable)
                    {
                        _emit(new InputHostEvent("availabilityChanged", Available: true));
                        unavailable = false;
                    }
                    int result;
                    Message message;
                    do
                    {
                        result = GetMessage(out message, 0, 0, 0);
                        if (result > 0 && message.Id == PressExpiredMessage) ResolvePressTimeout();
                    } while (result > 0 && message.Id != ReinstallMessage);
                    if (result == 0) return;
                    ResetInputs();
                    if (result > 0) continue;
                }
                if (!unavailable)
                {
                    _emit(new InputHostEvent("availabilityChanged", Available: false));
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
            ClearPendingPress();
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
        BumpEditorRevision();
        _emit(new InputHostEvent("inputReset"));
    }

    private void BumpEditorRevision()
    {
        var rev = Interlocked.Increment(ref _editorInputRevision);
        _emit(new InputHostEvent("editorInputRevision", Revision: rev));
    }

    private nint HandleKeyboard(int code, nuint message, nint data)
    {
        if (code == 0 && message is 0x0100 or 0x0101 or 0x0104 or 0x0105)
        {
            var key = Marshal.ReadInt32(data);
            var flags = Marshal.ReadInt32(data, 8);
            if (key is > 0 and < 255 && (flags & 0x10) == 0)
            {
                var scan = (ushort)Marshal.ReadInt32(data, 4);
                var physical = Hotkey.PhysicalKey((byte)key, scan, (flags & 1) != 0);
                var isDown = message is 0x0100 or 0x0104;
                var inputFlags = (uint)(flags & 1) | (isDown ? 0u : 2u);
                var input = scan == 0 || key == 0x13
                    ? NativeInput.Keyboard(physical, 0, inputFlags)
                    : NativeInput.Keyboard(0, scan, inputFlags | 8u);
                lock (_gate)
                    if (!_disposed && (CaptureButton(physical, isDown, _capturedKeyboard, "captureKeyboardEdge") ||
                        Process(physical, isDown, input))) return 1;
                if (isDown && physical is not (>= 0xA0 and <= 0xA5 or 0x5B or 0x5C))
                    BumpEditorRevision();
            }
        }

        return CallNextHookEx(0, code, message, data);
    }

    private nint HandleMouse(int code, nuint message, nint data)
    {
        if (code == 0 && message is (0x0201 or 0x0202 or 0x0204 or 0x0205) &&
            (Marshal.ReadInt32(data, 12) & 1) == 0)
            BumpEditorRevision();
        if (code == 0 && message is 0x0207 or 0x0208 or 0x020B or 0x020C)
        {
            var flags = Marshal.ReadInt32(data, 12);
            if ((flags & 1) != 0 && Marshal.ReadIntPtr(data, IntPtr.Size == 8 ? 24 : 20) == ForwardedMouseTag)
                return CallNextHookEx(0, code, message, data);
            byte key = message switch
            {
                0x0207 or 0x0208 => 4,
                _ => (Marshal.ReadInt32(data, 8) >> 16) == 1 ? (byte)5 : (byte)6
            };
            var isDown = message is 0x0207 or 0x020B;
            lock (_gate)
            {
                if (!_disposed && (CaptureButton(key, isDown, _capturedMouse, "captureMouseEdge") ||
                    (flags & 1) == 0 && Process(key, isDown, NativeInput.MouseButton(key, isDown)))) return 1;
            }
            if (isDown && (flags & 1) == 0) BumpEditorRevision();
        }

        return CallNextHookEx(0, code, message, data);
    }

    private bool CaptureButton(byte key, bool isDown, bool[] capturedButtons, string eventType)
    {
        var captured = capturedButtons[key];
        if (!isDown) capturedButtons[key] = false;
        var capturing = _suspended && _ownerWindow != 0 && GetForegroundWindow() == _ownerWindow;
        if (capturing && captured != isDown)
        {
            capturedButtons[key] = isDown;
            if (_observed[key]) _down[key] = isDown;
            _emit(new InputHostEvent(eventType, Key: key, Down: isDown));
        }
        else if (!isDown && captured && _observed[key]) _down[key] = false;
        return captured || capturing && isDown;
    }

    private bool Process(byte physical, bool isDown, Input input)
    {
        var consumed = _consumed[physical];
        if (!isDown) _consumed[physical] = false;
        var changed = _observed[physical] && _down[physical] != isDown;
        if (changed) _down[physical] = isDown;
        if (_suspended) return consumed;

        PendingPress? forward = null;
        if (_pendingPress is { } pending)
        {
            var complete = pending.Binding.Keys.All(IsDown);
            if (Stopwatch.GetElapsedTime(pending.Started) >= pending.Threshold)
            {
                if (pending.Binding.Mode == TriggerMode.Hold) ActivateHold(pending);
                else forward = EndPendingPress(pending, complete);
            }
            else if (!complete)
            {
                EndPendingPress(pending, blocked: false);
                if (pending.Binding.Mode == TriggerMode.Toggle && MatchesOriginalTarget(pending))
                    PostEdge(pending.Id, true);
                else forward = pending;
            }
            else if (isDown && !consumed && !pending.Binding.Matches(physical) &&
                     physical is not (>= 0xA0 and <= 0xA5 or 0x5B or 0x5C))
            {
                forward = EndPendingPress(pending, blocked: true);
            }
        }

        if (changed) consumed = MatchChord(physical, isDown, input, consumed);
        return forward is null ? consumed : ForwardWithCurrentInput(forward, physical, isDown, input, consumed);
    }

    private bool MatchChord(byte physical, bool isDown, Input input, bool consumed)
    {
        foreach (var (id, binding) in _bindings)
        {
            if (!binding.Matches(physical)) continue;
            var allDown = binding.Keys.All(IsDown);
            if (!allDown)
            {
                binding.Blocked = false;
                if (!binding.Active) continue;
                binding.Active = false;
                PostEdge(id, false);
            }
            else if (!binding.Active && !binding.Blocked && isDown)
            {
                if (consumed || binding.WaitsForPress && _pendingPress is not null)
                {
                    binding.Blocked = true;
                    continue;
                }
                binding.Active = true;
                _consumed[physical] = consumed = true;
                if (binding.WaitsForPress)
                {
                    var pending = new PendingPress(id, binding, physical, input, GetForegroundWindow(), NativeInput.TargetWindow(input), Stopwatch.GetTimestamp(),
                        TimeSpan.FromMilliseconds(_holdThresholdMilliseconds));
                    _pendingPress = pending;
                    _pressTimer.Change(_holdThresholdMilliseconds, Timeout.Infinite);
                    if (binding.Mode == TriggerMode.Hold)
                        _emit(new InputHostEvent("holdPreparing"));
                }
                else PostEdge(id, true);
            }
        }

        return consumed;
    }

    private void ResolvePressTimeout()
    {
        lock (_gate)
        {
            if (_pendingPress is not { } pending) return;
            var remaining = pending.Threshold - Stopwatch.GetElapsedTime(pending.Started);
            if (remaining > TimeSpan.Zero)
                _pressTimer.Change((int)Math.Ceiling(remaining.TotalMilliseconds), Timeout.Infinite);
            else if (pending.Binding.Mode == TriggerMode.Hold) ActivateHold(pending);
            else ReleasePendingPress();
        }
    }

    private void ActivateHold(PendingPress pending)
    {
        ClearPendingPress();
        if (!MatchesOriginalTarget(pending))
        {
            pending.Binding.Active = false;
            pending.Binding.Blocked = pending.Binding.Keys.All(IsDown);
            return;
        }
        PostEdge(pending.Id, true);
    }

    private void ClearPendingPress()
    {
        if (_pendingPress is null) return;
        _pendingPress = null;
        _pressTimer.Change(Timeout.Infinite, Timeout.Infinite);
    }

    private PendingPress EndPendingPress(PendingPress pending, bool blocked)
    {
        ClearPendingPress();
        pending.Binding.Active = false;
        pending.Binding.Blocked = blocked;
        return pending;
    }

    private void ReleasePendingPress()
    {
        if (_pendingPress is not { } pending) return;
        EndPendingPress(pending, pending.Binding.Keys.All(IsDown));
        if (MatchesOriginalTarget(pending) && NativeInput.Send(Forwarded(pending.Press)) == 1)
        {
            BumpEditorRevision();
            _consumed[pending.Physical] = false;
        }
    }

    private static bool MatchesOriginalTarget(PendingPress pending) =>
        pending.Foreground == GetForegroundWindow() && pending.Target == NativeInput.TargetWindow(pending.Press);

    private static Input Forwarded(Input input)
    {
        if (input.Type == 0) input.Data.Mouse.Extra = ForwardedMouseTag;
        return input;
    }

    private bool ForwardWithCurrentInput(PendingPress pending, byte physical, bool isDown, Input current, bool consumed)
    {
        if (!MatchesOriginalTarget(pending)) return consumed;
        var sameRelease = physical == pending.Physical && !isDown;
        var press = Forwarded(pending.Press);
        var sent = sameRelease || !consumed ? NativeInput.Send(press, Forwarded(current)) : NativeInput.Send(press);
        if (sent == 0) return consumed;
        BumpEditorRevision();
        _consumed[pending.Physical] = false;
        if (sameRelease && sent == 1) return false;
        return consumed || sent == 2;
    }

    private void PostEdge(int id, bool isDown) =>
        _emit(new InputHostEvent("edge", Id: id, Down: isDown, Timestamp: Stopwatch.GetTimestamp()));

    private bool IsDown(byte key) => key switch
    {
        0x10 => _down[0xA0] || _down[0xA1],
        0x11 => _down[0xA2] || _down[0xA3],
        0x12 => _down[0xA4] || _down[0xA5],
        0x5B => _down[0x5B] || _down[0x5C],
        _ => _down[key]
    };

    private sealed record PendingPress(int Id, Binding Binding, byte Physical, Input Press, nint Foreground, nint Target,
        long Started, TimeSpan Threshold);

    private sealed class Binding(HashSet<byte> keys, TriggerMode mode)
    {
        public HashSet<byte> Keys { get; } = keys;
        public TriggerMode Mode { get; } = mode;
        public bool IsCancel => Keys.Contains(Escape);
        public bool WaitsForPress => !IsCancel && Mode is TriggerMode.Hold or TriggerMode.Toggle;
        public bool Matches(byte physical) => Keys.Contains(physical) || Keys.Contains(Hotkey.ModifierGroup(physical));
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
    [DllImport("user32.dll", EntryPoint = "GetMessageW")] private static extern int GetMessage(out Message message, nint hwnd, uint min, uint max);
    [DllImport("user32.dll", EntryPoint = "PeekMessageW")] private static extern bool PeekMessage(out Message message, nint hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll", EntryPoint = "PostThreadMessageW")] private static extern bool PostThreadMessage(uint id, uint message, nuint wParam, nint lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}
