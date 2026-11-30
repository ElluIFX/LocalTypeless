namespace LocalTypeless.Core;

public enum AlignmentEncoderBackend { MatchRecognition, Cpu, DirectMl }
public enum AlignmentDecoderBackend { MatchRecognition, Cpu, Vulkan }

public enum ModelReleasePolicy
{
    Never = -1,
    Immediately = 0,
    AfterFiveMinutes = 5,
    AfterFifteenMinutes = 15,
    AfterThirtyMinutes = 30,
    AfterSixtyMinutes = 60
}

public sealed record LocalSpeechSettings
{
    public const string DefaultModelId = "qwen3-asr-1.7b";

    public static (int Minimum, int Maximum) QwenContextRange { get; } = (1024, 8192);
    public static (int Minimum, int Maximum) QwenSegmentRange { get; } = (4, 24);
    public static (int Minimum, int Maximum) DirectMlPaddingRange { get; } = (0, 60);
    public static (double Minimum, double Maximum) FunSimilarityRange { get; } = (0.1, 1);
    public static (int Minimum, int Maximum) FunHotwordCountRange { get; } = (1, 64);
    public static (int Minimum, int Maximum) FunTokenLimitRange { get; } = (1, 1024);
    public static (int Minimum, int Maximum) FunDecoderThreadsRange { get; } = (0, 64);
    public static (int Minimum, int Maximum) SenseVoiceCandidateRange { get; } = (1, 32);
    public static (int Minimum, int Maximum) ParaformerCpuThreadsRange { get; } = (1, 32);
    public static (int Minimum, int Maximum) AlignerContextRange { get; } = (1024, 8192);
    public static (int Minimum, int Maximum) AlignerIdleRange { get; } = (0, 3600);

    public string ModelId { get; init; } = DefaultModelId;
    public bool PreloadOnLaunch { get; init; }
    public ModelReleasePolicy ReleasePolicy { get; init; } = ModelReleasePolicy.Never;
    public string Language { get; init; } = "auto";
    public string OnnxProvider { get; init; } = "DML";
    public bool UseGpu { get; init; } = true;
    public double Temperature { get; init; } = 0.4;
    public bool InverseTextNormalization { get; init; } = true;
    public int QwenContextLength { get; init; } = 2048;
    public int QwenSegmentSeconds { get; init; } = 24;
    public int QwenDirectMlPaddingSeconds { get; init; } = 30;
    public bool QwenVulkanForceFp32 { get; init; }
    public double FunHotwordSimilarity { get; init; } = 0.6;
    public int FunMaxHotwords { get; init; } = 20;
    public int FunTokenLimit { get; init; } = 512;
    public int FunDecoderThreads { get; init; }
    public int FunDirectMlPaddingSeconds { get; init; } = 30;
    public bool FunVulkanForceFp32 { get; init; }
    public bool FunUseCtc { get; init; } = true;
    public int SenseVoiceCandidateCount { get; init; } = 8;
    public int SenseVoiceDirectMlPaddingSeconds { get; init; } = 30;
    public int ParaformerCpuThreads { get; init; } = 4;
    public AlignmentEncoderBackend AlignerEncoder { get; init; }
    public AlignmentDecoderBackend AlignerDecoder { get; init; }
    public int AlignerContextLength { get; init; } = 3072;
    public int AlignerDirectMlPaddingSeconds { get; init; } = 30;
    public int AlignerIdleSeconds { get; init; } = 10;

    public void ValidateEngineOptions()
    {
        ValidateRange(QwenContextLength, QwenContextRange, "QwenContext");
        ValidateRange(QwenSegmentSeconds, QwenSegmentRange, "QwenSegment");
        ValidateRange(QwenDirectMlPaddingSeconds, DirectMlPaddingRange, "DirectMlPadding");
        ValidateRange(FunHotwordSimilarity, FunSimilarityRange, "FunSimilarity");
        ValidateRange(FunMaxHotwords, FunHotwordCountRange, "FunMaxHotwords");
        ValidateRange(FunTokenLimit, FunTokenLimitRange, "FunTokenLimit");
        ValidateRange(FunDecoderThreads, FunDecoderThreadsRange, "FunDecoderThreads");
        ValidateRange(FunDirectMlPaddingSeconds, DirectMlPaddingRange, "DirectMlPadding");
        ValidateRange(SenseVoiceCandidateCount, SenseVoiceCandidateRange, "SenseCandidates");
        ValidateRange(SenseVoiceDirectMlPaddingSeconds, DirectMlPaddingRange, "DirectMlPadding");
        ValidateRange(ParaformerCpuThreads, ParaformerCpuThreadsRange, "ParaformerThreads");
        ValidateRange(AlignerContextLength, AlignerContextRange, "AlignerContext");
        ValidateRange(AlignerDirectMlPaddingSeconds, DirectMlPaddingRange, "DirectMlPadding");
        ValidateRange(AlignerIdleSeconds, AlignerIdleRange, "AlignerIdle");
        if (!Enum.IsDefined(AlignerEncoder) || !Enum.IsDefined(AlignerDecoder))
        {
            throw new ArgumentException(L10n.Get("SpeechOptions.UnknownAlignmentBackend"));
        }
    }

    private static void ValidateRange(double value, (double Minimum, double Maximum) range, string option)
    {
        if (!double.IsFinite(value) || value < range.Minimum || value > range.Maximum)
        {
            throw new ArgumentException(L10n.Get("SpeechOptions.OutOfRange",
                L10n.Get("SpeechOptions." + option), range.Minimum, range.Maximum));
        }
    }
}
