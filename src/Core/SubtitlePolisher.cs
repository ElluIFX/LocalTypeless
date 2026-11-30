using System.Text.Encodings.Web;
using System.Text.Json;

namespace LocalTypeless.Core;

public sealed record SubtitlePolishCue(TimeSpan Start, TimeSpan End, string Text);
public sealed record SubtitleEdit(int FirstId, int LastId, string Text);

public sealed class SubtitlePolisher(ProviderClient providerClient, ICredentialStore credentials)
{
    public SubtitlePolisher(HttpClient client, ICredentialStore credentials) : this(new ProviderClient(client), credentials) { }

    private const int MaxBatchCues = 20;
    private const int MaxBatchCharacters = 900;
    private const int ContextCueCount = 2;
    private static readonly JsonSerializerOptions CueJson = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public async Task<List<SubtitleEdit>> PolishAsync(ProviderSettings provider, IReadOnlyList<SubtitlePolishCue> cues,
        CancellationToken cancellationToken)
    {
        if (cues.Count == 0) return [];
        cancellationToken.ThrowIfCancellationRequested();
        string? key = credentials.Get(provider.CredentialKey);
        var instructions = L10n.Get("Core.SubtitlePolishInstructions");
        var budget = Math.Min(MaxBatchCharacters, provider.MaxOutputTokens.GetValueOrDefault(2048) / 2);
        var polished = new List<SubtitleEdit>(cues.Count);
        for (var first = 0; first < cues.Count;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var end = first;
            var size = 0;
            while (end < cues.Count && end - first < MaxBatchCues)
            {
                var cost = cues[end].Text.Length + 24;
                if (end > first && size + cost > budget) break;
                size += cost;
                end++;
            }

            var batch = new List<Cue>(end - first);
            for (var index = first; index < end; index++)
                batch.Add(new(index + 1, cues[index].Text, index + 1 < end && CanMerge(cues[index], cues[index + 1])));
            var request = new
            {
                before = Context(cues, Math.Max(0, first - ContextCueCount), first),
                cues = batch,
                after = Context(cues, end, Math.Min(cues.Count, end + ContextCueCount))
            };
            var output = await providerClient.CompleteWithInstructionsAsync(provider, instructions,
                JsonSerializer.Serialize(request, CueJson), key, cancellationToken).ConfigureAwait(false);
            var expected = first + 1;
            foreach (var edit in ReadEdits(output))
            {
                if (edit is null || expected > end || edit.FirstId != expected || edit.LastId < expected ||
                    edit.LastId > end || string.IsNullOrWhiteSpace(edit.Text) ||
                    edit.Text.Contains('\r') || edit.Text.Contains('\n'))
                    throw InvalidResponse();
                var text = edit.Text.Trim();
                if (edit.LastId != expected && (edit.LastId != expected + 1 || !batch[expected - first - 1].CanMergeNext ||
                    SubtitleLayout.CountColumns(text) > SubtitleLayout.MaximumMergedColumns))
                    throw InvalidResponse();
                polished.Add(edit with { Text = text });
                expected = edit.LastId + 1;
            }
            if (expected != end + 1) throw InvalidResponse();
            first = end;
        }
        cancellationToken.ThrowIfCancellationRequested();
        return polished;
    }

    private static bool CanMerge(SubtitlePolishCue first, SubtitlePolishCue second) =>
        second.Start - first.End <= SubtitleLayout.MaximumMergeGap &&
        second.End - first.Start <= SubtitleLayout.MaximumMergedDuration &&
        SubtitleLayout.CountColumns(first.Text) + SubtitleLayout.CountColumns(second.Text) + 1 <= SubtitleLayout.MaximumMergedColumns;

    private static string[] Context(IReadOnlyList<SubtitlePolishCue> cues, int first, int end)
    {
        var context = new string[end - first];
        for (var index = first; index < end; index++) context[index - first] = cues[index].Text;
        return context;
    }

    private static SubtitleEdit?[] ReadEdits(string output)
    {
        var json = output.Trim();
        var firstLineEnd = json.IndexOf('\n');
        if (firstLineEnd >= 0 && json.EndsWith("```", StringComparison.Ordinal))
        {
            var opening = json[..firstLineEnd].TrimEnd();
            if (opening == "```" || string.Equals(opening, "```json", StringComparison.OrdinalIgnoreCase))
                json = json[(firstLineEnd + 1)..^3];
        }
        try { return JsonSerializer.Deserialize<SubtitleEdit?[]>(json, CueJson) ?? throw InvalidResponse(); }
        catch (JsonException) { throw InvalidResponse(); }
    }

    private static ProviderException InvalidResponse() => new(L10n.Get("Core.SubtitlePolishInvalidResponse"));

    private sealed record Cue(int Id, string Text, bool CanMergeNext);
}
