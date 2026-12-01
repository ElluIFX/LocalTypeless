using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading.Channels;
using LocalTypeless.Core;

namespace LocalTypeless.Desktop;

internal sealed class InputHostSupervisor : IDisposable
{
    private static readonly UTF8Encoding Utf8 = new(false);

    private readonly string _hostExePath;
    private readonly nint _ownerWindow;
    private readonly string _pipeName;
    private readonly Func<InputHostCommand> _buildSyncCommand;
    private readonly Action<InputHostEvent> _onEvent;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Channel<InputHostCommand> _outbound = Channel.CreateUnbounded<InputHostCommand>(
        new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _supervisorTask;

    private int _hostPid;
    private bool _elevationAttempted;
    private bool _wasElevated;
    private int _disposed;

    public bool IsElevated => _wasElevated;

    public InputHostSupervisor(
        string hostExePath,
        nint ownerWindow,
        Func<InputHostCommand> buildSyncCommand,
        Action<InputHostEvent> onEvent)
    {
        _hostExePath = hostExePath;
        _ownerWindow = ownerWindow;
        _pipeName = InputHostProtocol.GetPipeName(Process.GetCurrentProcess().SessionId, Environment.ProcessId);
        _buildSyncCommand = buildSyncCommand;
        _onEvent = onEvent;
        _supervisorTask = Task.Run(SuperviseLoopAsync);
    }

    public void Send(InputHostCommand command) => _outbound.Writer.TryWrite(command);

    private async Task SuperviseLoopAsync()
    {
        var token = _shutdown.Token;
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = CreateSecurePipeServer(_pipeName);
                var allowElevate = !_elevationAttempted || _wasElevated;
                _elevationAttempted = true;
                LaunchHostProcess(allowElevate);

                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                connectCts.CancelAfter(TimeSpan.FromSeconds(15));
                await pipe.WaitForConnectionAsync(connectCts.Token).ConfigureAwait(false);

                DiagnosticLog.Write("input-host", "connected");
                await RunSessionAsync(pipe, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write("input-host.recover", ex.Message);
            }
            finally
            {
                pipe?.Dispose();
                if (!token.IsCancellationRequested)
                {
                    KillTrackedHost();
                    try { await Task.Delay(500, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                }
            }
        }
    }

    private async Task RunSessionAsync(NamedPipeServerStream pipe, CancellationToken shutdownToken)
    {
        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
        var token = sessionCts.Token;

        using var reader = new StreamReader(pipe, Utf8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        using var writer = new StreamWriter(pipe, Utf8, bufferSize: 4096, leaveOpen: true) { AutoFlush = true };

        var writeGate = new SemaphoreSlim(1, 1);
        async Task WriteCommandAsync(InputHostCommand cmd, CancellationToken ct)
        {
            await writeGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var json = InputHostProtocol.SerializeCommand(cmd);
                await writer.WriteLineAsync(json.AsMemory(), ct).ConfigureAwait(false);
            }
            finally
            {
                writeGate.Release();
            }
        }

        // Immediately sync all bindings upon connection
        await WriteCommandAsync(_buildSyncCommand(), token).ConfigureAwait(false);

        var writerTask = Task.Run(async () =>
        {
            try
            {
                await foreach (var cmd in _outbound.Reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    await WriteCommandAsync(cmd, token).ConfigureAwait(false);
                }
            }
            catch { sessionCts.Cancel(); }
        });

        var missedHeartbeats = 0;
        var lastPong = Stopwatch.GetTimestamp();

        var heartbeatTask = Task.Run(async () =>
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(InputHostProtocol.HeartbeatIntervalMs, token).ConfigureAwait(false);
                    var elapsedMs = Stopwatch.GetElapsedTime(Interlocked.Read(ref lastPong)).TotalMilliseconds;
                    if (elapsedMs > InputHostProtocol.HeartbeatIntervalMs * 1.5)
                    {
                        missedHeartbeats++;
                        if (missedHeartbeats >= InputHostProtocol.MissedHeartbeatsLimit)
                        {
                            DiagnosticLog.Write("input-host.heartbeat", "timeout");
                            sessionCts.Cancel();
                            break;
                        }
                    }
                    else
                    {
                        missedHeartbeats = 0;
                    }
                    await WriteCommandAsync(new InputHostCommand("ping"), token).ConfigureAwait(false);
                }
            }
            catch { sessionCts.Cancel(); }
        });

        try
        {
            while (!token.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                if (line is null) break;

                var evt = InputHostProtocol.DeserializeEvent(line);
                if (evt is null) continue;

                Interlocked.Exchange(ref lastPong, Stopwatch.GetTimestamp());
                if (evt.Type == "hello")
                {
                    Interlocked.Exchange(ref _hostPid, evt.Pid);
                    _wasElevated = evt.IsElevated;
                    DiagnosticLog.Write("input-host.hello", $"pid={evt.Pid} elevated={evt.IsElevated}");
                    continue;
                }
                if (evt.Type == "pong")
                {
                    _onEvent(evt);
                    continue;
                }
                _onEvent(evt);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        finally
        {
            if (!shutdownToken.IsCancellationRequested) _onEvent(new InputHostEvent("inputReset"));
            else if (pipe.IsConnected)
            {
                try
                {
                    using var byeCts = new CancellationTokenSource(300);
                    await WriteCommandAsync(new InputHostCommand("shutdown"), byeCts.Token).ConfigureAwait(false);
                }
                catch { }
            }
            sessionCts.Cancel();
            await Task.WhenAny(Task.WhenAll(writerTask, heartbeatTask), Task.Delay(500)).ConfigureAwait(false);
            writeGate.Dispose();
        }
    }

    private void LaunchHostProcess(bool allowElevate)
    {
        var args = $"--pipe \"{_pipeName}\" --parent-pid {Environment.ProcessId} --window {(long)_ownerWindow}" +
            (allowElevate ? "" : " --no-elevate");
        var psi = new ProcessStartInfo(_hostExePath, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(_hostExePath) ?? AppContext.BaseDirectory
        };
        using var proc = Process.Start(psi);
        if (proc is not null)
            Interlocked.Exchange(ref _hostPid, proc.Id);
    }

    private void KillTrackedHost()
    {
        var pid = Interlocked.Exchange(ref _hostPid, 0);
        if (pid <= 0) return;
        try
        {
            using var proc = Process.GetProcessById(pid);
            if (!proc.HasExited)
                proc.Kill(entireProcessTree: true);
        }
        catch { }
    }

    private static NamedPipeServerStream CreateSecurePipeServer(string pipeName)
    {
        var security = new PipeSecurity();
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is { } userSid)
        {
            security.AddAccessRule(new PipeAccessRule(
                userSid,
                PipeAccessRights.FullControl,
                AccessControlType.Allow));
        }

        return NamedPipeServerStreamAcl.Create(
            pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 4096,
            outBufferSize: 4096,
            security);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _shutdown.Cancel();
        _outbound.Writer.TryComplete();
        try { _supervisorTask.Wait(1500); } catch { }
        KillTrackedHost();
        _shutdown.Dispose();
    }
}
