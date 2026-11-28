using System.Runtime.InteropServices;
using System.Text;
using OpenTypeless.Core;

namespace OpenTypeless.Desktop;

public enum TextDeliveryResult
{
    Delivered, DeliveredClipboardCleanupFailed, FocusChanged, ModifiersHeld, MultilineUnavailable, ClipboardUnavailable,
    Rejected, TargetNotEditable
}

public sealed class TargetSnapshot
{
    private static readonly TimeSpan AutomationTimeout = TimeSpan.FromMilliseconds(900);
    private readonly FocusIdentity _focus;
    private readonly Task<AutomationFocus?> _automationFocus;

    private TargetSnapshot(FocusIdentity focus)
    {
        _focus = focus;
        ClipboardSequence = DesktopClipboard.Sequence;
        _automationFocus = SelectionAutomation.Run(() => SelectionAutomation.CaptureFocus(IsCurrent));
    }

    public uint ClipboardSequence { get; }

    public static TargetSnapshot? Capture(nint expectedWindow = default, nint expectedControl = default)
    {
        var focus = ReadFocus();
        if (focus is not { } identity ||
            (expectedWindow != 0 && identity.Window != expectedWindow) ||
            (expectedControl != 0 && identity.Control != expectedControl)) return null;
        return new(identity);
    }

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

    public async Task<TextDeliveryResult> DeliverAsync(string text, TextDeliveryMode mode, ClipboardAfterPaste clipboard,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsCurrent()) return TextDeliveryResult.FocusChanged;
        if (text.Length == 0 || text.Contains('\0')) return TextDeliveryResult.Rejected;

        var focus = await WaitForAutomationAsync(_automationFocus, cancellationToken);
        if (focus is null || focus.IsPassword) return TextDeliveryResult.Rejected;
        for (var attempt = 0; attempt < 20 && ModifiersDown(); attempt++)
            await Task.Delay(30, cancellationToken);
        if (ModifiersDown()) return TextDeliveryResult.ModifiersHeld;

        var current = await WaitForAutomationAsync(SelectionAutomation.Run(SelectionAutomation.GetFocusForDelivery), cancellationToken);
        if (current is null || current.IsPassword) return TextDeliveryResult.Rejected;
        if (!focus.RuntimeId.AsSpan().SequenceEqual(current.RuntimeId)) return TextDeliveryResult.FocusChanged;
        if (!current.IsEditable) return TextDeliveryResult.TargetNotEditable;

        var multiline = text.AsSpan().IndexOfAny('\r', '\n') >= 0;
        if (mode == TextDeliveryMode.Clipboard)
            return await PasteAsync();

        if (multiline)
        {
            var validation = ValidateInputTarget();
            if (validation != TextDeliveryResult.Delivered) return validation;
            var replaced = ReplaceMultilineSelection(text);
            if (replaced.HasValue) return replaced.Value;
            return mode == TextDeliveryMode.Keystrokes ? TextDeliveryResult.MultilineUnavailable : await PasteAsync();
        }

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

        Task<TextDeliveryResult> PasteAsync() => ClipboardPaste.DispatchAsync(text, clipboard,
            token => ValidatePasteTargetAsync(current, token), SendPasteAsync, cancellationToken);
    }

    private TextDeliveryResult? ReplaceMultilineSelection(string text)
    {
        const uint ReplaceSelection = 0x00C2;
        const int Multiline = 0x0004;
        const int ReadOnly = 0x0800;
        var className = new StringBuilder(32);
        if (GetClassName(_focus.Control, className, className.Capacity) == 0 ||
            !SupportsMultilineReplacement(className.ToString())) return null;
        if ((GetWindowLong(_focus.Control, -16) & (Multiline | ReadOnly)) != Multiline)
            return TextDeliveryResult.Rejected;

        // A Unicode packet containing CR or LF can be discarded by an editor.
        // Replace the selection directly in supported controls without synthesizing Enter.
        var normalized = text.ReplaceLineEndings("\r\n");
        if (!IsCurrent()) return TextDeliveryResult.FocusChanged;
        return SendMessageTimeout(_focus.Control, ReplaceSelection, 1, normalized, 0x0002, 500, out _) != 0
            ? TextDeliveryResult.Delivered
            : TextDeliveryResult.Rejected;
    }

    private TextDeliveryResult ValidateInputTarget() => !IsCurrent() ? TextDeliveryResult.FocusChanged :
        ModifiersDown() ? TextDeliveryResult.ModifiersHeld : TextDeliveryResult.Delivered;

    private async Task<TextDeliveryResult> ValidatePasteTargetAsync(AutomationFocus expected, CancellationToken cancellationToken)
    {
        var validation = ValidateInputTarget();
        if (validation != TextDeliveryResult.Delivered) return validation;
        var actual = await WaitForAutomationAsync(SelectionAutomation.Run(SelectionAutomation.GetFocusForDelivery), cancellationToken);
        if (actual is null) return TextDeliveryResult.Rejected;
        if (!expected.RuntimeId.AsSpan().SequenceEqual(actual.RuntimeId)) return TextDeliveryResult.FocusChanged;
        return actual.IsEditable ? ValidateInputTarget() : TextDeliveryResult.TargetNotEditable;
    }

    private async Task<TextDeliveryResult> SendPasteAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var validation = ValidateInputTarget();
        if (validation != TextDeliveryResult.Delivered) return validation;
        const ushort leftControlScan = 0x1D;
        var pasteScan = (ushort)MapVirtualKeyEx(0x56, 0, GetKeyboardLayout(_focus.Thread));
        if (pasteScan == 0) return TextDeliveryResult.Rejected;
        Input[] input = [ScanInput(leftControlScan, false), ScanInput(pasteScan, false), ScanInput(pasteScan, true)];
        var sent = SendInput((uint)input.Length, input, Marshal.SizeOf<Input>());
        if (sent == 0) return TextDeliveryResult.Rejected;
        try
        {
            // Chromium can process the paste key through the input method asynchronously.
            if (sent == input.Length) await Task.Delay(80);
            return sent == input.Length ? TextDeliveryResult.Delivered : TextDeliveryResult.Rejected;
        }
        finally
        {
            Input[] release = sent == input.Length
                ? [ScanInput(leftControlScan, true)]
                : [ScanInput(pasteScan, true), ScanInput(leftControlScan, true)];
            SendInput((uint)release.Length, release, Marshal.SizeOf<Input>());
        }
    }

    private static bool SupportsMultilineReplacement(string className) =>
        className.Equals("Edit", StringComparison.OrdinalIgnoreCase) ||
        className.Equals("RichEdit20W", StringComparison.OrdinalIgnoreCase) ||
        className.Equals("RichEdit50W", StringComparison.OrdinalIgnoreCase);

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

    private static Input ScanInput(ushort scan, bool keyUp) => new()
    {
        Type = 1,
        Data = new InputData { Keyboard = new KeyboardInput { Scan = scan, Flags = keyUp ? 0x000Au : 0x0008u } }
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
    [DllImport("user32.dll")] private static extern nint GetKeyboardLayout(uint threadId);
    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyExW")] private static extern uint MapVirtualKeyEx(uint code, uint mapType, nint keyboardLayout);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder className, int capacity);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint SendMessageTimeout(nint hwnd, uint message, nuint wParam, string text, uint flags, uint timeout, out nuint result);
}
