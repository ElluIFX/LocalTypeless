using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace LocalTypeless.Desktop;

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
internal sealed class PlaybackMuteScope(DispatcherQueue dispatcher) : IDisposable, IMMNotificationClient
{
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly Dictionary<string, MutedOutput?> _outputs = new(StringComparer.OrdinalIgnoreCase);
    private bool _watchingDevices;
    private bool _disposed;

    public static PlaybackMuteScope? Start(DispatcherQueue dispatcher)
    {
        PlaybackMuteScope scope;
        try { scope = new(dispatcher); }
        catch (Exception exception)
        {
            DiagnosticLog.Failure("dictation.playback-mute", exception);
            return null;
        }

        try
        {
            Marshal.ThrowExceptionForHR(scope._enumerator.RegisterEndpointNotificationCallback(scope));
            scope._watchingDevices = true;
        }
        catch (Exception exception) { DiagnosticLog.Failure("dictation.playback-devices", exception); }

        scope.RefreshOutputs();
        return scope;
    }

    private void RefreshOutputs()
    {
        if (_disposed) return;
        try
        {
            foreach (var device in _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                MuteOutput(device);
        }
        catch (Exception exception) { DiagnosticLog.Failure("dictation.playback-devices", exception); }
    }

    private void MuteOutput(MMDevice device)
    {
        AudioEndpointVolume? volume = null;
        bool retained = false;
        try
        {
            var id = device.ID;
            if (_outputs.ContainsKey(id)) return;

            volume = device.AudioEndpointVolume;
            if (volume.Mute)
            {
                _outputs.Add(id, null);
                return;
            }

            var output = new MutedOutput(device, volume);
            output.Mute();
            _outputs.Add(id, output);
            retained = true;
        }
        catch (Exception exception) { DiagnosticLog.Failure("dictation.playback-mute", exception); }
        finally
        {
            if (!retained) ReleaseDevice(device, volume);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_watchingDevices)
        {
            try { Marshal.ThrowExceptionForHR(_enumerator.UnregisterEndpointNotificationCallback(this)); }
            catch (Exception exception) { DiagnosticLog.Failure("dictation.playback-devices", exception); }
        }

        foreach (var (id, output) in _outputs)
        {
            if (output is null) continue;
            try
            {
                output.StopWatching();
                if (!output.WasUnmuted)
                    RestoreOutput(id, output.Volume);
            }
            catch (Exception exception) { DiagnosticLog.Failure("dictation.playback-restore", exception); }
            finally { ReleaseDevice(output.Device, output.Volume); }
        }
        _outputs.Clear();
        try { _enumerator.Dispose(); }
        catch (Exception exception) { DiagnosticLog.Failure("dictation.playback-devices", exception); }
    }

    private void RestoreOutput(string id, AudioEndpointVolume originalVolume)
    {
        try
        {
            if (originalVolume.Mute) originalVolume.Mute = false;
        }
        catch (COMException)
        {
            // Reopen the endpoint if a device change invalidated the original volume control.
            var device = _enumerator.GetDevice(id);
            AudioEndpointVolume? volume = null;
            try
            {
                volume = device.AudioEndpointVolume;
                if (volume.Mute) volume.Mute = false;
            }
            finally { ReleaseDevice(device, volume); }
        }
    }

    private static void ReleaseDevice(MMDevice device, AudioEndpointVolume? volume)
    {
        try { device.Dispose(); }
        catch (Exception exception)
        {
            // NAudio's finalizers repeat the same COM teardown if disposal fails.
            GC.SuppressFinalize(device);
            if (volume is not null) GC.SuppressFinalize(volume);
            DiagnosticLog.Failure("dictation.playback-devices", exception);
        }
    }

    void IMMNotificationClient.OnDeviceStateChanged(string deviceId, DeviceState newState)
    {
        if (newState == DeviceState.Active) dispatcher.TryEnqueue(RefreshOutputs);
    }

    void IMMNotificationClient.OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        if (flow == DataFlow.Render) dispatcher.TryEnqueue(RefreshOutputs);
    }

    void IMMNotificationClient.OnDeviceAdded(string deviceId) => dispatcher.TryEnqueue(RefreshOutputs);
    void IMMNotificationClient.OnDeviceRemoved(string deviceId) { }
    void IMMNotificationClient.OnPropertyValueChanged(string deviceId, PropertyKey key) { }

    private sealed class MutedOutput(MMDevice device, AudioEndpointVolume volume)
    {
        private readonly Guid _context = Guid.NewGuid();
        private int _wasUnmuted;

        public MMDevice Device { get; } = device;
        public AudioEndpointVolume Volume { get; } = volume;
        public bool WasUnmuted => Volatile.Read(ref _wasUnmuted) != 0;

        public void Mute()
        {
            Volume.NotificationGuid = _context;
            Volume.OnVolumeNotification += OnVolumeNotification;
            try { Volume.Mute = true; }
            catch
            {
                StopWatching();
                throw;
            }
        }

        public void StopWatching() => Volume.OnVolumeNotification -= OnVolumeNotification;

        private void OnVolumeNotification(AudioVolumeNotificationData notification)
        {
            if (notification.EventContext != _context && !notification.Muted)
                Volatile.Write(ref _wasUnmuted, 1);
        }
    }
}
