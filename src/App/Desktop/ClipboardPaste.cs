using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.Json;
using LocalTypeless.Core;

namespace LocalTypeless.Desktop;

internal static class ClipboardPaste
{
    private const uint UnicodeText = 13;
    private const int MaximumSnapshotBytes = 32 * 1024 * 1024;
    private const int MaximumFormats = 64;
    private const int MaximumEditorClipboardBytes = 1024 * 1024;
    private const TYMED SnapshotMedia = TYMED.TYMED_HGLOBAL | TYMED.TYMED_ISTREAM;
    private static int _snapshotRunning;

    public static async Task<TextDeliveryResult> DispatchAsync(string text, ClipboardAfterPaste afterPaste,
        Func<CancellationToken, Task<TextDeliveryResult>> validateTarget,
        Func<CancellationToken, Task<TextDeliveryResult>> sendPaste, CancellationToken cancellationToken)
    {
        if (SynchronizationContext.Current is null) return TextDeliveryResult.Rejected;
        var sequence = DesktopClipboard.Sequence;
        var snapshot = afterPaste == ClipboardAfterPaste.Restore ? await CaptureAsync(sequence, cancellationToken) : [];
        if (snapshot is null) return TextDeliveryResult.ClipboardUnavailable;

        var temporary = new Dictionary<uint, byte[]>
        {
            [UnicodeText] = Encoding.Unicode.GetBytes(text.ReplaceLineEndings("\r\n") + '\0')
        };
        foreach (var name in new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
        {
            var format = RegisterClipboardFormat(name);
            if (format == 0) return TextDeliveryResult.Rejected;
            temporary.Add(format, new byte[sizeof(uint)]);
        }

        using var original = ClipboardStorage.Allocate(snapshot);
        using var pending = ClipboardStorage.Allocate(temporary);
        if (original is null || pending is null) return TextDeliveryResult.Rejected;
        cancellationToken.ThrowIfCancellationRequested();
        var owner = CreateWindowEx(0, "STATIC", null, 0, 0, 0, 0, 0, -3, 0, 0, 0);
        if (owner == 0) return TextDeliveryResult.Rejected;
        try
        {
            // Check the original editable element after preparing the clipboard data, just
            // before publication and the paste keystroke. Hosted editors can share a HWND.
            var validation = await validateTarget(cancellationToken);
            if (validation != TextDeliveryResult.Delivered) return validation;
            if (!Publish(owner, sequence, pending, original)) return TextDeliveryResult.ClipboardUnavailable;
            var publishedSequence = DesktopClipboard.Sequence;
            if (GetClipboardOwner() != owner) return TextDeliveryResult.ClipboardUnavailable;
            var result = TextDeliveryResult.Rejected;
            bool? cleaned = null;
            try
            {
                result = await sendPaste(cancellationToken);
                if (MayHavePasted(result) && afterPaste != ClipboardAfterPaste.Keep) await Task.Delay(400);
            }
            finally
            {
                if (MayHavePasted(result) && afterPaste == ClipboardAfterPaste.Keep)
                {
                    cleaned = true;
                }
                else
                {
                    for (var attempt = 0; attempt < 5 && cleaned is null; attempt++)
                    {
                        cleaned = Restore(owner, publishedSequence, original);
                        if (cleaned is null) await Task.Delay(30);
                    }
                }
            }
            return result == TextDeliveryResult.Delivered && cleaned != true
                ? TextDeliveryResult.DeliveredClipboardCleanupFailed : result;
        }
        finally { DestroyWindow(owner); }
    }

    internal static async Task<SelectionRead?> ReadEditorSelectionAsync(uint windowProcess, uint editorProcess,
        bool requireMonacoMetadata, NativeHotkeys hotkeys,
        Func<CancellationToken, Task<TextDeliveryResult>> validateTarget, Func<bool> sendCopy,
        CancellationToken cancellationToken)
    {
        if (SynchronizationContext.Current is null) return new(SelectionReadStatus.ClipboardUnavailable);
        var sequence = DesktopClipboard.Sequence;
        var snapshot = await CaptureAsync(sequence, cancellationToken);
        if (snapshot is null) return new(SelectionReadStatus.ClipboardUnavailable);
        using var original = ClipboardStorage.Allocate(snapshot);
        if (original is null) return new(SelectionReadStatus.ClipboardUnavailable);

        var validation = await validateTarget(cancellationToken);
        if (validation == TextDeliveryResult.FocusChanged) return new(SelectionReadStatus.FocusChanged);
        if (validation == TextDeliveryResult.AccessibilityFocusChanged) return new(SelectionReadStatus.AccessibilityFocusChanged);
        if (validation == TextDeliveryResult.TargetNotEditable) return new(SelectionReadStatus.Protected);
        if (validation != TextDeliveryResult.Delivered) return new(SelectionReadStatus.ClipboardUnavailable);
        var owner = CreateWindowEx(0, "STATIC", null, 0, 0, 0, 0, 0, -3, 0, 0, 0);
        if (owner == 0) return new(SelectionReadStatus.ClipboardUnavailable);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var inputRevision = hotkeys.EditorInputRevision;
            if (DesktopClipboard.Sequence != sequence || !sendCopy())
                return new(SelectionReadStatus.ClipboardUnavailable);

            // Give the editor time to publish the copy, and finish restoration even if dictation is cancelled.
            var started = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromMilliseconds(500))
            {
                if (DesktopClipboard.Sequence != sequence && OpenClipboard(owner))
                {
                    try
                    {
                        if (GetWindowThreadProcessId(GetClipboardOwner(), out var process) == 0 ||
                            (process != windowProcess && process != editorProcess))
                            return new(SelectionReadStatus.ClipboardUnavailable);
                        var selection = ReadSelectionClipboard(requireMonacoMetadata);
                        if (hotkeys.EditorInputRevision != inputRevision) return new(SelectionReadStatus.InputChanged);
                        if (!EmptyClipboard() || !original.WriteAll()) return new(SelectionReadStatus.ClipboardUnavailable);
                        return selection with { ClipboardInputRevision = inputRevision };
                    }
                    finally { CloseClipboard(); }
                }
                await Task.Delay(15);
            }
            if (hotkeys.EditorInputRevision != inputRevision) return new(SelectionReadStatus.InputChanged);
            return DesktopClipboard.Sequence == sequence ? null : new(SelectionReadStatus.ClipboardUnavailable);
        }
        finally { DestroyWindow(owner); }
    }

    private static SelectionRead ReadSelectionClipboard(bool requireMonacoMetadata)
    {
        var customFormat = RegisterClipboardFormat("Chromium Web Custom MIME Data Format");
        var custom = ReadGlobalBytes(GetClipboardData(customFormat), MaximumEditorClipboardBytes);
        var metadata = custom is null ? null : ReadMonacoMetadata(custom);
        if (metadata is null) return requireMonacoMetadata ? new(SelectionReadStatus.ClipboardUnavailable) : ReadUnicodeSelection(false);

        try
        {
            using var document = JsonDocument.Parse(metadata);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var number) || number != 1 ||
                !root.TryGetProperty("isFromEmptySelection", out var empty) ||
                empty.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return new(SelectionReadStatus.ClipboardUnavailable);
            if (empty.ValueKind == JsonValueKind.True) return new(SelectionReadStatus.Empty);

            var multiple = root.TryGetProperty("isBlock", out var block) && block.ValueKind == JsonValueKind.True ||
                root.TryGetProperty("multicursorText", out var ranges) && ranges.ValueKind == JsonValueKind.Array && ranges.GetArrayLength() > 1;
            return ReadUnicodeSelection(multiple);
        }
        catch (JsonException) { return new(SelectionReadStatus.ClipboardUnavailable); }
    }

    private static SelectionRead ReadUnicodeSelection(bool multipleRanges)
    {
        var handle = GetClipboardData(UnicodeText);
        if (handle == 0) return new(SelectionReadStatus.ClipboardUnavailable);
        if (GlobalSize(handle) > MaximumEditorClipboardBytes) return new(SelectionReadStatus.TooLarge);
        var bytes = ReadGlobalBytes(handle, MaximumEditorClipboardBytes);
        if (bytes is null) return new(SelectionReadStatus.ClipboardUnavailable);
        var text = MemoryMarshal.Cast<byte, char>(bytes);
        var end = text.IndexOf('\0');
        if (end < 0) return new(SelectionReadStatus.ClipboardUnavailable);
        if (end > SelectionAutomation.SelectionLimit) return new(SelectionReadStatus.TooLarge);
        if (end == 0) return new(SelectionReadStatus.Empty);
        return new(multipleRanges ? SelectionReadStatus.MultipleRanges : SelectionReadStatus.Selected, text[..end].ToString());
    }

    private static string? ReadMonacoMetadata(ReadOnlySpan<byte> bytes)
    {
        // Chromium stores the DataTransfer custom formats in a Pickle with UTF-16 strings.
        if (bytes.Length < 2 * sizeof(int)) return null;
        var size = BinaryPrimitives.ReadInt32LittleEndian(bytes);
        if (size < sizeof(int) || size > bytes.Length - sizeof(int)) return null;
        var payload = bytes.Slice(sizeof(int), size);
        var count = BinaryPrimitives.ReadInt32LittleEndian(payload);
        if (count is < 1 or > MaximumFormats) return null;
        payload = payload[sizeof(int)..];
        for (var index = 0; index < count; index++)
        {
            if (!ReadPickleString(ref payload, out var type) || !ReadPickleString(ref payload, out var value)) return null;
            if (MemoryMarshal.Cast<byte, char>(type).SequenceEqual("vscode-editor-data"))
                return Encoding.Unicode.GetString(value);
        }
        return null;
    }

    private static bool ReadPickleString(ref ReadOnlySpan<byte> payload, out ReadOnlySpan<byte> value)
    {
        value = default;
        if (payload.Length < sizeof(int)) return false;
        var length = BinaryPrimitives.ReadInt32LittleEndian(payload);
        payload = payload[sizeof(int)..];
        if (length < 0 || length > payload.Length / sizeof(char)) return false;
        var bytes = length * sizeof(char);
        var padded = (bytes + 3) & ~3;
        if (padded > payload.Length) return false;
        value = payload[..bytes];
        payload = payload[padded..];
        return true;
    }

    private static bool MayHavePasted(TextDeliveryResult result) =>
        result is TextDeliveryResult.Delivered or TextDeliveryResult.DeliveryUnconfirmed;

    private static bool Publish(nint owner, uint expectedSequence, ClipboardStorage pending, ClipboardStorage original)
    {
        if (!OpenClipboard(owner)) return false;
        try
        {
            if (DesktopClipboard.Sequence != expectedSequence || !EmptyClipboard()) return false;
            if (pending.WriteAll()) return true;
            if (EmptyClipboard()) original.WriteAll();
            return false;
        }
        finally { CloseClipboard(); }
    }

    private static bool? Restore(nint owner, uint expectedSequence, ClipboardStorage original)
    {
        if (!OpenClipboard(owner)) return null;
        try
        {
            // Compare while the clipboard is locked so another copy cannot be overwritten.
            if (GetClipboardOwner() != owner || DesktopClipboard.Sequence != expectedSequence) return true;
            return EmptyClipboard() && original.WriteAll();
        }
        finally { CloseClipboard(); }
    }

    private static async Task<Dictionary<uint, byte[]>?> CaptureAsync(uint sequence, CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _snapshotRunning, 1, 0) != 0) return null;
        var completion = new TaskCompletionSource<Dictionary<uint, byte[]>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { completion.SetResult(Capture(sequence)); }
            catch (COMException) { completion.SetResult(null); }
            catch (Exception exception) { completion.SetException(exception); }
            finally { Volatile.Write(ref _snapshotRunning, 0); }
        }) { IsBackground = true, Name = "LocalTypeless clipboard snapshot" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { return await completion.Task.WaitAsync(TimeSpan.FromMilliseconds(900), cancellationToken); }
        catch (TimeoutException) { return null; }
    }

    private static Dictionary<uint, byte[]>? Capture(uint sequence)
    {
        var nativeFormats = ReadNativeFormatIds(sequence);
        if (nativeFormats is null) return null;
        if (nativeFormats.Count == 0) return [];
        if (OleInitialize(0) < 0) return null;
        IDataObject? source = null;
        try
        {
            if (OleGetClipboard(out source) < 0 || source is null) return null;
            var result = CaptureFormats(source);
            return result is not null && nativeFormats.SetEquals(result.Keys) && DesktopClipboard.Sequence == sequence ? result : null;
        }
        finally
        {
            if (source is not null && Marshal.IsComObject(source)) Marshal.ReleaseComObject(source);
            OleUninitialize();
        }
    }

    private static HashSet<uint>? ReadNativeFormatIds(uint sequence)
    {
        // A live OLE object can expose state beyond ordinary, transferable clipboard data.
        var oleObjectFormat = RegisterClipboardFormat("DataObject");
        var olePrivateFormat = RegisterClipboardFormat("Ole Private Data");
        if (oleObjectFormat == 0 || olePrivateFormat == 0 || !OpenClipboard(0)) return null;
        try
        {
            if (DesktopClipboard.Sequence != sequence) return null;
            var count = CountClipboardFormats();
            if (count > MaximumFormats) return null;
            var formats = new HashSet<uint>();
            for (var format = EnumClipboardFormats(0); format != 0; format = EnumClipboardFormats(format))
            {
                if (format == oleObjectFormat || format == olePrivateFormat || !UsesGlobalMemory(format)) return null;
                formats.Add(format);
            }
            return formats.Count == count ? formats : null;
        }
        finally { CloseClipboard(); }
    }

    private static Dictionary<uint, byte[]>? CaptureFormats(IDataObject source)
    {
        var enumerator = source.EnumFormatEtc(DATADIR.DATADIR_GET);
        try
        {
            var formats = new Dictionary<uint, byte[]>();
            var buffer = new FORMATETC[1];
            var fetched = new int[1];
            var remaining = MaximumSnapshotBytes;
            int result;
            while ((result = enumerator.Next(1, buffer, fetched)) == 0 && fetched[0] == 1)
            {
                var format = buffer[0];
                if (format.ptd != 0)
                {
                    Marshal.FreeCoTaskMem(format.ptd);
                    return null;
                }

                var type = (uint)unchecked((ushort)format.cfFormat);
                if (formats.Count >= MaximumFormats || !UsesGlobalMemory(type) || formats.ContainsKey(type) ||
                    format.dwAspect != DVASPECT.DVASPECT_CONTENT || format.lindex != -1 ||
                    (format.tymed & TYMED.TYMED_HGLOBAL) == 0 || (format.tymed & ~SnapshotMedia) != 0) return null;

                var bytes = ReadGlobal(source, format, remaining);
                if (bytes is null) return null;
                if ((format.tymed & TYMED.TYMED_ISTREAM) != 0 && !HasEquivalentStream(source, format, bytes)) return null;
                formats.Add(type, bytes);
                remaining -= bytes.Length;
            }

            return result == 1 && formats.Count > 0 ? formats : null;
        }
        finally { if (Marshal.IsComObject(enumerator)) Marshal.ReleaseComObject(enumerator); }
    }

    private static bool UsesGlobalMemory(uint format) => format is 1 or 4 or 5 or 6 or 7 or 8 or 10 or 11 or 12 or 13 or 15 or 16 or 17 or >= 0xC000;

    private static byte[]? ReadGlobal(IDataObject source, FORMATETC format, int remaining)
    {
        format.tymed = TYMED.TYMED_HGLOBAL;
        source.GetData(ref format, out var medium);
        try
        {
            return medium.tymed == TYMED.TYMED_HGLOBAL ? ReadGlobalBytes(medium.unionmember, remaining) : null;
        }
        finally { ReleaseStgMedium(ref medium); }
    }

    private static byte[]? ReadGlobalBytes(nint handle, int maximum)
    {
        if (handle == 0) return null;
        var length = GlobalSize(handle);
        if (length == 0 || length > (nuint)maximum) return null;
        var address = GlobalLock(handle);
        if (address == 0) return null;
        try
        {
            var bytes = new byte[(int)length];
            Marshal.Copy(address, bytes, 0, bytes.Length);
            return bytes;
        }
        finally { GlobalUnlock(handle); }
    }

    private static bool HasEquivalentStream(IDataObject source, FORMATETC format, byte[] expected)
    {
        format.tymed = TYMED.TYMED_ISTREAM;
        source.GetData(ref format, out var medium);
        try
        {
            if (medium.tymed != TYMED.TYMED_ISTREAM || medium.unionmember == 0) return false;
            var stream = (IStream)Marshal.GetObjectForIUnknown(medium.unionmember);
            try
            {
                stream.Stat(out var state, 1);
                if (state.cbSize != expected.Length) return false;
                var actual = Marshal.AllocHGlobal(sizeof(int));
                try
                {
                    stream.Seek(0, 0, 0);
                    var bytes = new byte[expected.Length];
                    stream.Read(bytes, bytes.Length, actual);
                    return Marshal.ReadInt32(actual) == bytes.Length && expected.AsSpan().SequenceEqual(bytes);
                }
                finally { Marshal.FreeHGlobal(actual); }
            }
            finally { if (Marshal.IsComObject(stream)) Marshal.ReleaseComObject(stream); }
        }
        finally { ReleaseStgMedium(ref medium); }
    }

    private sealed class ClipboardStorage : IDisposable
    {
        private readonly List<Allocation> _allocations = [];

        public static ClipboardStorage? Allocate(Dictionary<uint, byte[]> formats)
        {
            var storage = new ClipboardStorage();
            foreach (var (format, bytes) in formats)
            {
                var memory = GlobalAlloc(0x0002, (nuint)bytes.Length);
                if (memory == 0) { storage.Dispose(); return null; }
                storage._allocations.Add(new Allocation(format, memory));
                var address = GlobalLock(memory);
                if (address == 0) { storage.Dispose(); return null; }
                try { Marshal.Copy(bytes, 0, address, bytes.Length); }
                finally { GlobalUnlock(memory); }
            }
            return storage;
        }

        public bool WriteAll()
        {
            foreach (var allocation in _allocations)
            {
                if (SetClipboardData(allocation.Format, allocation.Memory) == 0) return false;
                allocation.Memory = 0;
            }
            return true;
        }

        public void Dispose()
        {
            foreach (var allocation in _allocations)
                if (allocation.Memory != 0) GlobalFree(allocation.Memory);
            _allocations.Clear();
        }

        private sealed class Allocation(uint format, nint memory)
        {
            public uint Format { get; } = format;
            public nint Memory { get; set; } = memory;
        }
    }

    [DllImport("ole32.dll")] private static extern int OleInitialize(nint reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
    [DllImport("ole32.dll")] private static extern int OleGetClipboard(out IDataObject? data);
    [DllImport("ole32.dll")] private static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    [DllImport("user32.dll")] private static extern int CountClipboardFormats();
    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint hwnd);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern nint GetClipboardOwner();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint data);
    [DllImport("user32.dll")] private static extern uint EnumClipboardFormats(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowEx(uint exStyle, string className, string? text,
        uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint memory);
}
