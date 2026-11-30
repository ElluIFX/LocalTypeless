namespace LocalTypeless.Speech.Native;

/// <summary>
/// Exact 400-point real-to-complex power spectrum using 16 x 25 Cooley-Tukey factorization.
/// Matches numpy.fft.rfft(x, n=400) to float32 precision while running ~20x faster than direct DFT.
/// </summary>
internal static class Fft400
{
    private const int N = 400;
    private const int N1 = 16;
    private const int N2 = 25;

    private static readonly float[] Cos25 = new float[N2 * N2];
    private static readonly float[] Sin25 = new float[N2 * N2];
    private static readonly float[] TwiddleRe = new float[N1 * N2];
    private static readonly float[] TwiddleIm = new float[N1 * N2];
    private static readonly float[] Cos16 = new float[N1 / 2];
    private static readonly float[] Sin16 = new float[N1 / 2];

    static Fft400()
    {
        for (var k = 0; k < N2; k++)
        {
            for (var n = 0; n < N2; n++)
            {
                var angle = -2.0 * Math.PI * k * n / N2;
                Cos25[k * N2 + n] = (float)Math.Cos(angle);
                Sin25[k * N2 + n] = (float)Math.Sin(angle);
            }
        }
        for (var n1 = 0; n1 < N1; n1++)
        {
            for (var k2 = 0; k2 < N2; k2++)
            {
                var angle = -2.0 * Math.PI * n1 * k2 / N;
                TwiddleRe[n1 * N2 + k2] = (float)Math.Cos(angle);
                TwiddleIm[n1 * N2 + k2] = (float)Math.Sin(angle);
            }
        }
        for (var k = 0; k < N1 / 2; k++)
        {
            var angle = -2.0 * Math.PI * k / N1;
            Cos16[k] = (float)Math.Cos(angle);
            Sin16[k] = (float)Math.Sin(angle);
        }
    }

    /// <summary>
    /// Computes |rfft(input, 400)|^2 into power[0..201].
    /// </summary>
    public static void ComputePowerSpectrum(ReadOnlySpan<float> input, Span<float> power)
    {
        // Step 1: 16 independent 25-point real DFTs along stride 16: x[n1 + 16*n2]
        Span<float> midRe = stackalloc float[N];
        Span<float> midIm = stackalloc float[N];
        Span<float> row = stackalloc float[N2];

        for (var n1 = 0; n1 < N1; n1++)
        {
            for (var n2 = 0; n2 < N2; n2++)
                row[n2] = input[n1 + N1 * n2];

            var twBase = n1 * N2;
            for (var k2 = 0; k2 < N2; k2++)
            {
                var cBase = k2 * N2;
                float re = 0, im = 0;
                for (var n2 = 0; n2 < N2; n2++)
                {
                    var v = row[n2];
                    re += v * Cos25[cBase + n2];
                    im += v * Sin25[cBase + n2];
                }
                // Multiply by twiddle W_400^(n1 * k2)
                var twR = TwiddleRe[twBase + k2];
                var twI = TwiddleIm[twBase + k2];
                var idx = k2 * N1 + n1;
                midRe[idx] = re * twR - im * twI;
                midIm[idx] = re * twI + im * twR;
            }
        }

        // Step 2: 25 independent 16-point radix-2 FFTs -> X[k2 + 25*k1]
        Span<float> bufRe = stackalloc float[N1];
        Span<float> bufIm = stackalloc float[N1];

        for (var k2 = 0; k2 < N2; k2++)
        {
            var baseIdx = k2 * N1;
            // Bit-reversal permutation for N1 = 16
            bufRe[0] = midRe[baseIdx + 0];   bufIm[0] = midIm[baseIdx + 0];
            bufRe[1] = midRe[baseIdx + 8];   bufIm[1] = midIm[baseIdx + 8];
            bufRe[2] = midRe[baseIdx + 4];   bufIm[2] = midIm[baseIdx + 4];
            bufRe[3] = midRe[baseIdx + 12];  bufIm[3] = midIm[baseIdx + 12];
            bufRe[4] = midRe[baseIdx + 2];   bufIm[4] = midIm[baseIdx + 2];
            bufRe[5] = midRe[baseIdx + 10];  bufIm[5] = midIm[baseIdx + 10];
            bufRe[6] = midRe[baseIdx + 6];   bufIm[6] = midIm[baseIdx + 6];
            bufRe[7] = midRe[baseIdx + 14];  bufIm[7] = midIm[baseIdx + 14];
            bufRe[8] = midRe[baseIdx + 1];   bufIm[8] = midIm[baseIdx + 1];
            bufRe[9] = midRe[baseIdx + 9];   bufIm[9] = midIm[baseIdx + 9];
            bufRe[10] = midRe[baseIdx + 5];  bufIm[10] = midIm[baseIdx + 5];
            bufRe[11] = midRe[baseIdx + 13]; bufIm[11] = midIm[baseIdx + 13];
            bufRe[12] = midRe[baseIdx + 3];  bufIm[12] = midIm[baseIdx + 3];
            bufRe[13] = midRe[baseIdx + 11]; bufIm[13] = midIm[baseIdx + 11];
            bufRe[14] = midRe[baseIdx + 7];  bufIm[14] = midIm[baseIdx + 7];
            bufRe[15] = midRe[baseIdx + 15]; bufIm[15] = midIm[baseIdx + 15];

            for (var size = 2; size <= N1; size <<= 1)
            {
                var half = size >> 1;
                var step = N1 / size;
                for (var i = 0; i < N1; i += size)
                {
                    for (var j = 0; j < half; j++)
                    {
                        var tw = j * step;
                        var wr = Cos16[tw];
                        var wi = Sin16[tw];
                        var uR = bufRe[i + j];
                        var uI = bufIm[i + j];
                        var vR = bufRe[i + j + half] * wr - bufIm[i + j + half] * wi;
                        var vI = bufRe[i + j + half] * wi + bufIm[i + j + half] * wr;
                        bufRe[i + j] = uR + vR;
                        bufIm[i + j] = uI + vI;
                        bufRe[i + j + half] = uR - vR;
                        bufIm[i + j + half] = uI - vI;
                    }
                }
            }

            for (var k1 = 0; k1 < N1; k1++)
            {
                var bin = k2 + N2 * k1;
                if (bin <= 200)
                {
                    var r = bufRe[k1];
                    var im = bufIm[k1];
                    power[bin] = r * r + im * im;
                }
            }
        }
    }
}
