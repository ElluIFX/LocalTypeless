namespace LocalTypeless.Speech;

public static class SpeechWindow
{
    public static int Split(ReadOnlySpan<float> samples, int maximum) => Split(samples, maximum, 1600, 32000);

    internal static int Split(ReadOnlySpan<float> samples, int maximum, int frame, int lookback)
    {
        if (samples.Length <= maximum)
        {
            return samples.Length;
        }

        var quietestFrame = maximum;
        var quietestPeak = 0.02f;
        for (var end = maximum; end >= frame && end > maximum - lookback; end -= frame)
        {
            var peak = 0f;
            foreach (var sample in samples.Slice(end - frame, frame))
            {
                peak = Math.Max(peak, Math.Abs(sample));
            }
            if (peak < quietestPeak)
            {
                quietestPeak = peak;
                quietestFrame = end - frame / 2;
            }
        }
        return quietestFrame;
    }

    public static bool HasSignal(ReadOnlySpan<float> samples)
    {
        foreach (var sample in samples)
        {
            if (Math.Abs(sample) > 0.003f)
            {
                return true;
            }
        }
        return false;
    }
}
