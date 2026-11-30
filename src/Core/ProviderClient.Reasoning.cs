namespace LocalTypeless.Core;

public sealed partial class ProviderClient
{
    private const int MinimumClaudeThinkingBudget = 1024;
    private const int ClaudeAnswerHeadroom = 2048;

    private static readonly string[] AdaptiveClaudeModels =
    [
        "claude-opus-4-6", "claude-opus-4-7", "claude-opus-4-8", "claude-sonnet-4-6",
        "claude-opus-5", "claude-sonnet-5", "claude-haiku-5", "claude-fable-5", "claude-mythos"
    ];

    private static readonly string[] GeminiMinimalThinkingModels =
    [
        "gemini-3-flash-preview", "gemini-3.1-flash-lite", "gemini-3.5-flash-lite",
        "gemini-3.6-flash", "gemini-robotics-er-2"
    ];

    public static bool UsesSamplingParameters(ProviderProtocol protocol, ReasoningEffort effort) =>
        protocol == ProviderProtocol.Gemini || !IsThinkingEnabled(effort);

    private static bool IsThinkingEnabled(ReasoningEffort effort) =>
        effort is not (ReasoningEffort.Default or ReasoningEffort.None);

    private static string ReasoningEffortName(ReasoningEffort effort) =>
        effort == ReasoningEffort.Minimum ? "minimal" : effort.ToString().ToLowerInvariant();

    private static bool IsModelFamily(string model, string family) =>
        model.StartsWith(family, StringComparison.OrdinalIgnoreCase) &&
        (model.Length == family.Length || model[family.Length] is '-' or '.');

    private static int ThinkingBudget(ReasoningEffort effort) => effort switch
    {
        ReasoningEffort.Minimum => MinimumClaudeThinkingBudget,
        ReasoningEffort.Low => 2048,
        ReasoningEffort.Medium => 4096,
        ReasoningEffort.High => 8192,
        ReasoningEffort.XHigh => 16384,
        ReasoningEffort.Max => 32768,
        _ => 0
    };

    private static void ApplyAnthropicThinking(Dictionary<string, object> body, ProviderSettings provider)
    {
        var effort = provider.ReasoningEffort;
        var budget = ThinkingBudget(effort);
        var tokenLimit = provider.MaxOutputTokens ?? (budget > 0 ? Math.Max(8192, budget + ClaudeAnswerHeadroom) : 2048);
        body["max_tokens"] = tokenLimit;
        if (effort == ReasoningEffort.Default) return;

        var model = provider.Model.Trim();
        if (effort == ReasoningEffort.None)
        {
            if (IsModelFamily(model, "claude-opus-5-5") || IsModelFamily(model, "claude-fable-5") ||
                IsModelFamily(model, "claude-mythos"))
                throw new ArgumentException(L10n.Get("Core.ThinkingOffUnsupported"));

            // Sonnet 5.5 skips up-front thinking in this mode. These requests do not provide tools.
            var type = IsModelFamily(model, "claude-sonnet-5-5") ? "between_tools" : "disabled";
            body["thinking"] = new { type };
            return;
        }

        if (AdaptiveClaudeModels.Any(family => IsModelFamily(model, family)))
        {
            var level = effort switch
            {
                ReasoningEffort.Minimum => "low",
                ReasoningEffort.XHigh when IsModelFamily(model, "claude-opus-4-6") ||
                    IsModelFamily(model, "claude-sonnet-4-6") || IsModelFamily(model, "claude-mythos-preview") => "high",
                _ => ReasoningEffortName(effort)
            };
            body["thinking"] = new { type = "adaptive" };
            body["output_config"] = new { effort = level };
            return;
        }

        if (tokenLimit <= MinimumClaudeThinkingBudget)
            throw new ArgumentException(L10n.Get("Core.AnthropicThinkingTokenLimit", MinimumClaudeThinkingBudget));
        var available = Math.Max(MinimumClaudeThinkingBudget, tokenLimit - ClaudeAnswerHeadroom);
        body["thinking"] = new { type = "enabled", budget_tokens = Math.Min(budget, available) };
    }

    private static object BuildGeminiThinking(ProviderSettings provider)
    {
        var effort = provider.ReasoningEffort;
        var model = NormalizeGeminiModel(provider.Model);
        var proBudget = IsModelFamily(model, "gemini-2.5-pro");
        if (effort == ReasoningEffort.None)
        {
            if (proBudget || IsModelFamily(model, "gemini-3") || IsModelFamily(model, "gemini-4") ||
                IsModelFamily(model, "gemini-robotics-er-2"))
                throw new ArgumentException(L10n.Get("Core.ThinkingOffUnsupported"));
            return new { thinkingBudget = 0 };
        }

        if (IsModelFamily(model, "gemini-2.5") || IsModelFamily(model, "gemini-robotics-er-1.6"))
        {
            var budget = effort switch
            {
                ReasoningEffort.Minimum when proBudget => 128,
                ReasoningEffort.Minimum when IsModelFamily(model, "gemini-2.5-flash-lite") => 512,
                ReasoningEffort.Minimum => 1,
                ReasoningEffort.Max when !proBudget => 24576,
                _ => ThinkingBudget(effort)
            };
            return new { thinkingBudget = budget };
        }

        var imageModel = IsModelFamily(model, "gemini-3.1-flash-lite-image");
        var level = effort switch
        {
            ReasoningEffort.Minimum when GeminiMinimalThinkingModels.Any(family => IsModelFamily(model, family)) => "MINIMAL",
            ReasoningEffort.Low when imageModel => "MINIMAL",
            ReasoningEffort.Minimum or ReasoningEffort.Low => "LOW",
            ReasoningEffort.Medium when !imageModel && !IsModelFamily(model, "gemini-3-pro") => "MEDIUM",
            ReasoningEffort.XHigh or ReasoningEffort.Max when IsModelFamily(model, "gemini-4-neon") ||
                IsModelFamily(model, "gemini-4-hydrogen") => "XHIGH",
            _ => "HIGH"
        };
        return new { thinkingLevel = level };
    }
}
