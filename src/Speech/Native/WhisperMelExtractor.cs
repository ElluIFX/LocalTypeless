using System.Numerics;

namespace LocalTypeless.Speech.Native;

internal sealed class WhisperMelExtractor
{
    private const int SampleRate = 16000;
    private const int NFft = 400;
    private const int HopLength = 160;
    private const int NMels = 128;
    private const int NFreqs = NFft / 2 + 1; // 201

    private readonly float[] _window;
    private readonly float[] _melFilters; // [NMels * NFreqs]

    public WhisperMelExtractor()
    {
        _window = new float[NFft];
        for (var n = 0; n < NFft; n++)
            _window[n] = (float)(0.5 - 0.5 * Math.Cos(2.0 * Math.PI * n / NFft));

        _melFilters = BuildSlaneyMelFilters();
    }

    /// <summary>
    /// Computes Whisper 128-dim log-mel spectrogram in [NMels, T] row-major layout.
    /// </summary>
    public (float[] Data, int Frames) Extract(ReadOnlySpan<float> audio)
    {
        var padLen = NFft / 2;
        var padded = new float[audio.Length + 2 * padLen];

        // Reflect padding matching np.pad(audio, pad_len, mode='reflect')
        audio.CopyTo(padded.AsSpan(padLen));
        if (audio.Length > 1)
        {
            for (var i = 0; i < padLen; i++)
            {
                var leftSrc = Math.Min(padLen - i, audio.Length - 1);
                padded[i] = audio[leftSrc];
                var rightSrc = Math.Max(0, audio.Length - 2 - i);
                padded[padLen + audio.Length + i] = audio[rightSrc];
            }
        }

        var numFrames = 1 + (padded.Length - NFft) / HopLength;
        var outFrames = audio.Length / HopLength;
        var framesToCompute = Math.Min(numFrames, outFrames);
        if (framesToCompute <= 0)
            return ([], 0);

        var melSpec = new float[NMels * framesToCompute];

        Parallel.For(0, framesToCompute, frame =>
        {
            Span<float> windowed = stackalloc float[NFft];
            var start = frame * HopLength;
            for (var n = 0; n < NFft; n++)
                windowed[n] = padded[start + n] * _window[n];

            Span<float> power = stackalloc float[NFreqs];
            Fft400.ComputePowerSpectrum(windowed, power);

            for (var m = 0; m < NMels; m++)
            {
                var val = DotSimd(power, _melFilters.AsSpan(m * NFreqs, NFreqs));
                melSpec[m * framesToCompute + frame] = MathF.Log10(MathF.Max(val, 1e-10f));
            }
        });

        var maxVal = float.NegativeInfinity;
        for (var i = 0; i < melSpec.Length; i++)
        {
            if (melSpec[i] > maxVal) maxVal = melSpec[i];
        }
        var floor = maxVal - 8.0f;
        for (var i = 0; i < melSpec.Length; i++)
        {
            var v = melSpec[i] < floor ? floor : melSpec[i];
            melSpec[i] = (v + 4.0f) * 0.25f;
        }

        return (melSpec, framesToCompute);
    }

    private static float DotSimd(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var i = 0;
        var acc = Vector<float>.Zero;
        var step = Vector<float>.Count;
        var limit = a.Length - step;
        for (; i <= limit; i += step)
            acc += new Vector<float>(a.Slice(i, step)) * new Vector<float>(b.Slice(i, step));

        var sum = Vector.Sum(acc);
        for (; i < a.Length; i++)
            sum += a[i] * b[i];
        return sum;
    }

    private static float[] BuildSlaneyMelFilters()
    {
        static double HzToMel(double freq)
        {
            const double fSp = 200.0 / 3.0;
            const double minLogHz = 1000.0;
            var minLogMel = minLogHz / fSp;
            var logStep = Math.Log(6.4) / 27.0;
            return freq >= minLogHz
                ? minLogMel + Math.Log(freq / minLogHz) / logStep
                : freq / fSp;
        }

        static double MelToHz(double mel)
        {
            const double fSp = 200.0 / 3.0;
            const double minLogHz = 1000.0;
            var minLogMel = minLogHz / fSp;
            var logStep = Math.Log(6.4) / 27.0;
            return mel >= minLogMel
                ? minLogHz * Math.Exp(logStep * (mel - minLogMel))
                : fSp * mel;
        }

        var allFreqs = new double[NFreqs];
        for (var i = 0; i < NFreqs; i++)
            allFreqs[i] = (SampleRate / 2.0) * i / (NFreqs - 1);

        var mMin = HzToMel(0.0);
        var mMax = HzToMel(8000.0);
        var fPts = new double[NMels + 2];
        for (var i = 0; i < NMels + 2; i++)
        {
            var mel = mMin + (mMax - mMin) * i / (NMels + 1);
            fPts[i] = MelToHz(mel);
        }

        var filters = new float[NMels * NFreqs];
        for (var m = 0; m < NMels; m++)
        {
            var left = fPts[m];
            var center = fPts[m + 1];
            var right = fPts[m + 2];
            var enorm = 2.0 / (right - left);
            var row = m * NFreqs;
            for (var k = 0; k < NFreqs; k++)
            {
                var f = allFreqs[k];
                var down = (f - left) / (center - left);
                var up = (right - f) / (right - center);
                var w = Math.Max(0.0, Math.Min(down, up)) * enorm;
                filters[row + k] = (float)w;
            }
        }
        return filters;
    }
}
