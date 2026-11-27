using System.Runtime.InteropServices;

namespace OpenTypeless.Desktop;

public enum TextDeliveryResult { Delivered, FocusChanged, ModifiersHeld, Rejected }

public sealed class TargetSnapshot
{
    private static readonly TimeSpan AutomationTimeout = TimeSpan.FromMilliseconds(900);
    private readonly FocusIdentity _focus;
    private readonly Task<AutomationFocus?> _automationFocus;

    private TargetSnapshot(FocusIdentity focus)
    {
        _focus = focus;
        ClipboardSequence = DesktopClipboard.Sequence;
        _automationFocus = SelectionAutomation.Run(() => IsCurrent() ? SelectionAutomation.GetFocus() : null);
    }

    public uint ClipboardSequence { get; }

    public static TargetSnapshot? Capture() => ReadFocus() is { } focus ? new(focus) : null;

    public bool IsCurrent() => ReadFocus() == _focus;

    public async Task<string?> ReadSelectionAsync(CancellationToken cancellationToken = default)
    {
        if (!IsCurrent()) return null;
        var focus = await WaitForAutomationAsync(_automationFocus, cancellationToken);
        if (focus is null || focus.IsPassword) return null;
        var selection = await WaitForAutomationAsync(SelectionAutomation.Run(() =>
            IsCurrent() ? SelectionAutomation.ReadSelection(focus) : null), cancellationToken);
        return IsCurrent() ? selection : null;
    }

    public async Task<TextDeliveryResult> DeliverAsync(string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsCurrent()) return TextDeliveryResult.FocusChanged;
        if (text.Length == 0 || text.Contains('\0')) return TextDeliveryResult.Rejected;

        var focus = await WaitForAutomationAsync(_automationFocus, cancellationToken);
        if (focus is null || focus.IsPassword) return TextDeliveryResult.Rejected;
        for (var attempt = 0; attempt < 20 && ModifiersDown(); attempt++)
            await Task.Delay(30, cancellationToken);
        if (ModifiersDown()) return TextDeliveryResult.ModifiersHeld;

        var current = await WaitForAutomationAsync(SelectionAutomation.Run(SelectionAutomation.GetFocus), cancellationToken);
        if (current is null || current.IsPassword) return TextDeliveryResult.Rejected;
        if (!focus.RuntimeId.AsSpan().SequenceEqual(current.RuntimeId)) return TextDeliveryResult.FocusChanged;

        // Windows processes the input batch without interspersing other keyboard input.
        var input = new Input[checked(text.Length * 2)];
        for (var index = 0; index < text.Length; index++)
        {
            input[index * 2] = UnicodeInput(text[index], false);
            input[index * 2 + 1] = UnicodeInput(text[index], true);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!IsCurrent()) return TextDeliveryResult.FocusChanged;
        if (ModifiersDown()) return TextDeliveryResult.ModifiersHeld;
        return SendInput((uint)input.Length, input, Marshal.SizeOf<Input>()) == input.Length
            ? TextDeliveryResult.Delivered
            : TextDeliveryResult.Rejected;
    }

    private static async Task<T?> WaitForAutomationAsync<T>(Task<T?> task, CancellationToken cancellationToken) where T : class
    {
        try { return await task.WaitAsync(AutomationTimeout, cancellationToken); }
        catch (TimeoutException) { return null; }
    }

    private static FocusIdentity? ReadFocus()
    {
        var window = GetForegroundWindow();
        if (window == 0) return null;
        var thread = GetWindowThreadProcessId(window, out var process);
        if (thread == 0 || process == (uint)Environment.ProcessId) return null;
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(thread, ref info) || info.Focus == 0 || (info.Flags & 0x1Eu) != 0) return null;
        return new(window, info.Focus, thread, process);
    }

    private static bool ModifiersDown() => Down(0x10) || Down(0x11) || Down(0x12) || Down(0x5B) || Down(0x5C);
    private static bool Down(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    private static Input UnicodeInput(char codeUnit, bool keyUp) => new()
    {
        Type = 1,
        Data = new InputData { Keyboard = new KeyboardInput { Scan = codeUnit, Flags = keyUp ? 0x0006u : 0x0004u } }
    };

    private readonly record struct FocusIdentity(nint Window, nint Control, uint Thread, uint Process);

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int CaretLeft, CaretTop, CaretRight, CaretBottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public InputData Data; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey, Scan;
        public uint Flags, Time;
        public nuint Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public nuint Extra;
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
}
