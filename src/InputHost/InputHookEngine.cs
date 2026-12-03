using System.Diagnostics;
using System.Runtime.InteropServices;
using LocalTypeless.Core;
using Input = LocalTypeless.Desktop.NativeInput.Input;
using NativeInput = LocalTypeless.Desktop.NativeInput;

namespace LocalTypeless.InputHost;

internal sealed class InputHookEngine : IDisposable
{
    private const byte Escape = 0x1B;
    private const int CancelBindingId = 2;
    private const int ForwardedMouseTag = 0x4F545052;
    private const uint ReinstallMessage = 0x8001;
    private const uint PressExpiredMessage = 0x8002;
    private const uint TapExpiredMessage = 0x8003;
    private const uint ReplayTapMessage = 0x8004;
    private static readonly TimeSpan DoubleTapWindow = TimeSpan.FromMilliseconds(400);

    private readonly nint _ownerWindow;
    private readonly Action<InputHostEvent> _emit;
    private readonly HookProc _keyboardProc;
    private readonly HookProc _mouseProc;
    private Dictionary<int, Binding> _bindings = [];
    private readonly bool[] _observed = new bool[256];
    private readonly bool[] _down = new bool[256];
    private readonly bool[] _consumed = new bool[256];
    private readonly bool[] _capturedMouse = new bool[7];
    private readonly bool[] _capturedKeyboard = new bool[256];
    private readonly Queue<(PendingPress Press, Input Release)> _tapReplays = new();
    private readonly object _gate = new();
    private readonly Thread _thread;
    private readonly uint _threadId;
    private readonly ManualResetEventSlim _stop = new();
    private readonly Timer _pressTimer;
    private readonly Timer _tapTimer;
    private bool _disposed;
    private bool _suspended;
    private PendingPress? _pendingPress;
    private PendingTap? _pendingTap;
    private ActiveRecording? _recording;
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
        _tapTimer = new Timer(_ => PostThreadMessage(_threadId, TapExpiredMessage, 0, 0));
        var ready = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() => HookLoop(ready)) { IsBackground = true, Name = "LocalTypeless InputHost Hook" };
        _thread.Start();
        _threadId = ready.Task.GetAwaiter().GetResult();
    }

    public void ApplyCommand(InputHostCommand command)
    {
        lock (_gate)
        {
            if (_disposed) return;
            switch (command.Type)
            {
                case "sync":
                    ApplySync(command);
                    break;
                case "recordingEnded":
                    if (_recording is { } recording && recording.Id == command.Id && recording.Started == command.Timestamp)
                        _recording = null;
                    break;
                case "reinstall":
                    PostThreadMessage(_threadId, ReinstallMessage, 0, 0);
                    break;
            }
        }
    }

    private void ApplySync(InputHostCommand command)
    {
        if (command.HoldThresholdMilliseconds is { } threshold)
            _holdThresholdMilliseconds = threshold;

        if (command.IsSuspended is { } suspended && _suspended != suspended)
        {
            _suspended = suspended;
            ClearPendingPress();
            DiscardPendingTap();
            if (_recording is { Stopping: false } recording) StopRecording(recording, cancel: true);
            foreach (var binding in _bindings.Values)
            {
                binding.Active = false;
                binding.Blocked = binding.Keys.All(IsDown);
            }
        }

        if (command.Bindings is { } bindings) UpdateBindings(bindings);

        if (command.CancelEnabled == true && !_bindings.ContainsKey(CancelBindingId))
        {
            var binding = new Binding([Escape], TriggerMode.Toggle);
            _bindings.Add(CancelBindingId, binding);
            UpdateObservedKeys();
            binding.Blocked = IsDown(Escape);
        }
        else if (command.CancelEnabled == false && _bindings.Remove(CancelBindingId))
            UpdateObservedKeys();
    }

    private void UpdateBindings(InputHostBindingDto[] configured)
    {
        var next = new Dictionary<int, Binding>(configured.Length + 1);
        var added = new List<Binding>();
        foreach (var dto in configured)
        {
            var keys = dto.Shortcut.MatchingKeys().ToHashSet();
            if (dto.Shortcut.UsesPrimaryMouseButtons || dto.Id <= 0 || dto.Id == CancelBindingId || next.ContainsKey(dto.Id) ||
                next.Values.Any(registered => Hotkey.ChordsOverlap(keys, registered.Keys)))
            {
                _emit(new InputHostEvent("bindingRejected", Id: dto.Id));
                continue;
            }

            if (_bindings.TryGetValue(dto.Id, out var previous) && previous.Mode == dto.Shortcut.Mode &&
                previous.CopyOnDoubleTap == dto.CopyOnDoubleTap && previous.Keys.SetEquals(keys))
            {
                next.Add(dto.Id, previous);
                continue;
            }
            var binding = new Binding(keys, dto.Shortcut.Mode, dto.CopyOnDoubleTap);
            next.Add(dto.Id, binding);
            added.Add(binding);
        }

        if (_bindings.TryGetValue(CancelBindingId, out var cancel)) next.Add(CancelBindingId, cancel);
        _bindings = next;
        if (_pendingPress is { } press && !IsRegistered(press.Id, press.Binding)) ClearPendingPress();
        if (_pendingTap is { } tap && !IsRegistered(tap.Press.Id, tap.Press.Binding)) DiscardPendingTap();
        if (_recording is { Stopping: false } recording && !IsRegistered(recording.Id, recording.Binding))
            StopRecording(recording, cancel: true);
        UpdateObservedKeys();
        foreach (var binding in added) binding.Blocked = binding.Keys.All(IsDown);
    }

    private bool IsRegistered(int id, Binding binding) => _bindings.TryGetValue(id, out var current) && current == binding;

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            ClearPendingPress();
            DiscardPendingTap();
            _disposed = true;
            _pressTimer.Dispose();
            _tapTimer.Dispose();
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
                        if (result > 0 && message.Id == TapExpiredMessage) ResolveTapTimeout();
                        if (result > 0 && message.Id == ReplayTapMessage) ReplayTap();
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
            ClearPendingPress();
            DiscardPendingTap();
            _recording = null;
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
                var input = KeyboardHookInput(physical, scan, flags, isDown);
                lock (_gate)
                    if (!_disposed && (CaptureButton(physical, isDown, _capturedKeyboard) ||
                        Process(physical, isDown, input))) return 1;
                if (isDown && !IsModifier(physical))
                    BumpEditorRevision();
            }
        }

        return CallNextHookEx(0, code, message, data);
    }

    private nint HandleMouse(int code, nuint message, nint data)
    {
        if (code == 0 && TryReadMouseHook(message, data, out var key, out var isDown, out var input))
        {
            var injected = (Marshal.ReadInt32(data, 12) & 1) != 0;
            if (injected && Marshal.ReadIntPtr(data, IntPtr.Size == 8 ? 24 : 20) == ForwardedMouseTag)
                return CallNextHookEx(0, code, message, data);
            lock (_gate)
            {
                if (!_disposed && (key >= 4 && CaptureButton(key, isDown, _capturedMouse) ||
                    !injected && Process(key, isDown, input))) return 1;
            }
            if (!injected && (key is 1 or 2 || key >= 4 && isDown)) BumpEditorRevision();
        }

        return CallNextHookEx(0, code, message, data);
    }

    private bool CaptureButton(byte key, bool isDown, bool[] capturedButtons)
    {
        var captured = capturedButtons[key];
        if (!isDown) capturedButtons[key] = false;
        var capturing = _suspended && _ownerWindow != 0 && GetForegroundWindow() == _ownerWindow;
        if (capturing && captured != isDown)
        {
            capturedButtons[key] = isDown;
            if (_observed[key]) _down[key] = isDown;
            _emit(new InputHostEvent("captureEdge", Key: key, Down: isDown));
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
                if (pending.Binding.Mode != TriggerMode.Toggle) ActivateHold(pending);
                else forward = EndPendingPress(pending, complete);
            }
            else if (!complete)
            {
                if (!FinishTap(pending)) forward = pending;
            }
            else if (isDown && !consumed && !pending.Binding.Matches(physical) &&
                     (pending.Binding.Mode == TriggerMode.Toggle || !IsModifier(physical)))
            {
                // Forward the withheld press before the input that uses it.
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
                HandleRecordingEdge(id, binding, false, Stopwatch.GetTimestamp());
            }
            else if (!binding.Active && !binding.Blocked && isDown)
            {
                var modifierChord = binding.Mode == TriggerMode.Toggle && binding.Keys.Count == 1 &&
                    IsModifier(physical) && IsAnotherModifierDown(physical);
                var recordingBlocksBinding = !binding.IsCancel && _recording is { } recording &&
                    (recording.Id != id || recording.Stopping);
                var waits = binding.WaitsForPress && (_recording is null || binding.Mode != TriggerMode.Hybrid);
                if (consumed || modifierChord || recordingBlocksBinding || waits && _pendingPress is not null)
                {
                    binding.Blocked = true;
                    continue;
                }
                binding.Active = true;
                _consumed[physical] = consumed = true;
                var started = Stopwatch.GetTimestamp();
                if (waits)
                {
                    var pending = new PendingPress(id, binding, physical, input, GetForegroundWindow(), TargetWindow(input), started,
                        TimeSpan.FromMilliseconds(_holdThresholdMilliseconds));
                    _pendingPress = pending;
                    _pressTimer.Change(_holdThresholdMilliseconds, Timeout.Infinite);
                    if (binding.Mode != TriggerMode.Toggle && _pendingTap?.Press.Binding.Mode is null or TriggerMode.Hold)
                        PostAction(InputHostAction.PrepareRecording, id, started);
                }
                else HandleRecordingEdge(id, binding, true, started);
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
            else if (pending.Binding.Mode != TriggerMode.Toggle) ActivateHold(pending);
            else ReleasePendingPress();
        }
    }

    private void ActivateHold(PendingPress pending)
    {
        if (!MatchesOriginalTarget(pending))
        {
            EndPendingPress(pending, pending.Binding.Keys.All(IsDown));
            return;
        }
        ClearPendingPress(confirmed: true);
        HandleRecordingEdge(pending.Id, pending.Binding, true, pending.Started, confirmedHold: true);
    }

    private void ClearPendingPress(bool confirmed = false)
    {
        if (_pendingPress is not { } pending) return;
        _pendingPress = null;
        _pressTimer.Change(Timeout.Infinite, Timeout.Infinite);
        if (!confirmed && pending.Binding.Mode != TriggerMode.Toggle)
            PostAction(InputHostAction.DiscardRecording, pending.Id, pending.Started);
    }

    private PendingPress EndPendingPress(PendingPress pending, bool blocked, bool confirmed = false)
    {
        ClearPendingPress(confirmed);
        pending.Binding.Active = false;
        pending.Binding.Blocked = blocked;
        return pending;
    }

    private void ReleasePendingPress()
    {
        if (_pendingPress is not { } pending) return;
        EndPendingPress(pending, pending.Binding.Keys.All(IsDown));
        if (CanForwardPress(pending) && NativeInput.Send(Forwarded(pending.Press)) == 1)
        {
            BumpEditorRevision();
            _consumed[pending.Physical] = false;
        }
    }

    private static bool MatchesOriginalTarget(PendingPress pending) =>
        pending.Foreground == GetForegroundWindow() && pending.Target == TargetWindow(pending.Press);

    private static bool CanForwardPress(PendingPress pending) =>
        IsModifierOrLockKey(pending.Physical) || MatchesOriginalTarget(pending);

    private static Input Forwarded(Input input)
    {
        if (input.Type == 0) input.Data.Mouse.Extra = ForwardedMouseTag;
        return input;
    }

    private bool ForwardWithCurrentInput(PendingPress pending, byte physical, bool isDown, Input current, bool consumed)
    {
        if (!CanForwardPress(pending)) return consumed;
        var sameRelease = physical == pending.Physical && !isDown;
        // Replay a completed tap after the hook has processed the physical release.
        if (sameRelease && PostThreadMessage(_threadId, ReplayTapMessage, 0, 0))
        {
            _tapReplays.Enqueue((pending, current));
            return true;
        }
        var press = Forwarded(pending.Press);
        var sent = sameRelease || !consumed ? NativeInput.Send(press, Forwarded(current)) : NativeInput.Send(press);
        if (sent == 0) return consumed;
        BumpEditorRevision();
        _consumed[pending.Physical] = false;
        if (sameRelease && sent == 1) return false;
        return consumed || sent == 2;
    }

    private void ReplayTap()
    {
        if (!_tapReplays.TryDequeue(out var tap) || !CanForwardPress(tap.Press)) return;
        var release = Forwarded(tap.Release);
        var sent = NativeInput.Send(Forwarded(tap.Press.Press), release);
        if (sent == 0) return;
        if (sent == 1) NativeInput.Send(release);
        BumpEditorRevision();
    }

    private bool FinishTap(PendingPress press)
    {
        var released = Stopwatch.GetTimestamp();
        var matchesTarget = MatchesOriginalTarget(press);
        var consumesTap = matchesTarget && press.Binding.Mode != TriggerMode.Hold;
        EndPendingPress(press, blocked: false, confirmed: consumesTap);
        if (matchesTarget && press.Binding.CopyOnDoubleTap && _recording is null) HandleTap(press, released);
        else if (consumesTap) HandleRecordingEdge(press.Id, press.Binding, true, press.Started, released: true);
        return consumesTap;
    }

    private void HandleTap(PendingPress press, long released)
    {
        if (_pendingTap is { } first)
        {
            if (first.Press.Id == press.Id && Stopwatch.GetElapsedTime(first.Released, released) <= DoubleTapWindow)
            {
                DiscardPendingTap();
                PostAction(InputHostAction.CopyLastTranscript, press.Id, press.Started);
                return;
            }
            ConfirmSingleTap();
        }

        if (_recording is not null)
        {
            if (press.Binding.Mode != TriggerMode.Hold)
                HandleRecordingEdge(press.Id, press.Binding, true, press.Started, released: true);
            return;
        }
        _pendingTap = new PendingTap(press, released);
        _tapTimer.Change(DoubleTapWindow, Timeout.InfiniteTimeSpan);
        if (press.Binding.Mode != TriggerMode.Hold)
            PostAction(InputHostAction.PrepareRecordingWithTarget, press.Id, press.Started);
    }

    private void ResolveTapTimeout()
    {
        lock (_gate)
        {
            if (_pendingTap is not { } tap) return;
            var remaining = DoubleTapWindow - Stopwatch.GetElapsedTime(tap.Released);
            if (remaining > TimeSpan.Zero)
            {
                _tapTimer.Change((int)Math.Ceiling(remaining.TotalMilliseconds), Timeout.Infinite);
                return;
            }
            ConfirmSingleTap();
            // A hybrid shortcut that is still pressed after the double-tap window stops the single-tap session.
            if (_recording is { Binding.Mode: TriggerMode.Hybrid, Stopping: false } recording &&
                _pendingPress is { } press && press.Id == recording.Id)
            {
                EndPendingPress(press, press.Binding.Keys.All(IsDown), confirmed: true);
                StopRecording(recording);
            }
        }
    }

    private void ConfirmSingleTap()
    {
        if (_pendingTap is not { } tap) return;
        _pendingTap = null;
        _tapTimer.Change(Timeout.Infinite, Timeout.Infinite);
        if (tap.Press.Binding.Mode != TriggerMode.Hold)
            StartRecording(tap.Press.Id, tap.Press.Binding, tap.Press.Started, confirmedHold: false, released: true);
    }

    private void DiscardPendingTap()
    {
        if (_pendingTap is not { } tap) return;
        _pendingTap = null;
        _tapTimer.Change(Timeout.Infinite, Timeout.Infinite);
        if (tap.Press.Binding.Mode != TriggerMode.Hold)
            PostAction(InputHostAction.DiscardRecording, tap.Press.Id, tap.Press.Started);
    }

    private void HandleRecordingEdge(int id, Binding binding, bool down, long timestamp, bool confirmedHold = false, bool released = false)
    {
        if (binding.IsCancel)
        {
            if (!down) return;
            DiscardPendingTap();
            if (_recording is { } active) StopRecording(active, cancel: true);
            else PostAction(InputHostAction.CancelRecording);
            return;
        }
        if (down) ConfirmSingleTap();
        if (_recording is { } recording)
        {
            if (!recording.Stopping && recording.Id == id &&
                recording.Gesture.ShouldFinish(down, Stopwatch.GetElapsedTime(recording.Started, timestamp)))
                StopRecording(recording);
            return;
        }
        if (down) StartRecording(id, binding, timestamp, confirmedHold, released);
    }

    private void StartRecording(int id, Binding binding, long timestamp, bool confirmedHold, bool released)
    {
        var mode = confirmedHold ? TriggerMode.Hold : binding.Mode;
        _recording = new ActiveRecording(id, binding, timestamp, new RecordingGesture(mode, _holdThresholdMilliseconds, released));
        PostAction(InputHostAction.StartRecording, id, timestamp);
    }

    private void StopRecording(ActiveRecording recording, bool cancel = false)
    {
        recording.Stopping = true;
        PostAction(cancel ? InputHostAction.CancelRecording : InputHostAction.StopRecording, recording.Id, recording.Started);
    }

    private void PostAction(InputHostAction action, int id = 0, long timestamp = 0) =>
        _emit(new InputHostEvent("recordingAction", Id: id, Timestamp: timestamp, Action: action));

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

    private sealed record PendingTap(PendingPress Press, long Released);

    private sealed record ActiveRecording(int Id, Binding Binding, long Started, RecordingGesture Gesture)
    {
        public bool Stopping { get; set; }
    }

    private sealed class Binding(HashSet<byte> keys, TriggerMode mode, bool copyOnDoubleTap = false)
    {
        public HashSet<byte> Keys { get; } = keys;
        public TriggerMode Mode { get; } = mode;
        public bool CopyOnDoubleTap { get; } = copyOnDoubleTap;
        public bool IsCancel => Keys.Contains(Escape);
        public bool WaitsForPress => !IsCancel && (Mode != TriggerMode.Hybrid || CopyOnDoubleTap);
        public bool Matches(byte physical) => Keys.Contains(physical) || Keys.Contains(Hotkey.ModifierGroup(physical));
        public bool Active { get; set; }
        public bool Blocked { get; set; }
    }

    private delegate nint HookProc(int code, nuint message, nint data);

    private static bool IsModifier(byte key) => key is >= 0xA0 and <= 0xA5 or 0x5B or 0x5C;

    private static bool IsModifierOrLockKey(byte key) => IsModifier(key) || key is 0x14 or 0x90 or 0x91;

    private bool IsAnotherModifierDown(byte physical)
    {
        ReadOnlySpan<byte> modifiers = [0x5B, 0x5C, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5];
        foreach (var key in modifiers)
            if (key != physical && (_down[key] || GetAsyncKeyState(key) < 0)) return true;
        return false;
    }

    private static Input KeyboardHookInput(byte key, ushort scan, int flags, bool down)
    {
        var inputFlags = (uint)(flags & 1) | (down ? 0u : 2u);
        return scan == 0 || key == 0x13
            ? NativeInput.Keyboard(key, 0, inputFlags)
            : NativeInput.Keyboard(0, scan, inputFlags | 8u);
    }

    private static bool TryReadMouseHook(nuint message, nint hookData, out byte key, out bool down, out Input input)
    {
        key = message switch
        {
            0x0201 or 0x0202 => 1,
            0x0204 or 0x0205 => 2,
            0x0207 or 0x0208 => 4,
            0x020B or 0x020C => (Marshal.ReadInt32(hookData, 8) >> 16) == 1 ? (byte)5 : (byte)6,
            _ => 0
        };
        down = message is 0x0201 or 0x0204 or 0x0207 or 0x020A or 0x020B or 0x020E;
        if (key == 0 && message is not (0x020A or 0x020E))
        {
            input = default;
            return false;
        }

        input = new()
        {
            Data = new()
            {
                Mouse = new()
                {
                    Data = key switch
                    {
                        0 => unchecked((uint)(Marshal.ReadInt32(hookData, 8) >> 16)),
                        5 or 6 => (uint)(key - 4),
                        _ => 0
                    },
                    Flags = message switch
                    {
                        0x0201 => 0x0002,
                        0x0202 => 0x0004,
                        0x0204 => 0x0008,
                        0x0205 => 0x0010,
                        0x0207 => 0x0020,
                        0x0208 => 0x0040,
                        0x020B => 0x0080,
                        0x020C => 0x0100,
                        0x020A => 0x0800,
                        _ => 0x1000
                    }
                }
            }
        };
        return true;
    }

    private static nint TargetWindow(Input input)
    {
        if (input.Type == 1)
            return NativeInput.TryReadGuiThread(0, out var state) ? state.Focus : 0;
        return GetCursorPos(out var point) ? WindowFromPoint(point) : 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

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
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll", EntryPoint = "GetMessageW")] private static extern int GetMessage(out Message message, nint hwnd, uint min, uint max);
    [DllImport("user32.dll", EntryPoint = "PeekMessageW")] private static extern bool PeekMessage(out Message message, nint hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll", EntryPoint = "PostThreadMessageW")] private static extern bool PostThreadMessage(uint id, uint message, nuint wParam, nint lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}
