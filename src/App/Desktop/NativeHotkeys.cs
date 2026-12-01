using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using LocalTypeless.Core;
using LocalTypeless.InputHost;

namespace LocalTypeless.Desktop;

public sealed class NativeHotkeys : IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly nint _window;
    private readonly WindowSubclass _subclass;
    private readonly InputHostSupervisor? _inputHost;
    private readonly InputHookEngine? _standaloneEngine;
    private InputHostCommand _configuration = new("sync", Bindings: [],
        HoldThresholdMilliseconds: AppSettings.DefaultHoldThresholdMilliseconds, IsSuspended: false, CancelEnabled: false);
    private long _editorInputRevision;
    private volatile bool _disposed;

    public NativeHotkeys(nint hwnd)
    {
        if (hwnd == 0) throw new ArgumentException("A window handle is required.", nameof(hwnd));
        _window = hwnd;
        _dispatcher = DispatcherQueue.GetForCurrentThread() ?? throw new InvalidOperationException("A dispatcher queue is required.");

        var hostExe = Path.Combine(AppContext.BaseDirectory, "LocalTypeless.InputHost.exe");
        if (File.Exists(hostExe))
            _inputHost = new InputHostSupervisor(hostExe, hwnd, () => Volatile.Read(ref _configuration), HandleHostEvent);
        else
            _standaloneEngine = new InputHookEngine(hwnd, HandleHostEvent);

        _subclass = new WindowSubclass(hwnd, (message, wParam, _) =>
        {
            if ((message == 0x0218 && wParam == 18) || (message == 0x02B1 && wParam == 8))
                Send(new InputHostCommand("reinstall"));
            return null;
        });
        if (!WTSRegisterSessionNotification(hwnd, 0))
            DiagnosticLog.Write("shortcuts.session-notification", Marshal.GetLastWin32Error().ToString());
    }

    public event Action<InputHostAction, int, long>? RecordingAction;
    public event Action<int>? BindingRejected;
    public event Action<uint, bool>? CaptureEdge;
    public event Action<bool>? AvailabilityChanged;
    public event Action? InputReset;
    internal long EditorInputRevision => Interlocked.Read(ref _editorInputRevision);

    public bool IsSuspended
    {
        get => Volatile.Read(ref _configuration).IsSuspended == true;
        set
        {
            var configuration = Volatile.Read(ref _configuration);
            if (configuration.IsSuspended == value) return;
            Volatile.Write(ref _configuration, configuration with { IsSuspended = value });
            Send(new InputHostCommand("sync", IsSuspended: value));
        }
    }

    public void Configure(InputHostBindingDto[] bindings, int holdThresholdMilliseconds)
    {
        var configuration = Volatile.Read(ref _configuration);
        if (configuration.HoldThresholdMilliseconds == holdThresholdMilliseconds &&
            configuration.Bindings is { } previous && previous.SequenceEqual(bindings)) return;
        Volatile.Write(ref _configuration, configuration with
        {
            Bindings = bindings,
            HoldThresholdMilliseconds = holdThresholdMilliseconds
        });
        Send(new InputHostCommand("sync", Bindings: bindings, HoldThresholdMilliseconds: holdThresholdMilliseconds));
    }

    public void SetCancelEnabled(bool enabled)
    {
        var configuration = Volatile.Read(ref _configuration);
        if (configuration.CancelEnabled == enabled) return;
        Volatile.Write(ref _configuration, configuration with { CancelEnabled = enabled });
        Send(new InputHostCommand("sync", CancelEnabled: enabled));
    }

    public void CompleteRecording(int id, long timestamp) =>
        Send(new InputHostCommand("recordingEnded", Id: id, Timestamp: timestamp));

    private void Send(InputHostCommand command)
    {
        if (_inputHost is not null) _inputHost.Send(command);
        else _standaloneEngine?.ApplyCommand(command);
    }

    private void HandleHostEvent(InputHostEvent evt)
    {
        if (_disposed) return;
        if (evt.Type is "pong" or "editorInputRevision")
        {
            if (evt.Revision > 0) Interlocked.Exchange(ref _editorInputRevision, evt.Revision);
            return;
        }
        if (evt.Type == "inputReset") Interlocked.Increment(ref _editorInputRevision);
        _dispatcher.TryEnqueue(DispatcherQueuePriority.High, () =>
        {
            if (_disposed) return;
            switch (evt.Type)
            {
                case "recordingAction" when evt.Action is { } action:
                    RecordingAction?.Invoke(action, evt.Id, evt.Timestamp);
                    break;
                case "bindingRejected":
                    BindingRejected?.Invoke(evt.Id);
                    break;
                case "captureEdge":
                    if (IsSuspended) CaptureEdge?.Invoke(evt.Key, evt.Down);
                    break;
                case "availabilityChanged":
                    AvailabilityChanged?.Invoke(evt.Available);
                    break;
                case "inputReset":
                    InputReset?.Invoke();
                    break;
            }
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        WTSUnRegisterSessionNotification(_window);
        _subclass.Dispose();
        _inputHost?.Dispose();
        _standaloneEngine?.Dispose();
    }

    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSRegisterSessionNotification(nint window, uint flags);
    [DllImport("wtsapi32.dll")] private static extern bool WTSUnRegisterSessionNotification(nint window);
}
