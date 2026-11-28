using System.Buffers.Binary;
using NAudio.Wave;
using OpenTypeless.Core;

namespace OpenTypeless.Speech;

public sealed class MicrophoneRecorder : IDisposable
{
    private readonly object _gate = new();
    private WaveInEvent? _input;
    private MemoryStream? _audio;
    private TaskCompletionSource<float[]>? _completion;
    private bool _stopRequested;
    private bool _disposed;

    public event Action<float>? LevelChanged;

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_input is not null)
            {
                throw new InvalidOperationException(L10n.Get("Core.MicrophoneAlreadyActive"));
            }

            var input = new WaveInEvent { WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 40 };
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
                ReleaseCapture();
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
        lock (_gate)
        {
            if (sender != _input || _audio is null)
            {
                return;
            }

            if (args.Exception is not null)
            {
                _completion?.TrySetException(args.Exception);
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

            ReleaseCapture();
        }
    }

    private void ReleaseCapture()
    {
        if (_input is not null)
        {
            _input.DataAvailable -= OnDataAvailable;
            _input.RecordingStopped -= OnRecordingStopped;
            _input.Dispose();
            _input = null;
        }
        _audio?.Dispose();
        _audio = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _completion?.TrySetCanceled();
            ReleaseCapture();
        }
    }
}
