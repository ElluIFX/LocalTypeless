using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using OpenTypeless.Core;
using OpenTypeless.Desktop;

namespace OpenTypeless.DesktopChecks;

internal static class HotkeyChecks
{
    private static readonly List<(int Binding, bool Down, double Milliseconds)> Edges = [];

    public static int Run()
    {
        try
        {
            Verify();
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static void Verify()
    {
        using var process = Process.GetCurrentProcess();
        var controller = DispatcherQueueController.CreateOnCurrentThread();
        var window = CreateWindowEx(0, "STATIC", "OpenTypeless shortcut QA", 0,
            0, 0, 1, 1, new nint(-3), 0, 0, 0);
        Require(window != 0, "created private hidden message-only window");
        var keyboard = Marshal.AllocHGlobal(32);
        var mouse = Marshal.AllocHGlobal(40);
        try
        {
            Marshal.Copy(new byte[32], 0, keyboard, 32);
            Marshal.Copy(new byte[40], 0, mouse, 40);
            using var hotkeys = new NativeHotkeys(window);
            int resets = 0;
            var unavailable = false;
            hotkeys.InputReset += () => resets++;
            hotkeys.AvailabilityChanged += available => unavailable |= !available;
            hotkeys.Edge += (id, down, timestamp) =>
                Edges.Add((id, down, Stopwatch.GetElapsedTime(timestamp).TotalMilliseconds));
            // Exercise production callback parsing without injecting input into the guest desktop.
            var handleKeyboard = Callback("HandleKeyboard", hotkeys);
            var handleMouse = Callback("HandleMouse", hotkeys);

            nint Key(int key, bool down, int flags = 0)
            {
                Marshal.WriteInt32(keyboard, key);
                Marshal.WriteInt32(keyboard, 4, key == 0x10 ? 0x36 : 0);
                Marshal.WriteInt32(keyboard, 8, flags);
                return handleKeyboard(0, down ? 0x0100u : 0x0101u, keyboard);
            }

            nint Mouse(int key, bool down, int flags = 0)
            {
                Marshal.WriteInt32(mouse, 8, (key == 6 ? 2 : 1) << 16);
                Marshal.WriteInt32(mouse, 12, flags);
                var message = key switch
                {
                    1 => down ? 0x0201u : 0x0202u,
                    2 => down ? 0x0204u : 0x0205u,
                    4 => down ? 0x0207u : 0x0208u,
                    _ => down ? 0x020Bu : 0x020Cu
                };
                return handleMouse(0, message, mouse);
            }

            Thread.Sleep(300);
            Pump();
            Require(!unavailable, "actual hook installation did not report failure");
            Require(hotkeys.TrySet(1, new Hotkey(0, [0x4B, 0x4C]), out _), "registered K+L");
            Require(hotkeys.TrySet(2, new Hotkey(2, [5]), out _), "registered Ctrl+X1");
            Require(hotkeys.TrySet(3, new Hotkey(0, [6]), out _), "registered X2");
            Require(hotkeys.TrySet(4, new Hotkey(0, [0x7B]), out _), "registered F12");
            Require(!hotkeys.TrySet(5, new Hotkey(0, [0x4B]), out _), "rejected overlapping subset of K+L");
            Require(!hotkeys.TrySet(5, new Hotkey(2, [5]), out _), "rejected duplicate Ctrl+X1");

            Require(Key(0x4B, true) == 0, "partial K+L is passed through");
            Require(Key(0x4C, true) == 1 && Key(0x4C, true) == 1, "matching key and repeats are consumed");
            Key(0x4B, false);
            Require(Key(0x4C, false) == 1, "matching input release remains consumed");
            ExpectEdges("K+L and key-repeat filtering", (1, true), (1, false));

            Key(0x11, true);
            Require(Mouse(5, true) == 1 && Mouse(5, true) == 1, "Ctrl+X1 matching mouse button and repeat are consumed");
            Key(0x11, false);
            Require(Mouse(5, false) == 1, "mixed-chord X1 release remains consumed");
            ExpectEdges("Ctrl+X1 mixed input", (2, true), (2, false));

            Mouse(6, true);
            Mouse(6, false);
            ExpectEdges("X2 standalone input", (3, true), (3, false));
            foreach (var button in new[] { 1, 2, 4 })
            {
                Require(hotkeys.TrySet(5, new Hotkey(0, (uint)button), out _), $"registered mouse virtual key {button}");
                Mouse(button, true);
                Mouse(button, false);
                ExpectEdges($"mouse virtual key {button}", (5, true), (5, false));
                hotkeys.Remove(5);
            }
            Key(0x7B, true, 0x10);
            Key(0x7B, false, 0x10);
            Mouse(6, true, 1);
            Mouse(6, false, 1);
            ExpectEdges("keyboard and mouse payloads with injected flags do not trigger bindings");

            hotkeys.IsSuspended = true;
            Key(0x7B, true);
            hotkeys.IsSuspended = false;
            Key(0x7B, true);
            ExpectEdges("held key cannot retrigger after resuming shortcut capture");
            Key(0x7B, false);
            Key(0x7B, true);
            Key(0x7B, false);
            ExpectEdges("release rearms a held key", (4, true), (4, false));

            hotkeys.SetCancelEnabled(8, true);
            Key(0x1B, true);
            Key(0x1B, false);
            ExpectEdges("active escape cancellation binding", (8, true), (8, false));
            hotkeys.SetCancelEnabled(8, false);
            Key(0x1B, true);
            Key(0x1B, false);
            ExpectEdges("disabled escape remains unbound");

            var recoveryStarted = DateTimeOffset.UtcNow;
            foreach (var (message, value, name) in new (uint, nuint, string)[]
            {
                (0x0218, 18, "PBT_APMRESUMEAUTOMATIC"),
                (0x02B1, 8, "WTS_SESSION_UNLOCK")
            })
            {
                Key(0x7B, true);
                ExpectEdges($"held F12 before {name}", (4, true));
                var expected = resets + 1;
                Require(PostMessage(window, message, value, 0), $"posted simulated {name} to test HWND");
                Wait(() => resets == expected);
                Key(0x7B, true);
                Key(0x7B, false);
                ExpectEdges($"hook state reset and F12 available after {name}", (4, true), (4, false));
            }
            Require(!unavailable, "recovery did not report hook installation failure");
            var log = File.ReadLines(Path.Combine(PortableResources.DirectoryPath, "Config", "diagnostics.log"));
            Require(log.Count(line => line.EndsWith("shortcuts.resume reinstall", StringComparison.Ordinal) &&
                DateTimeOffset.TryParseExact(line.Split(' ', 2)[0], "O", null, System.Globalization.DateTimeStyles.None,
                    out var timestamp) && timestamp >= recoveryStarted) == 2,
                "recovery log recorded both actual reinstall branches");

            var latency = new List<double>();
            for (var sample = 0; sample < 100; sample++)
            {
                Key(0x7B, true);
                Key(0x7B, false);
                Wait(() => Edges.Count == 2);
                latency.AddRange(Edges.Select(edge => edge.Milliseconds));
                Edges.Clear();
            }
            latency.Sort();
            Console.WriteLine($"Callback timestamp to DispatcherQueue handler, 200 simulated edges: p50={latency[99]:F3} ms, p95={latency[189]:F3} ms, max={latency[^1]:F3} ms.");

            process.Refresh();
            var previousCpu = process.TotalProcessorTime;
            var idle = Stopwatch.StartNew();
            Thread.Sleep(3500);
            process.Refresh();
            var cpu = (process.TotalProcessorTime - previousCpu).TotalMilliseconds;
            Console.WriteLine($"Guest process CPU with keyboard and mouse hooks installed and no input: {cpu:F3} ms over {idle.Elapsed.TotalMilliseconds:F3} ms.");
        }
        finally
        {
            Marshal.FreeHGlobal(keyboard);
            Marshal.FreeHGlobal(mouse);
            DestroyWindow(window);
            GC.KeepAlive(controller);
        }
    }

    private delegate nint HookCallback(int code, nuint message, nint data);
    private static HookCallback Callback(string method, NativeHotkeys instance) =>
        typeof(NativeHotkeys).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate<HookCallback>(instance);

    private static void ExpectEdges(string description, params (int Binding, bool Down)[] expected)
    {
        if (expected.Length == 0)
        {
            Thread.Sleep(25);
            Pump();
        }
        else
        {
            Wait(() => Edges.Count >= expected.Length);
        }
        Require(Edges.Select(edge => (edge.Binding, edge.Down)).SequenceEqual(expected), description);
        Edges.Clear();
    }

    private static void Wait(Func<bool> condition)
    {
        var time = Stopwatch.StartNew();
        while (!condition() && time.Elapsed < TimeSpan.FromSeconds(3))
        {
            Pump();
            Thread.Sleep(1);
        }
        if (!condition()) throw new TimeoutException("Timed out waiting for guest dispatcher work.");
    }

    private static void Pump()
    {
        while (PeekMessage(out var message, 0, 0, 0, 1))
        {
            TranslateMessage(ref message);
            DispatchMessage(ref message);
        }
    }

    private static void Require(bool result, string description)
    {
        if (!result) throw new InvalidOperationException(description);
        Console.WriteLine(description);
    }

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

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowEx(uint exStyle, string className, string name,
        uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "PeekMessageW")] private static extern bool PeekMessage(out Message message, nint window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")] private static extern nint DispatchMessage(ref Message message);
}
