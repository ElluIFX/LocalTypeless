using System.Numerics;

namespace LocalTypeless.Speech.Native;

/// <summary>
/// 80-dim HTK Mel + LFR (m=7, n=6 -> 560-dim) feature extractor shared by SenseVoice and Fun-ASR-Nano.
/// Matches sensevoice_onnx/inference/audio.py NumPyMelExtractor.
/// </summary>
internal sealed class KaldiFbankExtractor
{
    private const int SampleRate = 16000;
    private const int NFft = 400;
    private const int HopLength = 160;
    private const int NMels = 80;
    private const int NFreqs = NFft / 2 + 1; // 201
    private const float PreEmphasis = 0.97f;
    private const int LfrM = 7;
    private const int LfrN = 6;

    private readonly float[] _window;
    private readonly float[] _melFilters; // [NMels * NFreqs]

    public KaldiFbankExtractor()
    {
        _window = new float[NFft];
        for (var n = 0; n < NFft; n++)
            _window[n] = (float)(0.54 - 0.46 * Math.Cos(2.0 * Math.PI * n / NFft));

        _melFilters = BuildHtkMelFilters();
    }

    public (float[] Data, int LfrFrames) ExtractLfr(ReadOnlySpan<float> audio)
    {
        if (audio.Length == 0) return ([], 0);

        // Mean removal + pre-emphasis
        double sum = 0;
        for (var i = 0; i < audio.Length; i++) sum += audio[i];
        var mean = (float)(sum / audio.Length);

        var half = NFft / 2;
        var padded = new float[audio.Length + 2 * half];
        var prev = audio[0] - mean;
        padded[half] = prev;
        for (var i = 1; i < audio.Length; i++)
        {
            var cur = audio[i] - mean;
            padded[half + i] = cur - PreEmphasis * prev;
            prev = cur;
        }

        var tMel = 1 + (padded.Length - NFft) / HopLength;
        if (tMel <= 0) return ([], 0);

        var logMel = new float[tMel * NMels];
        Parallel.For(0, tMel, frame =>
        {
            Span<float> windowed = stackalloc float[NFft];
            var start = frame * HopLength;
            for (var n = 0; n < NFft; n++)
                windowed[n] = padded[start + n] * _window[n];

            Span<float> power = stackalloc float[NFreqs];
            Fft400.ComputePowerSpectrum(windowed, power);

            var outOff = frame * NMels;
            for (var m = 0; m < NMels; m++)
            {
                var val = DotSimd(power, _melFilters.AsSpan(m * NFreqs, NFreqs));
                logMel[outOff + m] = MathF.Log(val + 1e-7f);
            }
        });

        // LFR stack: 7 frames concatenated (560 dim), stride 6, left pad 3 frames
        var tLfr = (tMel + LfrN - 1) / LfrN;
        var lfrDim = NMels * LfrM; // 560
        var lfr = new float[tLfr * lfrDim];

        for (var i = 0; i < tLfr; i++)
        {
            var dstOff = i * lfrDim;
            for (var k = 0; k < LfrM; k++)
            {
                var srcFrame = Math.Clamp(i * LfrN + k - 3, 0, tMel - 1);
                Array.Copy(logMel, srcFrame * NMels, lfr, dstOff + k * NMels, NMels);
            }
        }

        return (lfr, tLfr);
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

    private static float[] BuildHtkMelFilters()
    {
        static double HzToMel(double f) => 2595.0 * Math.Log10(1.0 + f / 700.0);
        static double MelToHz(double m) => 700.0 * (Math.Pow(10.0, m / 2595.0) - 1.0);

        var allFreqs = new double[NFreqs];
        for (var i = 0; i < NFreqs; i++)
            allFreqs[i] = (SampleRate / 2.0) * i / (NFreqs - 1);

        var mMin = HzToMel(20.0);
        var mMax = HzToMel(8000.0);
        var fPts = new double[NMels + 2];
        for (var i = 0; i < NMels + 2; i++)
            fPts[i] = MelToHz(mMin + (mMax - mMin) * i / (NMels + 1));

        var filters = new float[NMels * NFreqs];
        for (var m = 0; m < NMels; m++)
        {
            var left = fPts[m];
            var center = fPts[m + 1];
            var right = fPts[m + 2];
            var row = m * NFreqs;
            for (var k = 0; k < NFreqs; k++)
            {
                var f = allFreqs[k];
                var down = (f - left) / (center - left);
                var up = (right - f) / (right - center);
                filters[row + k] = (float)Math.Max(0.0, Math.Min(down, up));
            }
        }
        return filters;
    }
}
