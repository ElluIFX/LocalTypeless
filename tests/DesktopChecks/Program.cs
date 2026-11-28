using System.Diagnostics;
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using OpenTypeless.Core;
using OpenTypeless.Desktop;

namespace OpenTypeless.DesktopChecks;

internal static class Program
{
    private const string InitialText = "Before | Selected 中文 | After";
    private const string Selection = "Selected 中文";
    private const string Inserted = "English first\n中文第二行";
    private const string SingleLine = "English 中文";
    internal static int ExitCode { get; private set; } = 1;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--fixture"]) return NativeFixture.Run(InitialText, Selection);
        if (args is ["--isolated"] or ["--isolated-native"])
            return DesktopIsolation.Run(args[0] == "--isolated" ? "--interactive" : "--native-only");
        if (args is ["--isolated-clipboard"]) return DesktopIsolation.RunClipboard();
        if (args is [var mode, "--result", var log])
        {
            using var writer = new StreamWriter(log) { AutoFlush = true };
            Console.SetOut(writer);
            Console.SetError(writer);
            return Run([mode]);
        }
        return Run(args);
    }

    private static int Run(string[] args)
    {
        if (args is ["--hotkeys"]) return HotkeyChecks.Run();
        if (args is ["--clipboard-worker"]) return ClipboardChecks.Run();
        if (args is ["--native-only"])
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                VerifyAsync(null, timeout.Token).GetAwaiter().GetResult();
                return 0;
            }
            catch (Exception exception) { Console.Error.WriteLine(exception); return 1; }
        }
        if (args is not ["--interactive"])
        {
            Console.Error.WriteLine("Use --isolated for editor checks, --isolated-clipboard for clipboard checks, or --hotkeys for shortcut checks.");
            return 2;
        }

        try
        {
            XamlGeneratedProgram.XamlGeneratedMain();
        }
        catch (Exception exception) { Console.Error.WriteLine(exception); }
        return ExitCode;
    }

    internal static async Task RunWinUiAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var overlay = new StatusOverlay();
        await VerifyAsync(overlay, timeout.Token);
        ExitCode = 0;
    }

    private static async Task VerifyAsync(StatusOverlay? overlay, CancellationToken cancellationToken)
    {
        var precedingWindow = NativeFixture.ForegroundWindow;
        var startInfo = new ProcessStartInfo(Environment.ProcessPath!, "--fixture")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true
        };
        using var fixture = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the test editor.");
        nint editor = 0;
        try
        {
            var handles = (await fixture.StandardOutput.ReadLineAsync(cancellationToken))?.Split(' ');
            if (handles is not { Length: 3 }) throw new InvalidOperationException("The test editor did not publish its windows.");
            editor = nint.Parse(handles[0]);
            var first = nint.Parse(handles[1]);
            var second = nint.Parse(handles[2]);
            Require(NativeFixture.BelongsTo(editor, fixture.Id), "test window belongs to the dedicated fixture process");
            Require(NativeFixture.BelongsTo(first, fixture.Id) && NativeFixture.BelongsTo(second, fixture.Id), "both fields belong to the fixture");
            NativeFixture.RequestFixtureFocus(editor);
            await WaitUntilAsync(() => NativeFixture.ForegroundWindow == editor && NativeFixture.FocusedWindow(editor) == first,
                "foreground test editor with first field focused", cancellationToken);

            var target = TargetSnapshot.Capture(editor, first) ?? throw new InvalidOperationException("No target snapshot for the test editor.");
            var selected = await target.ReadSelectionAsync(cancellationToken);
            Require(selected == Selection, $"UI Automation reads the seeded English and Chinese selection (received {selected?.Length ?? 0} characters)");
            if (overlay is not null) await VerifyOverlayAsync(overlay, editor, first, cancellationToken);

            Require(await target.DeliverAsync(SingleLine, cancellationToken) == TextDeliveryResult.Delivered,
                "SendInput accepted the Unicode sequence");
            await WaitUntilAsync(() => NativeFixture.ReadFixtureText(first) == InitialText.Replace(Selection, SingleLine, StringComparison.Ordinal),
                "SendInput replaced the seeded selection with the exact English and Chinese text", cancellationToken);
            NativeFixture.RequestReset(editor);
            await WaitUntilAsync(() => NativeFixture.ReadFixtureText(first) == InitialText, "the fixture restored the seeded text and selection", cancellationToken);

            Require(await target.DeliverAsync(Inserted, cancellationToken) == TextDeliveryResult.Delivered,
                "native edit accepted the multi-line replacement");
            var expected = InitialText.Replace(Selection, Inserted.ReplaceLineEndings("\r\n"), StringComparison.Ordinal);
            var actual = NativeFixture.ReadFixtureText(first);
            for (var attempt = 0; attempt < 40 && actual != expected; attempt++)
            {
                await Task.Delay(50, cancellationToken);
                actual = NativeFixture.ReadFixtureText(first);
            }
            Require(actual == expected, $"the edited value contains the exact replacement (received {System.Text.Json.JsonSerializer.Serialize(actual)})");

            NativeFixture.RequestSecondField(editor);
            await WaitUntilAsync(() => NativeFixture.FocusedWindow(editor) == second, "focus changed to the second fixture field", cancellationToken);
            Require(await target.DeliverAsync("DO NOT INSERT", cancellationToken) == TextDeliveryResult.FocusChanged,
                "delivery rejects a change of focused controls in the same window");
            Require(await target.ReadSelectionAsync(cancellationToken) is null, "selection is unavailable after focus changes");
            Require(NativeFixture.ReadFixtureText(first) == expected && NativeFixture.ReadFixtureText(second) == "Untouched",
                "neither fixture field changes after rejected delivery");
        }
        finally
        {
            if (editor != 0 && NativeFixture.BelongsTo(editor, fixture.Id))
            {
                if (NativeFixture.ForegroundWindow == editor && precedingWindow != 0) NativeFixture.RequestForeground(precedingWindow);
                NativeFixture.RequestClose(editor);
            }
            if (!fixture.WaitForExit(2000)) fixture.Kill();
        }
    }

    private static async Task VerifyOverlayAsync(StatusOverlay overlay, nint editor, nint first, CancellationToken cancellationToken)
    {
        var label = ReadOverlayField<TextBlock>(overlay, "_label");
        var meter = ReadOverlayField<StackPanel>(overlay, "_meter");
        var bars = ReadOverlayField<Rectangle[]>(overlay, "_bars");
        var recording = L10n.Get("Desktop.Recording");
        overlay.Show(recording, listening: true);
        var initialHeight = bars.Max(bar => bar.Height);
        overlay.SetLevel(.65f);
        await Task.Delay(250, cancellationToken);
        var overlayHandle = NativeFixture.FindOwnWindow(L10n.Get("Desktop.OverlayTitle"));
        Require(NativeFixture.IsVisible(overlayHandle), "the recording overlay is visible");
        Require(NativeFixture.ForegroundWindow == editor && NativeFixture.FocusedWindow(editor) == first,
            "the recording overlay opens without activating or changing focus");
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(label);
        Require(peer?.GetName() == recording, $"recording status automation text: {recording}");
        var signalHeight = bars.Max(bar => bar.Height);
        Require(meter.Visibility == Visibility.Visible && signalHeight > initialHeight,
            $"the recording meter responds to a synthetic level ({initialHeight:F1} to {signalHeight:F1} DIPs)");
        var transcribing = L10n.Get("Desktop.Transcribing");
        overlay.Show(transcribing);
        await Task.Delay(150, cancellationToken);
        Require(peer?.GetName() == transcribing && meter.Visibility == Visibility.Collapsed,
            $"recognition status automation text: {transcribing}");
        Require(NativeFixture.ForegroundWindow == editor && NativeFixture.FocusedWindow(editor) == first,
            "the processing overlay keeps the same focus");
        var processingRole = L10n.Get("Desktop.ProcessingRole", "Fixture");
        overlay.Show(processingRole);
        await Task.Delay(150, cancellationToken);
        Require(peer?.GetName() == processingRole && meter.Visibility == Visibility.Collapsed,
            $"role status automation text: {processingRole}");
        overlay.Hide();
        await WaitUntilAsync(() => !NativeFixture.IsVisible(overlayHandle),
            "the overlay hides after the exit animation", cancellationToken);
    }

    private static T ReadOverlayField<T>(StatusOverlay overlay, string name) where T : class =>
        typeof(StatusOverlay).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(overlay) as T
        ?? throw new InvalidOperationException($"Could not find the overlay fixture element {name}.");

    private static async Task WaitUntilAsync(Func<bool> condition, string check, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 40 && !condition(); attempt++)
            await Task.Delay(50, cancellationToken);
        Require(condition(), check);
    }

    private static void Require(bool condition, string check)
    {
        if (!condition) throw new InvalidOperationException(check);
        Console.WriteLine(check);
    }
}
