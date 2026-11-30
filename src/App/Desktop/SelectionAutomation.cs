using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LocalTypeless.Desktop;

internal enum TextEntrySupport { Unknown, ReadOnly, Writable, TextEditor }

internal sealed record AutomationFocus(int[] RuntimeId, uint Process, bool IsPassword, TextEntrySupport Input,
    bool UsesMonacoInput, bool IsTextControl);

internal enum SelectionReadStatus
{
    Selected, Empty, Unsupported, TargetUnavailable, ProviderUnavailable, FocusChanged, Protected, TooLarge, MultipleRanges, TimedOut,
    ClipboardUnavailable, InputChanged, AccessibilityFocusChanged, ForegroundUnavailable
}

internal sealed record SelectionRead(SelectionReadStatus Status, string? Text = null)
{
    internal (uint Start, uint End)? NativeRange { get; init; }
    internal SelectionAutomation.ITextRange[]? AutomationRanges { get; init; }
    internal long? ClipboardInputRevision { get; init; }

    internal bool Matches(SelectionRead actual)
    {
        if (Status != actual.Status || Text != actual.Text || NativeRange != actual.NativeRange) return false;
        if (AutomationRanges is not { } expectedRanges) return actual.AutomationRanges is null;
        if (actual.AutomationRanges is not { } actualRanges || actualRanges.Length != expectedRanges.Length) return false;
        for (var index = 0; index < expectedRanges.Length; index++)
        {
            expectedRanges[index].Compare(actualRanges[index], out var same);
            if (!same) return false;
        }
        return true;
    }
}

internal static class SelectionAutomation
{
    private const int PasswordProperty = 30019;
    private const int HasKeyboardFocus = 30008;
    private const int IsEnabled = 30010;
    private const int ProcessIdProperty = 30002;
    private const int ControlTypeProperty = 30003;
    private const int ClassNameProperty = 30012;
    private const int ButtonControlType = 50000;
    private const int EditControlType = 50004;
    private const int DocumentControlType = 50030;
    private const int PaneControlType = 50033;
    private const int ValuePatternAvailable = 30043;
    private const int ValueReadOnly = 30046;
    private const int TextPatternAvailable = 30040;
    private const int TextEditPatternAvailable = 30149;
    private const int LegacyAccessibleState = 30096;
    private const int TextPattern = 10014;
    private const int TextReadOnly = 40015;
    private const int RangeStart = 0;
    private const int RangeEnd = 1;
    private const int InvalidArgument = unchecked((int)0x80070057);
    private const int PatternNotSupported = unchecked((int)0x80040204);
    internal const int SelectionLimit = 16_384;
    private const int SelectionRangeLimit = 64;
    private const int SelectionParentLimit = 6;
    private static int _queryRunning;

    // UI Automation client calls run on a windowless MTA thread. A blocked provider
    // must not stall the UI or allow an unbounded backlog of automation requests.
    public static Task<T?> Run<T>(Func<T?> query) where T : class
    {
        if (Interlocked.CompareExchange(ref _queryRunning, 1, 0) != 0) return Task.FromResult<T?>(null);
        return Task.Run(() =>
        {
            try { return query(); }
            catch (COMException) { return null; }
            catch (InvalidCastException) { return null; }
            finally { Volatile.Write(ref _queryRunning, 0); }
        });
    }

    public static AutomationFocus? GetFocusForDelivery() => GetFocus(CreateClient(), checkTextReadOnly: true);

    public static AutomationFocus? CaptureFocus(Func<bool> isCurrent)
    {
        var start = Stopwatch.GetTimestamp();
        var client = CreateClient();
        while (isCurrent())
        {
            var focus = GetFocus(client, checkTextReadOnly: false);
            if (focus is not null) return isCurrent() ? focus : null;
            if (Stopwatch.GetElapsedTime(start) >= TimeSpan.FromMilliseconds(600)) break;
            // The first UI Automation query can activate a browser's accessibility tree.
            Thread.Sleep(30);
        }
        return null;
    }

