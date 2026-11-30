using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Threading.Channels;
using LocalTypeless.Core;

namespace LocalTypeless.InputHost;

internal static class Program
{
    private static readonly UTF8Encoding Utf8 = new(false);

    public static int Main(string[] args)
    {
        string? pipeName = null;
        int parentPid = 0;
        nint ownerWindow = 0;
        var noElevate = false;

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--pipe" && i + 1 < args.Length) pipeName = args[++i];
            else if (args[i] == "--parent-pid" && i + 1 < args.Length && int.TryParse(args[++i], out var pid)) parentPid = pid;
            else if (args[i] == "--window" && i + 1 < args.Length && long.TryParse(args[++i], out var hwnd)) ownerWindow = (nint)hwnd;
            else if (args[i] == "--no-elevate") noElevate = true;
        }

        if (string.IsNullOrWhiteSpace(pipeName))
            return 2;

        var elevated = IsProcessElevated();
        if (!elevated && !noElevate)
        {
            if (TryRelaunchElevated(pipeName, parentPid, ownerWindow))
                return 0;
            // User declined UAC or elevation unavailable: fall back cleanly to normal privilege.
        }

        return RunHostAsync(pipeName, parentPid, ownerWindow, elevated).GetAwaiter().GetResult();
    }

    private static bool IsProcessElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static bool TryRelaunchElevated(string pipeName, int parentPid, nint ownerWindow)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
            return false;

        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                Arguments = $"--pipe \"{pipeName}\" --parent-pid {parentPid} --window {(long)ownerWindow} --no-elevate"
            };
            using var elevated = Process.Start(psi);
            return elevated is not null;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    private static async Task<int> RunHostAsync(string pipeName, int parentPid, nint ownerWindow, bool elevated)
    {
        using var cts = new CancellationTokenSource();
        Process? parent = null;
        if (parentPid > 0)
        {
            try
            {
                parent = Process.GetProcessById(parentPid);
                parent.EnableRaisingEvents = true;
                parent.Exited += (_, _) => cts.Cancel();
                if (parent.HasExited) return 0;
            }
            catch
            {
                return 0;
            }
        }

        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(5000, cts.Token).ConfigureAwait(false);

            var outbound = Channel.CreateUnbounded<InputHostEvent>(new UnboundedChannelOptions { SingleReader = true });
            using var reader = new StreamReader(pipe, Utf8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
            using var writer = new StreamWriter(pipe, Utf8, bufferSize: 4096, leaveOpen: true) { AutoFlush = true };

            var writeTask = Task.Run(async () =>
            {
                try
                {
                    await foreach (var evt in outbound.Reader.ReadAllAsync(cts.Token).ConfigureAwait(false))
                    {
                        var line = InputHostProtocol.SerializeEvent(evt);
                        await writer.WriteLineAsync(line.AsMemory(), cts.Token).ConfigureAwait(false);
                    }
                }
                catch { cts.Cancel(); }
            });

            using var engine = new InputHookEngine(ownerWindow, evt => outbound.Writer.TryWrite(evt));
            outbound.Writer.TryWrite(new InputHostEvent("hello", Pid: Environment.ProcessId, IsElevated: elevated));
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(2000, cts.Token).ConfigureAwait(false);
                    ProcessMemory.Trim(aggressive: true);
                }
                catch { }
            });

            var lastActivity = Stopwatch.GetTimestamp();
            var watchdog = Task.Run(async () =>
            {
                try
                {
                    while (!cts.IsCancellationRequested)
                    {
                        await Task.Delay(500, cts.Token).ConfigureAwait(false);
                        if (Stopwatch.GetElapsedTime(Interlocked.Read(ref lastActivity)).TotalMilliseconds > InputHostProtocol.HostReadTimeoutMs)
                        {
                            cts.Cancel();
                            break;
                        }
                    }
                }
                catch { }
            });

            while (!cts.IsCancellationRequested)
            {
                string? line;
                try
                {
                    line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }
                if (line is null) break;

                Interlocked.Exchange(ref lastActivity, Stopwatch.GetTimestamp());
                var cmd = InputHostProtocol.DeserializeCommand(line);
                if (cmd is null) continue;

                switch (cmd.Type)
                {
                    case "ping":
                        outbound.Writer.TryWrite(new InputHostEvent("pong", Revision: engine.EditorInputRevision));
                        break;
                    case "sync":
                        engine.ApplySync(cmd);
                        break;
                    case "reinstall":
                        engine.RequestReinstall();
                        break;
                    case "shutdown":
                        cts.Cancel();
                        return 0;
                }
            }

            cts.Cancel();
            outbound.Writer.TryComplete();
            await Task.WhenAny(writeTask, Task.Delay(500)).ConfigureAwait(false);
            return 0;
        }
        catch
        {
            return 1;
        }
        finally
        {
            parent?.Dispose();
        }
    }
}
