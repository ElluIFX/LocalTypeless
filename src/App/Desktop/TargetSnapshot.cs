using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using LocalTypeless.Core;
using Input = LocalTypeless.Desktop.NativeInput.Input;

namespace LocalTypeless.Desktop;

public enum TextDeliveryResult
{
    Delivered, DeliveredClipboardCleanupFailed, FocusChanged, ModifiersHeld, MultilineUnavailable, ClipboardUnavailable,
    Rejected, TargetNotEditable, TargetUnavailable, InputRejected, DeliveryUnconfirmed, SelectionUnavailable,
    InputChanged, AccessibilityFocusChanged
}

public sealed class TargetSnapshot
{
    private const int ReadOnlyStyle = 0x0800;
    private const int PasswordStyle = 0x0020;
    private const uint GetSelectionMessage = 0x00B0;
    private const uint GetTextMessage = 0x000D;
    private const uint NativeTextLimit = 65_536;
    private const uint ReadMessageTimeout = 250;
    private const string ChromiumRendererClass = "Chrome_RenderWidgetHostHWND";
    private static readonly TimeSpan AutomationTimeout = TimeSpan.FromMilliseconds(900);
    private readonly FocusIdentity _focus;
    private readonly Task<AutomationFocus?> _automationFocus;
    private readonly NativeHotkeys? _hotkeys;
    private readonly long _initialInputRevision;
    private readonly string _controlClass;
    private readonly bool _standardEdit;
    private readonly bool _browserEditor;
    private AutomationFocus? _editorFocus;

    private TargetSnapshot(FocusIdentity focus, NativeHotkeys? hotkeys)
    {
        _focus = focus;
        _hotkeys = hotkeys;
        _initialInputRevision = hotkeys?.EditorInputRevision ?? 0;
        _controlClass = WindowClass(focus.Control);
        _standardEdit = _controlClass.Equals("Edit", StringComparison.OrdinalIgnoreCase);
        _browserEditor = _controlClass.Equals(ChromiumRendererClass, StringComparison.OrdinalIgnoreCase) || IsChromiumWindow(focus.Window);
        ClipboardSequence = DesktopClipboard.Sequence;
        _automationFocus = SelectionAutomation.Run(() => SelectionAutomation.CaptureFocus(IsCurrent));
    }

    public uint ClipboardSequence { get; }

    public static TargetSnapshot? Capture(nint expectedWindow = default, nint expectedControl = default)
        => Capture(null, expectedWindow, expectedControl);

    internal static TargetSnapshot? Capture(NativeHotkeys hotkeys) => Capture(hotkeys, 0, 0);

    private static TargetSnapshot? Capture(NativeHotkeys? hotkeys, nint expectedWindow, nint expectedControl)
    {
        var focus = ReadFocus();
        if (focus is not { } identity ||
            (expectedWindow != 0 && identity.Window != expectedWindow) ||
            (expectedControl != 0 && identity.Control != expectedControl)) return null;
        if (identity.Control == 0 && (hotkeys is null || !IsChromiumWindow(identity.Window))) return null;
        return new(identity, hotkeys);
    }

    public bool IsCurrent()
    {
        if (ReadFocus() is not { InputBlocked: false } current) return false;
        if (current.Control != 0 && current == _focus) return true;

        // A hosted editor can recreate its renderer HWND while accessibility initializes.
        return CanRecoverHostedFocus && current.Window == _focus.Window && current.Thread == _focus.Thread &&
            current.Process == _focus.Process &&
            (_focus.Control == 0 || _focus.Control == _focus.Window || _controlClass.Equals(ChromiumRendererClass, StringComparison.OrdinalIgnoreCase)) &&
            (current.Control == 0 || current.Control == current.Window ||
                WindowClass(current.Control).Equals(ChromiumRendererClass, StringComparison.OrdinalIgnoreCase));
    }

    private bool CanRecoverHostedFocus => _browserEditor && _hotkeys?.EditorInputRevision == _initialInputRevision;