    private static AutomationFocus? GetFocus(IAutomation client, bool checkTextReadOnly)
    {
        var element = client.GetFocusedElement();
        if (element is null || element.GetCurrentPropertyValue(HasKeyboardFocus) is not true) return null;
        var type = element.GetCurrentPropertyValue(ControlTypeProperty) as int?;
        var hasValue = element.GetCurrentPropertyValue(ValuePatternAvailable) is true;
        var hasText = element.GetCurrentPropertyValue(TextPatternAvailable) is true;
        var hasTextEdit = element.GetCurrentPropertyValue(TextEditPatternAvailable) is true;
        if (type == PaneControlType && !hasValue && !hasText && !hasTextEdit) return null;
        var runtimeId = element.GetRuntimeId();
        if (runtimeId is not { Length: > 0 }) return null;
        var process = element.GetCurrentPropertyValue(ProcessIdProperty) is int processId && processId > 0 ? (uint)processId : 0;
        var password = element.GetCurrentPropertyValue(PasswordProperty) is true;
        var input = password ? TextEntrySupport.ReadOnly :
            GetInputSupport(element, type, hasValue, hasText, hasTextEdit, checkTextReadOnly);
        var className = element.GetCurrentPropertyValue(ClassNameProperty) as string;
        var classes = className?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var monaco = classes is not null &&
            (classes.Contains("native-edit-context") || classes.Contains("inputarea") && classes.Contains("monaco-mouse-cursor-text"));
        var textControl = type is EditControlType || hasText || hasTextEdit;
        return new(runtimeId, process, password, input, monaco, textControl);
    }

    private static TextEntrySupport GetInputSupport(IElement element, int? type, bool hasValue, bool hasText, bool hasTextEdit,
        bool checkTextReadOnly)
    {
        const int unavailableOrReadOnly = 0x41;
        if (type == ButtonControlType || element.GetCurrentPropertyValue(IsEnabled) is false ||
            element.GetCurrentPropertyValue(LegacyAccessibleState) is int state && (state & unavailableOrReadOnly) != 0)
            return TextEntrySupport.ReadOnly;

        if (hasValue && element.GetCurrentPropertyValue(ValueReadOnly) is bool valueReadOnly)
            return valueReadOnly ? TextEntrySupport.ReadOnly : TextEntrySupport.Writable;
        if (checkTextReadOnly && hasText && TextProvider(element) is { } text &&
            text.GetDocumentRange()?.GetAttributeValue(TextReadOnly) is bool textReadOnly)
            return textReadOnly ? TextEntrySupport.ReadOnly : TextEntrySupport.Writable;
        if (hasTextEdit) return TextEntrySupport.Writable;

        // Some editor providers expose a focused Edit element without Value or Text attributes.
        return type == EditControlType ? TextEntrySupport.TextEditor : TextEntrySupport.Unknown;
    }

    public static SelectionRead ReadSelection(AutomationFocus expected)
    {
        var client = CreateClient();
        var element = client.GetFocusedElement();
        if (element is null) return new(SelectionReadStatus.ProviderUnavailable);
        if (!element.GetRuntimeId().AsSpan().SequenceEqual(expected.RuntimeId) ||
            element.GetCurrentPropertyValue(HasKeyboardFocus) is not true)
            return new(SelectionReadStatus.AccessibilityFocusChanged);
        if (element.GetCurrentPropertyValue(PasswordProperty) is true) return new(SelectionReadStatus.Protected);

        var direct = TextProvider(element);
        if (direct is not null)
        {
            var selection = ReadRanges(direct, scope: null);
            if (selection.Status != SelectionReadStatus.Unsupported) return selection;
        }

        // Hosted editors can expose the text provider above the element with keyboard focus.
        // Only use ranges contained by the focused branch of that provider.
        var child = element;
        var walker = client.GetRawViewWalker();
        for (var level = 0; level < SelectionParentLimit && walker.GetParentElement(child) is { } parent; level++)
        {
            if (parent.GetCurrentPropertyValue(PasswordProperty) is true) return new(SelectionReadStatus.Protected);
            var type = parent.GetCurrentPropertyValue(ControlTypeProperty) as int?;
            if ((type is EditControlType or DocumentControlType) && TextProvider(parent) is { } pattern)
            {
                try
                {
                    var scope = pattern.RangeFromChild(child);
                    return scope is not null ? ReadRanges(pattern, scope) : new(SelectionReadStatus.Unsupported);
                }
                catch (COMException exception) when (exception.HResult is InvalidArgument or PatternNotSupported)
                { return new(SelectionReadStatus.Unsupported); }
            }
            child = parent;
        }

        return new(SelectionReadStatus.Unsupported);
    }

