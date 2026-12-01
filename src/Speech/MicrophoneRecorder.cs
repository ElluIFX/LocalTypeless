using System.Buffers.Binary;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using LocalTypeless.Core;

namespace LocalTypeless.Speech;

public sealed record RecordingDevice(string Id, string Name);

public sealed class MicrophoneRecorder : IDisposable
{
    private readonly object _gate = new();
    private WasapiCapture? _input;
    private MemoryStream? _audio;
    private TaskCompletionSource<float[]>? _completion;
    private bool _stopRequested;
    private bool _disposed;

    public event Action<float>? LevelChanged;
    public event Action? CaptureEnded;

    public bool IsCapturing
    {
        get { lock (_gate) return _input is not null; }
    }

    public static IReadOnlyList<RecordingDevice> GetDevices()
    {
        using var enumerator = new MMDeviceEnumerator();
        var devices = new List<RecordingDevice>();
        foreach (var endpoint in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            using (endpoint) devices.Add(new RecordingDevice(endpoint.ID, endpoint.FriendlyName));
        }
        return devices;
    }

    public void Start(string? deviceId)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_input is not null)
            {
                throw new InvalidOperationException(L10n.Get("Core.MicrophoneAlreadyActive"));
            }

            using var enumerator = new MMDeviceEnumerator();
            using var device = string.IsNullOrWhiteSpace(deviceId)
                ? enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia)
                : enumerator.GetDevice(deviceId);
            if (device.State != DeviceState.Active)
                throw new InvalidOperationException(L10n.Get("Desktop.MicrophoneDisconnected"));
            var input = new WasapiCapture(device, useEventSync: true, audioBufferMillisecondsLength: 40)
                { WaveFormat = new WaveFormat(16000, 16, 1) };
            _input = input;
            _audio = new MemoryStream();
            _completion = new TaskCompletionSource<float[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            _stopRequested = false;
            input.DataAvailable += OnDataAvailable;
            input.RecordingStopped += OnRecordingStopped;
            try
            {
                input.StartRecording();
            }
            catch
            {
                DetachCapture()?.Dispose();
                _completion = null;
                throw;
            }
        }
    }

    public Task<float[]> StopAsync()
    {
        lock (_gate)
        {
            if (_input is not null && !_stopRequested)
            {
                _stopRequested = true;
                _input.StopRecording();
            }
            return _completion?.Task ?? Task.FromResult(Array.Empty<float>());
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs args)
    {
        double energy = 0;
        lock (_gate)
        {
            if (sender != _input || _audio is null)
            {
                return;
            }

            _audio.Write(args.Buffer, 0, args.BytesRecorded);
            for (var offset = 0; offset + 1 < args.BytesRecorded; offset += 2)
            {
                var sample = BinaryPrimitives.ReadInt16LittleEndian(args.Buffer.AsSpan(offset, 2)) / 32768.0;
                energy += sample * sample;
            }
        }

        var rms = Math.Sqrt(energy / Math.Max(1, args.BytesRecorded / 2));
        LevelChanged?.Invoke((float)Math.Min(1, rms * 4));
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs args)
    {
        WasapiCapture? input;
        bool unexpected;
        lock (_gate)
        {
            if (sender != _input || _audio is null)
            {
                return;
            }

            unexpected = !_stopRequested;
            if (args.Exception is not null || unexpected)
            {
                _completion?.TrySetException(args.Exception ??
                    new InvalidOperationException(L10n.Get("Desktop.MicrophoneDisconnected")));
            }
            else
            {
                var bytes = _audio.GetBuffer().AsSpan(0, (int)_audio.Length);
                var samples = new float[bytes.Length / 2];
                for (var index = 0; index < samples.Length; index++)
                {
                    samples[index] = BinaryPrimitives.ReadInt16LittleEndian(bytes.Slice(index * 2, 2)) / 32768f;
                }
                _completion?.TrySetResult(samples);
            }

            input = DetachCapture();
        }
        if (input is not null) _ = Task.Run(input.Dispose);
        if (unexpected) CaptureEnded?.Invoke();
    }

    private WasapiCapture? DetachCapture()
    {
        var input = _input;
        if (input is not null)
        {
            input.DataAvailable -= OnDataAvailable;
            input.RecordingStopped -= OnRecordingStopped;
            _input = null;
        }
        _audio?.Dispose();
        _audio = null;
        return input;
    }

    public void Dispose()
    {
        WasapiCapture? input;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _completion?.TrySetCanceled();
            input = DetachCapture();
        }
        input?.Dispose();
    }
}
