namespace LocalTypeless.Core;

public static class SubtitleLayout
{
    public static readonly TimeSpan MaximumMergeGap = TimeSpan.FromMilliseconds(850);
    public static readonly TimeSpan MaximumMergedDuration = TimeSpan.FromSeconds(9);
    public const int MaximumMergedColumns = 96;

    public static int CountColumns(string text)
    {
        var columns = 0;
        foreach (var rune in text.EnumerateRunes()) columns += rune.Value >= 0x2E80 ? 2 : 1;
        return columns;
    }
}
