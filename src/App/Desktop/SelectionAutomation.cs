using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OpenTypeless.Desktop;

internal sealed record AutomationFocus(int[] RuntimeId, bool IsPassword, bool IsEditable);

internal static class SelectionAutomation
{
    private const int PasswordProperty = 30019;
    private const int HasKeyboardFocus = 30008;
    private const int ControlTypeProperty = 30003;
    private const int PaneControlType = 50033;
    private const int ValuePatternAvailable = 30043;
    private const int ValueReadOnly = 30046;
    private const int TextPatternAvailable = 30040;
    private const int TextPattern = 10014;
    private const int TextReadOnly = 40015;
    private const int SelectionLimit = 16_384;
    private const int SelectionRangeLimit = 64;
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

    public static AutomationFocus? GetFocusForDelivery() => GetFocus(CreateClient(), checkEditable: true);

    public static AutomationFocus? CaptureFocus(Func<bool> isCurrent)
    {
        var start = Stopwatch.GetTimestamp();
        var client = CreateClient();
        while (isCurrent())
        {
            var focus = GetFocus(client, checkEditable: false);
            if (focus is not null) return isCurrent() ? focus : null;
            if (Stopwatch.GetElapsedTime(start) >= TimeSpan.FromMilliseconds(600)) break;
            // The first UI Automation query can activate a browser's accessibility tree.
            Thread.Sleep(30);
        }
        return null;
    }

    private static AutomationFocus? GetFocus(IAutomation client, bool checkEditable)
    {
        var element = client.GetFocusedElement();
        if (element is null || element.GetCurrentPropertyValue(HasKeyboardFocus) is not true) return null;
        if (element.GetCurrentPropertyValue(ControlTypeProperty) is PaneControlType &&
            element.GetCurrentPropertyValue(ValuePatternAvailable) is not true &&
            element.GetCurrentPropertyValue(TextPatternAvailable) is not true) return null;
        var runtimeId = element.GetRuntimeId();
        if (runtimeId is not { Length: > 0 }) return null;
        var password = element.GetCurrentPropertyValue(PasswordProperty) is true;
        var editable = checkEditable && !password && IsEditable(element);
        return new(runtimeId, password, editable);
    }

    private static bool IsEditable(IElement element)
    {
        // Providers can expose editability through Value or through a rich Text range.
        if (element.GetCurrentPropertyValue(ValuePatternAvailable) is true &&
            element.GetCurrentPropertyValue(ValueReadOnly) is bool readOnly)
            return !readOnly;
        return element.GetCurrentPropertyValue(TextPatternAvailable) is true &&
            element.GetCurrentPattern(TextPattern) is ITextPattern text &&
            text.GetDocumentRange()?.GetAttributeValue(TextReadOnly) is false;
    }

    public static string? ReadSelection(AutomationFocus expected)
    {
        var element = CreateClient().GetFocusedElement();
        if (element is null || !element.GetRuntimeId().AsSpan().SequenceEqual(expected.RuntimeId) ||
            element.GetCurrentPropertyValue(HasKeyboardFocus) is not true ||
            element.GetCurrentPropertyValue(PasswordProperty) is true ||
            element.GetCurrentPattern(TextPattern) is not ITextPattern textPattern)
            return null;

        var ranges = textPattern.GetSelection();
        if (ranges is null) return null;
        var count = ranges.GetLength();
        if (count > SelectionRangeLimit) return null;
        var selection = new System.Text.StringBuilder();
        for (var index = 0; index < count; index++)
        {
            var remaining = SelectionLimit - selection.Length;
            var text = ranges.GetElement(index).GetText(remaining + 1);
            if (string.IsNullOrEmpty(text)) continue;
            var separatorLength = selection.Length == 0 ? 0 : 1;
            if (text.Length + separatorLength > remaining) return null;
            if (separatorLength > 0) selection.Append('\n');
            selection.Append(text);
        }

        return selection.Length == 0 ? null : selection.ToString();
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
        void _VtblGap1_2();
        ITextRangeArray? GetSelection();
        void GetVisibleRanges();
        ITextRange? GetDocumentRange();
    }

    [ComImport, Guid("ce4ae76a-e717-4c98-81ea-47371d028eb6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITextRangeArray
    {
        int GetLength();
        ITextRange GetElement(int index);
    }

    [ComImport, Guid("a543cc6a-f4ae-494b-8239-c814481187a8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITextRange
    {
        void _VtblGap1_6();
        [return: MarshalAs(UnmanagedType.Struct)]
        object? GetAttributeValue(int attributeId);
        void _VtblGap2_2();
        [return: MarshalAs(UnmanagedType.BStr)]
        string GetText(int maxLength);
    }
}
