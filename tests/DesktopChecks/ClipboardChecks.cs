using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using OpenTypeless.Desktop;

namespace OpenTypeless.DesktopChecks;

internal static class ClipboardChecks
{
    private const string Original = "original clipboard 中文";
    private const string Temporary = "transcript\r\n第二行";
    private const string Replacement = "copied during paste";
    private static readonly byte[] OriginalHtml = Encoding.UTF8.GetBytes("<p>original rich text</p>\0");

    public static int Run()
    {
        if (!DesktopIsolation.HasPrivateClipboard())
        {
            Console.Error.WriteLine("This clipboard check requires its own window station.");
            return 2;
        }
        var owner = NativeFixture.CreateClipboardOwner();
        if (owner == 0) return 2;
        using var queue = new TestSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(queue);
        try
        {
            var verification = CheckAsync(owner);
            while (!verification.IsCompleted) queue.DispatchNext();
            verification.GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception exception) { Console.Error.WriteLine(exception); return 1; }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(null);
            NativeFixture.DestroyClipboardOwner(owner);
        }
    }

    private static async Task CheckAsync(nint owner)
    {
        var htmlFormat = RegisterClipboardFormat("HTML Format");
        Require(htmlFormat != 0 && DesktopClipboard.WriteText(Original, owner), "seed original clipboard text");
        WriteHtml(owner, htmlFormat, OriginalHtml);
        Require(await Dispatch(() =>
        {
            Require(DesktopClipboard.ReadText() == Temporary, "temporary Unicode text is available to the paste receiver");
            return TextDeliveryResult.Delivered;
        }) == TextDeliveryResult.Delivered, "paste was attempted with a reversible clipboard snapshot");
        Require(DesktopClipboard.ReadText() == Original && ReadFormat(htmlFormat).SequenceEqual(OriginalHtml),
            "the original clipboard text and independent HTML format return intact");

        Require(await Dispatch(() =>
        {
            Require(DesktopClipboard.WriteText(Replacement, owner), "simulate a clipboard change while the paste is pending");
            return TextDeliveryResult.Delivered;
        }) == TextDeliveryResult.Delivered && DesktopClipboard.ReadText() == Replacement,
            "a new clipboard copy is preserved when its sequence changes");

        Require(await Dispatch(() => throw new InvalidOperationException("Paste must not be attempted after focus drift."),
            TextDeliveryResult.FocusChanged) == TextDeliveryResult.FocusChanged && DesktopClipboard.ReadText() == Replacement,
            "a failed target validation leaves the clipboard unchanged");

        const uint bitmapFormat = 2;
        var bitmap = CreateBitmap(1, 1, 1, 1, 0);
        Require(bitmap != 0 && OpenClipboard(owner), "open the fixture clipboard for an unsupported native bitmap");
        try
        {
            Require(SetClipboardData(bitmapFormat, bitmap) != 0, "publish the unsupported bitmap alongside text");
            bitmap = 0;
        }
        finally
        {
            CloseClipboard();
            if (bitmap != 0) DeleteObject(bitmap);
        }
        var sequence = DesktopClipboard.Sequence;
        Require(await Dispatch(() => throw new InvalidOperationException("Paste must not be attempted when a format cannot be preserved.")) ==
            TextDeliveryResult.Rejected && DesktopClipboard.Sequence == sequence && DesktopClipboard.ReadText() == Replacement,
            "unsupported clipboard formats reject the paste without changing clipboard data");
    }

    private static Task<TextDeliveryResult> Dispatch(Func<TextDeliveryResult> send, TextDeliveryResult validation = TextDeliveryResult.Delivered)
    {
        var type = typeof(DesktopClipboard).Assembly.GetType("OpenTypeless.Desktop.ClipboardPaste", throwOnError: true)!;
        var method = type.GetMethod("DispatchAsync", BindingFlags.Static | BindingFlags.Public)!;
        Func<CancellationToken, Task<TextDeliveryResult>> validate = _ => Task.FromResult(validation);
        Func<CancellationToken, Task<TextDeliveryResult>> dispatch = _ => Task.FromResult(send());
        return (Task<TextDeliveryResult>)method.Invoke(null, [Temporary, validate, dispatch, CancellationToken.None])!;
    }

    private static void WriteHtml(nint owner, uint format, byte[] bytes)
    {
        Require(OpenClipboard(owner), "open the private clipboard");
        nint memory = 0;
        try
        {
            memory = GlobalAlloc(2, (nuint)bytes.Length);
            var address = GlobalLock(memory);
            Require(address != 0, "allocate private rich format");
            try { Marshal.Copy(bytes, 0, address, bytes.Length); }
            finally { GlobalUnlock(memory); }
            Require(SetClipboardData(format, memory) != 0, "seed original rich format");
            memory = 0;
        }
        finally
        {
            if (memory != 0) GlobalFree(memory);
            CloseClipboard();
        }
    }

    private static byte[] ReadFormat(uint format)
    {
        if (!OpenClipboard(0)) return [];
        try
        {
            var memory = GetClipboardData(format);
            var address = GlobalLock(memory);
            if (address == 0) return [];
            try
            {
                var bytes = new byte[OriginalHtml.Length];
                Marshal.Copy(address, bytes, 0, bytes.Length);
                return bytes;
            }
            finally { GlobalUnlock(memory); }
        }
        finally { CloseClipboard(); }
    }

    private static void Require(bool condition, string check)
    {
        if (!condition) throw new InvalidOperationException(check);
        Console.WriteLine(check);
    }

    private sealed class TestSynchronizationContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
        public override void Post(SendOrPostCallback callback, object? state) => _queue.Add((callback, state));
        public void DispatchNext()
        {
            if (!_queue.TryTake(out var work, TimeSpan.FromSeconds(5))) throw new TimeoutException("Clipboard check did not finish.");
            work.Callback(work.State);
        }
        public void Dispose() => _queue.Dispose();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint hwnd);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("gdi32.dll")] private static extern nint CreateBitmap(int width, int height, uint planes, uint bits, nint data);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint memory);
}