    private static ITextPattern? TextProvider(IElement element)
    {
        try { return element.GetCurrentPattern(TextPattern) as ITextPattern; }
        catch (COMException exception) when (exception.HResult == PatternNotSupported) { return null; }
    }

    private static SelectionRead ReadRanges(ITextPattern pattern, ITextRange? scope)
    {
        var ranges = pattern.GetSelection();
        if (ranges is null) return new(SelectionReadStatus.Unsupported);
        var count = ranges.GetLength();
        if (count > SelectionRangeLimit) return new(SelectionReadStatus.TooLarge);
        var selection = new System.Text.StringBuilder();
        var selectedRanges = new List<ITextRange>(count);
        for (var index = 0; index < count; index++)
        {
            var range = ranges.GetElement(index);
            if (scope is not null && (range.CompareEndpoints(RangeStart, scope, RangeStart) < 0 ||
                range.CompareEndpoints(RangeEnd, scope, RangeEnd) > 0))
                return new(SelectionReadStatus.Unsupported);
            var remaining = SelectionLimit - selection.Length;
            var text = range.GetText(remaining + 1);
            if (string.IsNullOrEmpty(text)) continue;
            var separatorLength = selection.Length == 0 ? 0 : 1;
            if (text.Length + separatorLength > remaining) return new(SelectionReadStatus.TooLarge);
            if (separatorLength > 0) selection.Append('\n');
            selection.Append(text);
            selectedRanges.Add(range);
        }

        if (selectedRanges.Count > 1) return new(SelectionReadStatus.MultipleRanges, selection.ToString());
        return selection.Length > 0
            ? new(SelectionReadStatus.Selected, selection.ToString()) { AutomationRanges = selectedRanges.ToArray() }
            : new(pattern.GetSupportedTextSelection() == 0 ? SelectionReadStatus.Unsupported : SelectionReadStatus.Empty);
    }

    private static IAutomation CreateClient() => (IAutomation)new AutomationClient();

    // These declarations preserve the order of the Windows SDK vtables. The
    // omitted methods are never invoked from managed code.
    [ComImport, Guid("ff48dba4-60ef-4201-aa87-54103eef594e")]
    private class AutomationClient;

    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAutomation
    {
        void _VtblGap1_5();
        IElement? GetFocusedElement();
        void _VtblGap2_7();
        ITreeWalker GetRawViewWalker();
    }

    [ComImport, Guid("4042c624-389c-4afc-a630-9df854a541fc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITreeWalker
    {
        IElement? GetParentElement(IElement element);
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IElement
    {
        void SetFocus();
        [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_I4)]
        int[]? GetRuntimeId();
        void _VtblGap1_5();
        [return: MarshalAs(UnmanagedType.Struct)]
        object? GetCurrentPropertyValue(int propertyId);
        void _VtblGap2_5();
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object? GetCurrentPattern(int patternId);
    }

    [ComImport, Guid("32eba289-3583-42c9-9c59-3b6d9a1e9b6a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITextPattern
    {
        void _VtblGap1_1();
        ITextRange? RangeFromChild(IElement element);
        ITextRangeArray? GetSelection();
        void GetVisibleRanges();
        ITextRange? GetDocumentRange();
        int GetSupportedTextSelection();
    }

    [ComImport, Guid("ce4ae76a-e717-4c98-81ea-47371d028eb6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITextRangeArray
    {
        int GetLength();
        ITextRange GetElement(int index);
    }

    [ComImport, Guid("a543cc6a-f4ae-494b-8239-c814481187a8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ITextRange
    {
        void _VtblGap1_1();
        void Compare(ITextRange range, [MarshalAs(UnmanagedType.Bool)] out bool same);
        int CompareEndpoints(int from, ITextRange range, int to);
        void _VtblGap2_3();
        [return: MarshalAs(UnmanagedType.Struct)]
        object? GetAttributeValue(int attributeId);
        void _VtblGap3_2();
        [return: MarshalAs(UnmanagedType.BStr)]
        string GetText(int maxLength);
    }
}
