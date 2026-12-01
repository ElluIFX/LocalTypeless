namespace LocalTypeless.Core;

public enum LiveAudioSource { Microphone, System, Mixed }

public enum LivePolishPace { Context, Balanced, Speed, PreferContext, PreferSpeed }

public sealed record LiveTranscriptionSettings
{
    public LiveAudioSource Source { get; init; }
    public int SegmentLimitSeconds { get; init => field = Math.Clamp(value, 4, 20); } = 8;
    public int SegmentPauseMilliseconds { get; init => field = Math.Clamp(value, 400, 2000); } = 700;
    public bool ShowTimestamps { get; init; } = true;
    public bool Polish { get; init; }
    public LivePolishPace PolishPace { get; init; } = LivePolishPace.Balanced;
    public bool Translate { get; init; }
    public string TranslationLanguage { get; init => field = value?.Trim() ?? ""; } = "";
    public bool CaptionOverlay { get; init; }
    public int CaptionLingerSeconds { get; init => field = Math.Clamp(value, 1, 30); } = 5;
    public int CaptionSegments { get; init => field = Math.Clamp(value, 1, 5); } = 2;
    public int CaptionOpacity { get; init => field = Math.Clamp(value, 0, 100); } = 86;
    public int CaptionFontSize { get; init => field = Math.Clamp(value, 14, 36); } = 22;
    public int CaptionWidth { get; init => field = Math.Clamp(value, 20, 90); } = 60;
}
