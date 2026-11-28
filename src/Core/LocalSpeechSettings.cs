namespace OpenTypeless.Core;

public sealed record LocalSpeechSettings
{
    public const string DefaultModelId = "qwen3-asr-1.7b";

    public static (int Minimum, int Maximum) QwenContextRange { get; } = (1024, 8192);
    public static (double Minimum, double Maximum) FunSimilarityRange { get; } = (0.1, 1);
    public static (int Minimum, int Maximum) FunHotwordCountRange { get; } = (1, 64);
    public static (int Minimum, int Maximum) SenseVoiceCandidateRange { get; } = (1, 32);
    public static (int Minimum, int Maximum) ParaformerCpuThreadsRange { get; } = (1, 32);

    public string ModelId { get; init; } = DefaultModelId;
    public bool PreloadOnLaunch { get; init; }
    public bool ReleaseAfterUse { get; init; }
    public string Language { get; init; } = "auto";
    public string OnnxProvider { get; init; } = "DML";
    public bool UseGpu { get; init; } = true;
    public double Temperature { get; init; } = 0.4;
    public bool InverseTextNormalization { get; init; } = true;
    public int QwenContextLength { get; init; } = 2048;
    public double FunHotwordSimilarity { get; init; } = 0.6;
    public int FunMaxHotwords { get; init; } = 20;
    public int SenseVoiceCandidateCount { get; init; } = 8;
    public int ParaformerCpuThreads { get; init; } = 4;

    public void ValidateEngineOptions()
    {
        ValidateRange(QwenContextLength, QwenContextRange.Minimum, QwenContextRange.Maximum, "QwenContext");
        ValidateRange(FunHotwordSimilarity, FunSimilarityRange.Minimum, FunSimilarityRange.Maximum, "FunSimilarity");
        ValidateRange(FunMaxHotwords, FunHotwordCountRange.Minimum, FunHotwordCountRange.Maximum, "FunMaxHotwords");
        ValidateRange(SenseVoiceCandidateCount, SenseVoiceCandidateRange.Minimum, SenseVoiceCandidateRange.Maximum, "SenseCandidates");
        ValidateRange(ParaformerCpuThreads, ParaformerCpuThreadsRange.Minimum, ParaformerCpuThreadsRange.Maximum, "ParaformerThreads");
    }

    private static void ValidateRange(double value, double minimum, double maximum, string option)
    {
        if (!double.IsFinite(value) || value < minimum || value > maximum)
        {
            throw new ArgumentException(L10n.Get("SpeechOptions.OutOfRange",
                L10n.Get("SpeechOptions." + option), minimum, maximum));
        }
    }
}