    private async Task<AutomationFocus?> GetEditorFocusAsync(CancellationToken cancellationToken)
    {
        if (_editorFocus is { } editor) return editor;
        var focus = await WaitForAutomationAsync(_automationFocus, cancellationToken);
        if (CanRecoverHostedFocus && IsCurrent() && (focus is null || focus.UsesMonacoInput))
        {
            var current = await WaitForAutomationAsync(SelectionAutomation.Run(SelectionAutomation.GetFocusForDelivery), cancellationToken);
            if (CanRecoverHostedFocus && IsCurrent() && current is { IsTextControl: true } && current.Process == _focus.Process &&
                (_focus.Control != 0 || current.UsesMonacoInput))
                focus = current;
        }
        if (_focus.Control == 0 && (focus is not { UsesMonacoInput: true } || focus.Process != _focus.Process)) return null;
        return _editorFocus = focus;
    }

    internal async Task<SelectionRead> ReadSelectionAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsCurrent()) return new(SelectionReadStatus.FocusChanged);
        SelectionRead? selection = null;
        if (_standardEdit)
        {
            selection = await Task.Run(ReadNativeSelection, cancellationToken);
            if (!SelectionNeedsFallback(selection.Status)) return selection;
        }

        var focus = await GetEditorFocusAsync(cancellationToken);
        if (!IsCurrent()) return new(SelectionReadStatus.FocusChanged);
        if (focus?.IsPassword == true) return new(SelectionReadStatus.Protected);
        if (focus is not null)
        {
            try
            {
                selection = await SelectionAutomation.Run(() => SelectionAutomation.ReadSelection(focus))
                    .WaitAsync(AutomationTimeout, cancellationToken) ?? new(SelectionReadStatus.ProviderUnavailable);
            }
            catch (TimeoutException) { selection = new(SelectionReadStatus.TimedOut); }
            if (!IsCurrent()) return new(SelectionReadStatus.FocusChanged);
        }

        selection ??= new(SelectionReadStatus.TargetUnavailable);
        if (!SelectionNeedsFallback(selection.Status) && (selection.Status != SelectionReadStatus.Empty || focus?.UsesMonacoInput != true))
            return selection;
        if (focus is not { IsTextControl: true } && !SupportsNativeEdit(_controlClass)) return selection;
        return await ReadSelectionFromClipboardAsync(focus, cancellationToken) ??
            (focus?.UsesMonacoInput == true && selection.Status != SelectionReadStatus.Empty
                ? new(SelectionReadStatus.ClipboardUnavailable) : selection);
    }

    private static bool SelectionNeedsFallback(SelectionReadStatus status) =>
        status is SelectionReadStatus.Unsupported or SelectionReadStatus.ProviderUnavailable or SelectionReadStatus.TimedOut
            or SelectionReadStatus.TargetUnavailable;

    private async Task<SelectionRead?> ReadSelectionFromClipboardAsync(AutomationFocus? focus, CancellationToken cancellationToken)
    {
        if (_hotkeys is not { } hotkeys || !await WaitForReleaseModifiersAsync(cancellationToken))
            return new(SelectionReadStatus.ClipboardUnavailable);
        var editorProcess = focus?.Process ?? 0;
        if (editorProcess == 0 && _focus.Control != 0) GetWindowThreadProcessId(_focus.Control, out editorProcess);
        long? confirmedRevision = null;
        var copied = await ClipboardPaste.ReadEditorSelectionAsync(_focus.Process, editorProcess, focus?.UsesMonacoInput == true,
            hotkeys, async token =>
            {
                var target = await VerifyTargetAsync(focus, null, token, allowCapturedTarget: true, copying: true);
                confirmedRevision = target.InputRevision;
                return target.Result;
            }, () => SendCopy(confirmedRevision), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsCurrent()) return new(SelectionReadStatus.FocusChanged);
        if (copied?.ClipboardInputRevision is { } revision && hotkeys.EditorInputRevision != revision)
            return new(SelectionReadStatus.InputChanged);
        return copied;
    }

    private SelectionRead ReadNativeSelection()
    {
        if (!IsCurrent()) return new(SelectionReadStatus.FocusChanged);
        if ((GetWindowLong(_focus.Control, -16) & PasswordStyle) != 0) return new(SelectionReadStatus.Protected);
        if (SendSelectionQuery(_focus.Control, GetSelectionMessage, out var start, out var end, 0x0002, ReadMessageTimeout, out _) == 0)
            return new(SelectionReadStatus.ProviderUnavailable);
        if (!IsCurrent()) return new(SelectionReadStatus.FocusChanged);
        if (start == end) return new(SelectionReadStatus.Empty);
        if (end < start) return new(SelectionReadStatus.ProviderUnavailable);
        if (end - start > SelectionAutomation.SelectionLimit) return new(SelectionReadStatus.TooLarge);
        if (end > NativeTextLimit) return new(SelectionReadStatus.Unsupported);

        var buffer = new StringBuilder((int)end + 1);
        if (SendTextQuery(_focus.Control, GetTextMessage, (nuint)buffer.Capacity, buffer, 0x0002, ReadMessageTimeout, out var length) == 0 ||
            length < end || buffer.Length < end ||
            SendSelectionQuery(_focus.Control, GetSelectionMessage, out var currentStart, out var currentEnd, 0x0002, ReadMessageTimeout, out _) == 0)
            return new(SelectionReadStatus.ProviderUnavailable);
        if (!IsCurrent() || start != currentStart || end != currentEnd) return new(SelectionReadStatus.FocusChanged);
        return new(SelectionReadStatus.Selected, buffer.ToString((int)start, (int)(end - start))) { NativeRange = (start, end) };
    }

    public Task<TextDeliveryResult> DeliverAsync(string text, TextDeliveryMode mode, ClipboardAfterPaste clipboard,
        CancellationToken cancellationToken = default) => DeliverAsync(text, mode, clipboard, PasteShortcut.ShiftInsert, cancellationToken, null);

    internal async Task<TextDeliveryResult> DeliverAsync(string text, TextDeliveryMode mode, ClipboardAfterPaste clipboard,
        PasteShortcut pasteShortcut, CancellationToken cancellationToken, SelectionRead? expectedSelection)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (mode == TextDeliveryMode.ForcedKeystrokes)
            return await SendForcedKeystrokesAsync(text, clipboard, pasteShortcut, cancellationToken);
        if (!IsCurrent()) return TextDeliveryResult.FocusChanged;
        if (text.Length == 0 || text.Contains('\0')) return TextDeliveryResult.Rejected;
        if (expectedSelection?.Status == SelectionReadStatus.FocusChanged) return TextDeliveryResult.FocusChanged;
        if (expectedSelection?.Status == SelectionReadStatus.AccessibilityFocusChanged) return TextDeliveryResult.AccessibilityFocusChanged;
        if (expectedSelection?.Status == SelectionReadStatus.InputChanged) return TextDeliveryResult.InputChanged;
        if (expectedSelection?.Status == SelectionReadStatus.Protected) return TextDeliveryResult.TargetNotEditable;
        if (expectedSelection?.Status == SelectionReadStatus.ClipboardUnavailable) return TextDeliveryResult.SelectionUnavailable;
        if (expectedSelection?.Status is SelectionReadStatus.TooLarge or SelectionReadStatus.MultipleRanges)
            return TextDeliveryResult.TargetUnavailable;

        var native = SupportsNativeEdit(_controlClass);
        var focus = _standardEdit && expectedSelection?.AutomationRanges is null
            ? null : await GetEditorFocusAsync(cancellationToken);
        if (!native && focus is null) return IsCurrent() ? TextDeliveryResult.TargetUnavailable : TextDeliveryResult.FocusChanged;
        if (focus?.IsPassword == true) return TextDeliveryResult.TargetNotEditable;
        if (!await WaitForReleaseModifiersAsync(cancellationToken)) return TextDeliveryResult.ModifiersHeld;

        var target = await VerifyTargetAsync(focus, expectedSelection, cancellationToken);
        if (target.Result == TextDeliveryResult.TargetUnavailable) return await PasteAsync();
        if (target.Result != TextDeliveryResult.Delivered) return target.Result;
        var clipboardInputRevision = expectedSelection?.ClipboardInputRevision;

        text = text.ReplaceLineEndings("\n");
        var multiline = text.Contains('\n');
        if (mode == TextDeliveryMode.Clipboard)
            return await PasteAsync();

        if (native)
        {
            var replaced = ReplaceSelection(text, multiline);
            return replaced == TextDeliveryResult.InputRejected ||
                replaced == TextDeliveryResult.MultilineUnavailable && mode == TextDeliveryMode.Automatic
                ? await PasteAsync() : replaced;
        }
        if (multiline)
        {
            return await PasteAsync();
        }

        if (mode == TextDeliveryMode.Automatic && (_browserEditor || target.Input == TextEntrySupport.TextEditor || text.Length > 24))
        {
            var paste = await PasteAsync();
            if (paste is not (TextDeliveryResult.ClipboardUnavailable or TextDeliveryResult.InputRejected)) return paste;
            target = await VerifyTargetAsync(focus, expectedSelection, cancellationToken);
            return target.Result == TextDeliveryResult.Delivered
                ? await SendUnicodeAsync(text, cancellationToken, () => ValidateInputTarget(clipboardInputRevision)) : target.Result;
        }

        var typed = await SendUnicodeAsync(text, cancellationToken, () => ValidateInputTarget(clipboardInputRevision));
        return typed == TextDeliveryResult.InputRejected ? await PasteAsync() : typed;

        async Task<TextDeliveryResult> PasteAsync()
        {
            var result = await DispatchPasteAsync();
            if (result != TextDeliveryResult.TargetUnavailable ||
                expectedSelection is not { Status: SelectionReadStatus.Selected, ClipboardInputRevision: null } selection ||
                CapturedTargetRevision(focus, null, copying: true) is not { } revision)
                return result;

            // The accessibility provider can become unavailable after recognition. Confirm the
            // selected text through the focused editor before staging the result for paste.
            var copied = await ReadSelectionFromClipboardAsync(focus, cancellationToken);
            if (copied is not { Status: SelectionReadStatus.Selected } || copied.ClipboardInputRevision != revision ||
                copied.Text?.ReplaceLineEndings("\n") != selection.Text?.ReplaceLineEndings("\n"))
                return TextDeliveryResult.SelectionUnavailable;
            expectedSelection = copied;
            return await DispatchPasteAsync();
        }

        Task<TextDeliveryResult> DispatchPasteAsync()
        {
            var pasteRevision = expectedSelection?.ClipboardInputRevision;
            return ClipboardPaste.DispatchAsync(text, clipboard, async token =>
            {
                var confirmed = await VerifyTargetAsync(focus, expectedSelection, token, allowCapturedTarget: true);
                pasteRevision = confirmed.InputRevision ?? pasteRevision;
                return confirmed.Result;
            }, token => SendPasteAsync(pasteShortcut, _focus.Thread, () => ValidateInputTarget(pasteRevision), token),
                cancellationToken);
        }
    }

    internal static async Task<TextDeliveryResult> SendForcedKeystrokesAsync(string text, ClipboardAfterPaste clipboard,
        PasteShortcut pasteShortcut, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (text.Length == 0 || text.Contains('\0')) return TextDeliveryResult.Rejected;
        text = text.ReplaceLineEndings("\n");
        if (!text.Contains('\n')) return await SendUnicodeAsync(text, cancellationToken);

        var window = GetForegroundWindow();
        var thread = GetWindowThreadProcessId(window, out _);
        if (thread == 0) return TextDeliveryResult.TargetUnavailable;
        if (!await WaitForReleaseModifiersAsync(cancellationToken)) return TextDeliveryResult.ModifiersHeld;

        // Paste the line breaks as text. Packet characters are filtered as control input by some editors.
        return await ClipboardPaste.DispatchAsync(text, clipboard, _ => Task.FromResult(ValidateForeground()),
            token => SendPasteAsync(pasteShortcut, thread, ValidateForeground, token), cancellationToken);

        TextDeliveryResult ValidateForeground() => GetForegroundWindow() != window
            ? TextDeliveryResult.FocusChanged : ModifiersDown() ? TextDeliveryResult.ModifiersHeld : TextDeliveryResult.Delivered;
    }

    private static async Task<TextDeliveryResult> SendUnicodeAsync(string text, CancellationToken cancellationToken,
        Func<TextDeliveryResult>? validateTarget = null)
    {
        // Send in small paced batches so target message queues and IME/Electron editors do not drop characters.
        const int maxBatchChars = 8;
        const int batchDelayMilliseconds = 14;
        var buffer = ArrayPool<Input>.Shared.Rent((maxBatchChars + 1) * 2);
        try
        {
            var offset = 0;
            while (offset < text.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (validateTarget?.Invoke() is { } validation && validation != TextDeliveryResult.Delivered) return validation;

                var chunkLength = Math.Min(maxBatchChars, text.Length - offset);
                if (offset + chunkLength < text.Length && char.IsHighSurrogate(text[offset + chunkLength - 1]))
                    chunkLength++;

                var count = chunkLength * 2;
                for (var index = 0; index < chunkLength; index++)
                {
                    var ch = text[offset + index];
                    buffer[index * 2] = UnicodeInput(ch, false);
                    buffer[index * 2 + 1] = UnicodeInput(ch, true);
                }

                var result = ClassifyInputCount(NativeInput.Send(buffer, count), count);
                if (result != TextDeliveryResult.Delivered) return result;
                offset += chunkLength;
                if (offset < text.Length)
                    await Task.Delay(batchDelayMilliseconds, cancellationToken);
            }
            return TextDeliveryResult.Delivered;
        }
        finally { ArrayPool<Input>.Shared.Return(buffer, clearArray: true); }
    }

    private TextDeliveryResult ReplaceSelection(string text, bool multiline)
    {
        const uint ReplaceSelection = 0x00C2;
        const int Multiline = 0x0004;
        var style = GetWindowLong(_focus.Control, -16);
        if ((style & (ReadOnlyStyle | PasswordStyle)) != 0) return TextDeliveryResult.TargetNotEditable;
        if (multiline && (style & Multiline) == 0) return TextDeliveryResult.MultilineUnavailable;

        // Replace the selection in one edit operation and preserve the control's undo stack.
        var normalized = multiline ? text.ReplaceLineEndings("\r\n") : text;
        var validation = ValidateInputTarget();
        if (validation != TextDeliveryResult.Delivered) return validation;
        if (SendMessageTimeout(_focus.Control, ReplaceSelection, 1, normalized, 0x0002, 500, out _) != 0)
            return TextDeliveryResult.Delivered;
        const int AccessDenied = 5;
        return Marshal.GetLastPInvokeError() == AccessDenied ? TextDeliveryResult.InputRejected : TextDeliveryResult.DeliveryUnconfirmed;
    }

    private TextDeliveryResult ValidateInputTarget(long? clipboardInputRevision = null)
    {
        if (!IsCurrent()) return TextDeliveryResult.FocusChanged;
        if (clipboardInputRevision is { } revision && _hotkeys?.EditorInputRevision != revision)
            return TextDeliveryResult.InputChanged;
        return ModifiersDown() ? TextDeliveryResult.ModifiersHeld : TextDeliveryResult.Delivered;
    }

    private async Task<TargetValidation> VerifyTargetAsync(
        AutomationFocus? expected, SelectionRead? expectedSelection, CancellationToken cancellationToken,
        bool allowCapturedTarget = false, bool copying = false)
    {
        var clipboardInputRevision = expectedSelection?.ClipboardInputRevision;
        var validation = ValidateInputTarget(clipboardInputRevision);
        if (validation != TextDeliveryResult.Delivered) return new(validation);
        var checkSelection = clipboardInputRevision is null &&
            expectedSelection is { Status: SelectionReadStatus.Selected or SelectionReadStatus.Empty };
        TargetValidation? actual;
        if (expected is null)
        {
            if (!SupportsNativeEdit(_controlClass)) return new(TextDeliveryResult.TargetUnavailable);
            if ((GetWindowLong(_focus.Control, -16) & (copying ? PasswordStyle : ReadOnlyStyle | PasswordStyle)) != 0)
                return new(TextDeliveryResult.TargetNotEditable);
            var result = !checkSelection ? TextDeliveryResult.Delivered
                : _standardEdit ? CompareSelection(expectedSelection!, await Task.Run(ReadNativeSelection, cancellationToken))
                : TextDeliveryResult.TargetUnavailable;
            actual = new(result, TextEntrySupport.Writable);
        }
        else
        {
            actual = await WaitForAutomationAsync(SelectionAutomation.Run(() =>
            {
                var focus = SelectionAutomation.GetFocusForDelivery();
                if (focus is null) return new TargetValidation(TextDeliveryResult.TargetUnavailable);
                if (!expected.RuntimeId.AsSpan().SequenceEqual(focus.RuntimeId))
                    return new(TextDeliveryResult.AccessibilityFocusChanged);
                if (focus.IsPassword || !copying && focus.Input == TextEntrySupport.ReadOnly)
                    return new(TextDeliveryResult.TargetNotEditable);
                if (copying ? !focus.IsTextControl : focus.Input == TextEntrySupport.Unknown)
                    return new(TextDeliveryResult.TargetUnavailable);
                var result = checkSelection ? CompareSelection(expectedSelection!, SelectionAutomation.ReadSelection(expected))
                    : TextDeliveryResult.Delivered;
                return new(result, focus.Input);
            }), cancellationToken);
        }
        validation = ValidateInputTarget(clipboardInputRevision);
        if (validation != TextDeliveryResult.Delivered) return new(validation);
        actual ??= new(TextDeliveryResult.TargetUnavailable);
        if (allowCapturedTarget && actual.Result == TextDeliveryResult.TargetUnavailable &&
            CapturedTargetRevision(expected, expectedSelection, copying) is { } revision)
            return new(TextDeliveryResult.Delivered, expected?.Input ?? TextEntrySupport.Writable, revision);
        return actual;
    }

    private long? CapturedTargetRevision(AutomationFocus? focus, SelectionRead? selection, bool copying)
    {
        var revision = selection?.ClipboardInputRevision ?? _initialInputRevision;
        if (_hotkeys is null || ValidateInputTarget(revision) != TextDeliveryResult.Delivered) return null;
        if (!copying && selection is { ClipboardInputRevision: null } && selection.Status != SelectionReadStatus.Empty) return null;

        if (SupportsNativeEdit(_controlClass))
        {
            var prohibited = copying ? PasswordStyle : ReadOnlyStyle | PasswordStyle;
            return (GetWindowLong(_focus.Control, -16) & prohibited) == 0 ? revision : null;
        }
        if (focus is not { IsPassword: false, IsTextControl: true } || focus.Process != _focus.Process) return null;
        return copying || focus.Input is TextEntrySupport.Writable or TextEntrySupport.TextEditor ? revision : null;
    }

    private static TextDeliveryResult CompareSelection(SelectionRead expected, SelectionRead current) =>
        SelectionNeedsFallback(current.Status) ? TextDeliveryResult.TargetUnavailable :
        expected.Matches(current) ? TextDeliveryResult.Delivered : TextDeliveryResult.FocusChanged;

    private bool SendCopy(long? confirmedRevision)
    {
        if (ValidateInputTarget(confirmedRevision) != TextDeliveryResult.Delivered) return false;
        const ushort control = 0x1D;
        var copy = (ushort)MapVirtualKeyEx(0x43, 0, GetKeyboardLayout(_focus.Thread));
        if (copy == 0) return false;
        var sent = NativeInput.Send(ScanInput(control, false), ScanInput(copy, false),
            ScanInput(copy, true), ScanInput(control, true));
        if (sent is > 0 and < 4) NativeInput.Send(ScanInput(copy, true), ScanInput(control, true));
        return sent >= 2;
    }

    private static async Task<TextDeliveryResult> SendPasteAsync(PasteShortcut shortcut, uint targetThread,
        Func<TextDeliveryResult> validateTarget, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var validation = validateTarget();
        if (validation != TextDeliveryResult.Delivered) return validation;
        var shiftInsert = shortcut != PasteShortcut.CtrlV;
        var modifierScan = shiftInsert ? (ushort)0x2A : (ushort)0x1D;
        var pasteScan = shiftInsert ? (ushort)0x52 : (ushort)MapVirtualKeyEx(0x56, 0, GetKeyboardLayout(targetThread));
        if (pasteScan == 0) return TextDeliveryResult.InputRejected;
        var pasteUp = ScanInput(pasteScan, true, extended: shiftInsert);
        var modifierUp = ScanInput(modifierScan, true);
        Input[] input = [ScanInput(modifierScan, false), ScanInput(pasteScan, false, extended: shiftInsert), pasteUp];
        var sent = NativeInput.Send(input);
        if (sent == 0) return TextDeliveryResult.InputRejected;
        try
        {
            // Chromium can process the paste key through the input method asynchronously.
            if (sent >= 2) await Task.Delay(80);
            return ClassifyInputCount(sent, input.Length);
        }
        finally
        {
            if (sent == input.Length) NativeInput.Send(modifierUp);
            else NativeInput.Send(pasteUp, modifierUp);
        }
    }

    private static TextDeliveryResult ClassifyInputCount(uint sent, int count) => sent == count
        ? TextDeliveryResult.Delivered
        : sent == 0 ? TextDeliveryResult.InputRejected : TextDeliveryResult.DeliveryUnconfirmed;

    private static string WindowClass(nint window)
    {
        var name = new StringBuilder(96);
        return GetClassName(window, name, name.Capacity) == 0 ? "" : name.ToString();
    }

    private static bool IsChromiumWindow(nint window) =>
        WindowClass(window).StartsWith("Chrome_WidgetWin_", StringComparison.OrdinalIgnoreCase);

    private static bool SupportsNativeEdit(string className) =>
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
        var hasThreadInfo = NativeInput.TryReadGuiThread(thread, out var info);
        var inputBlocked = hasThreadInfo && (info.Flags & 0x1Eu) != 0;
        var control = hasThreadInfo && !inputBlocked ? info.Focus : 0;
        return new(window, control, thread, process, inputBlocked);
    }

    private static bool ModifiersDown() => Down(0x10) || Down(0x11) || Down(0x12) || Down(0x5B) || Down(0x5C);
    private static async Task<bool> WaitForReleaseModifiersAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 20 && ModifiersDown(); attempt++)
            await Task.Delay(30, cancellationToken);
        return !ModifiersDown();
    }

    private static bool Down(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    private static Input UnicodeInput(char codeUnit, bool keyUp) => NativeInput.Keyboard(0, codeUnit, keyUp ? 0x0006u : 0x0004u);

    private static Input ScanInput(ushort scan, bool keyUp, bool extended = false) =>
        NativeInput.Keyboard(0, scan, 0x0008u | (keyUp ? 0x0002u : 0u) | (extended ? 0x0001u : 0u));

    private readonly record struct FocusIdentity(nint Window, nint Control, uint Thread, uint Process, bool InputBlocked);

    private sealed record TargetValidation(TextDeliveryResult Result, TextEntrySupport Input = default, long? InputRevision = null);

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern nint GetKeyboardLayout(uint threadId);
    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyExW")] private static extern uint MapVirtualKeyEx(uint code, uint mapType, nint keyboardLayout);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder className, int capacity);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendSelectionQuery(nint hwnd, uint message, out uint start, out uint end, uint flags,
        uint timeout, out nuint result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendTextQuery(nint hwnd, uint message, nuint capacity, StringBuilder text, uint flags,
        uint timeout, out nuint result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint SendMessageTimeout(nint hwnd, uint message, nuint wParam, string text, uint flags, uint timeout, out nuint result);
}
