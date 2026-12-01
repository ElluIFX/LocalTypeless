using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LocalTypeless.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace LocalTypeless.Speech;

public readonly record struct LiveAudioFrame(long StartSample, float[] Samples, float MicrophoneLevel = 0, float SystemLevel = 0);

public static class LiveAudioCapture
{
    public const int SampleRate = 16000;
    public const int FrameSamples = 320;
    private const int CaptureDelaySamples = SampleRate / 5;
    private const int BufferSamples = 2 * SampleRate;

    public static async IAsyncEnumerable<LiveAudioFrame> ReadAsync(LiveAudioSource source, string? microphoneId,
        CancellationToken stopCapture, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var devices = new MMDeviceEnumerator();
        using var microphone = source == LiveAudioSource.System ? null : new TimedInput(
            string.IsNullOrWhiteSpace(microphoneId) ? devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia) :
                devices.GetDevice(microphoneId), loopback: false);
        using var system = source == LiveAudioSource.Microphone ? null :
            new TimedInput(devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia), loopback: true);

        var epoch = Stopwatch.GetTimestamp();
        var epochTicks = epoch * (TimeSpan.TicksPerSecond / (double)Stopwatch.Frequency);
        long cursor = 0;
        microphone?.Start();
        system?.Start();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stopping = stopCapture.IsCancellationRequested;
            var elapsed = (long)(Stopwatch.GetElapsedTime(epoch).TotalSeconds * SampleRate);
            microphone?.ReadPackets(epochTicks, elapsed);
            system?.ReadPackets(epochTicks, elapsed);
            var through = stopping ? elapsed : elapsed - CaptureDelaySamples;
            if (through - cursor > BufferSamples - FrameSamples)
                throw new IOException(L10n.Get("Desktop.LiveAudioInterrupted"));

            while (cursor < through && (stopping || through - cursor >= FrameSamples))
            {
                var count = (int)Math.Min(FrameSamples, through - cursor);
                yield return Mix(microphone, system, cursor, count);
                cursor += count;
            }
            if (stopping) yield break;
            await Task.Delay(15, stopCapture).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static LiveAudioFrame Mix(TimedInput? microphone, TimedInput? system, long start, int count)
    {
        var samples = new float[count];
        double microphoneEnergy = 0;
        double systemEnergy = 0;
        for (var i = 0; i < count; i++)
        {
            var position = start + i;
            var mic = microphone?.SampleAt(position) ?? 0;
            var playback = system?.SampleAt(position) ?? 0;
            microphoneEnergy += mic * mic;
            systemEnergy += playback * playback;
            samples[i] = Math.Clamp(mic + playback, -1f, 1f);
        }
        return new(start, samples, Level(microphoneEnergy, count), Level(systemEnergy, count));
    }

    private static float Level(double energy, int samples) => (float)Math.Min(1, Math.Sqrt(energy / samples) * 4);

    private sealed class TimedInput : IDisposable
    {
        private readonly MMDevice _device;
        private readonly AudioClient _client;
        private readonly AudioCaptureClient _capture;
        private readonly float[] _samples = new float[BufferSamples];
        private readonly long[] _positions = new long[BufferSamples];
        private float[] _packet = [];
        private long _nextSample;
        private bool _started;

        public TimedInput(MMDevice device, bool loopback)
        {
            _device = device;
            AudioClient? client = null;
            try
            {
                client = device.AudioClient;
                var flags = AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality;
                if (loopback) flags |= AudioClientStreamFlags.Loopback;
                client.Initialize(AudioClientShareMode.Shared, flags, TimeSpan.FromMilliseconds(100).Ticks, 0,
                    WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 1), Guid.Empty);
                _capture = client.AudioCaptureClient;
                _client = client;
            }
            catch
            {
                client?.Dispose();
                device.Dispose();
                throw;
            }
        }

        public void Start()
        {
            _client.Start();
            _started = true;
        }

        public float SampleAt(long position)
        {
            var index = (int)(position % BufferSamples);
            return _positions[index] == position ? _samples[index] : 0;
        }

        public void ReadPackets(double epochTicks, long elapsed)
        {
            while (_capture.GetNextPacketSize() > 0)
            {
                var buffer = _capture.GetBuffer(out var count, out var flags, out _, out var qpcTicks);
                try
                {
                    // WASAPI gives both endpoints' packet positions on the same QPC clock, in 100 ns units.
                    var start = (long)Math.Round((qpcTicks - epochTicks) * SampleRate / TimeSpan.TicksPerSecond);
                    if (qpcTicks == 0 || flags.HasFlag(AudioClientBufferFlags.TimestampError))
                        start = Math.Max(_nextSample, elapsed - count);
                    else if (!flags.HasFlag(AudioClientBufferFlags.DataDiscontinuity) && Math.Abs(start - _nextSample) <= 2)
                        start = _nextSample;
                    _nextSample = start + count;

                    var silent = flags.HasFlag(AudioClientBufferFlags.Silent);
                    if (!silent)
                    {
                        if (_packet.Length < count) _packet = new float[count];
                        Marshal.Copy(buffer, _packet, 0, count);
                    }
                    for (var i = (int)Math.Clamp(-start, 0, count); i < count; i++)
                    {
                        var position = start + i;
                        var slot = (int)(position % BufferSamples);
                        var sample = silent ? 0 : _packet[i];
                        _samples[slot] = float.IsFinite(sample) ? sample : 0;
                        _positions[slot] = position;
                    }
                }
                finally { _capture.ReleaseBuffer(count); }
            }
        }

        public void Dispose()
        {
            try
            {
                if (_started) _client.Stop();
            }
            finally
            {
                _client.Dispose();
                _device.Dispose();
            }
        }
    }
}
