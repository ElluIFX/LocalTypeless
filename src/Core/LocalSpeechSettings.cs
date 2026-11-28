namespace OpenTypeless.Core;

public sealed record LocalSpeechSettings
{
    public const string DefaultModelId = "qwen3-asr-1.7b";

    public string ModelId { get; init; } = DefaultModelId;
    public string Language { get; init; } = "auto";
    public string OnnxProvider { get; init; } = "DML";
    public bool UseGpu { get; init; } = true;
    public double Temperature { get; init; } = 0.4;
    public bool InverseTextNormalization { get; init; } = true;
}
