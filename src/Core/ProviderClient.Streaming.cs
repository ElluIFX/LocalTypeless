using System.Diagnostics;
using System.Net.ServerSentEvents;
using System.Text;
using System.Text.Json;

namespace LocalTypeless.Core;

public sealed record ProviderMeasurements(double? FirstTextMilliseconds, double? OutputTokensPerSecond, long? TotalTokens);

public sealed partial class ProviderClient
{
    private static async Task ReadStreamAsync(Stream stream, ProviderReply reply, ProviderProtocol protocol, CancellationToken token)
    {
        await foreach (var item in SseParser.Create(stream).EnumerateAsync(token).ConfigureAwait(false))
        {
            if (item.Data == "[DONE]") return;
            if (string.IsNullOrWhiteSpace(item.Data)) continue;
            using var document = JsonDocument.Parse(item.Data);
            var root = document.RootElement;
            if (item.EventType == "error" || TryGet(root, "error", out var error) && error.ValueKind == JsonValueKind.Object)
                throw new ProviderException(L10n.Get("Core.ProviderInvalidResponse"));

            if (protocol == ProviderProtocol.Gemini)
            {
                reply.ReadUsage(root, protocol);
                ReadGeminiChunk(root, reply, measured: true);
            }
            else if (protocol == ProviderProtocol.Anthropic)
            {
                if (ReadAnthropicEvent(root, reply)) return;
            }
            else
            {
                reply.ReadUsage(root, protocol);
                if (!TryGetFirstChoice(root, out var choice)) continue;
                reply.FinishReason = GetString(choice, "finish_reason") ?? reply.FinishReason;
                if (TryGet(choice, "delta", out var delta))
                    reply.Append(ReadContent(delta), reasoning: GetString(delta, "reasoning_content") ?? GetString(delta, "reasoning"));
            }
        }

        if (reply.FinishReason is null) throw new ProviderException(L10n.Get("Core.ProviderInvalidResponse"));
    }

    private static void ReadGeminiChunk(JsonElement root, ProviderReply reply, bool measured)
    {
        if (!TryGet(root, "candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array || candidates.GetArrayLength() == 0)
            return;
        var candidate = candidates[0];
        reply.FinishReason = GetString(candidate, "finishReason") ?? reply.FinishReason;
        if (!TryGet(candidate, "content", out var content) || !TryGet(content, "parts", out var parts) || parts.ValueKind != JsonValueKind.Array)
            return;
        foreach (var part in parts.EnumerateArray())
        {
            var text = GetString(part, "text");
            if (string.IsNullOrEmpty(text)) continue;
            var isThought = TryGet(part, "thought", out var thought) && thought.ValueKind == JsonValueKind.True;
            if (isThought) reply.Append(null, measured: measured, reasoning: text);
            else reply.Append(text, measured: measured);
        }
    }

    private static bool ReadAnthropicEvent(JsonElement root, ProviderReply reply)
    {
        switch (GetString(root, "type"))
        {
            case "message_start":
                if (TryGet(root, "message", out var message)) reply.ReadUsage(message, ProviderProtocol.Anthropic, initialEvent: true);
                break;
            case "content_block_start":
                if (TryGet(root, "content_block", out var block))
                    reply.Append(GetString(block, "text"), reasoning: GetString(block, "thinking"));
                break;
            case "content_block_delta":
                if (TryGet(root, "delta", out var content))
                    reply.Append(GetString(content, "text"), reasoning: GetString(content, "thinking"));
                break;
            case "message_delta":
                reply.ReadUsage(root, ProviderProtocol.Anthropic);
                if (TryGet(root, "delta", out var metadata)) reply.FinishReason = GetString(metadata, "stop_reason");
                break;
            case "message_stop":
                return true;
        }
        return false;
    }

    private sealed class ProviderReply(long started)
    {
        private readonly StringBuilder _text = new();
        private long? _firstText, _firstOutput, _lastOutput;
        private int? _input, _output, _cacheCreate, _cacheRead, _total;
        public string? FinishReason { get; set; }
        public string Text => _text.ToString();

        public void Append(string? text, bool measured = true, string? reasoning = null)
        {
            _text.Append(text);
            if (!measured || string.IsNullOrEmpty(text) && string.IsNullOrEmpty(reasoning)) return;
            var stamp = Stopwatch.GetTimestamp();
            _firstOutput ??= stamp;
            _lastOutput = stamp;
            if (!string.IsNullOrWhiteSpace(text)) _firstText ??= stamp;
        }

        public void ReadUsage(JsonElement container, ProviderProtocol protocol, bool initialEvent = false)
        {
            if (protocol == ProviderProtocol.Gemini)
            {
                if (!TryGet(container, "usageMetadata", out var meta)) return;
                _input = Count(meta, "promptTokenCount") ?? _input;
                var candidates = Count(meta, "candidatesTokenCount");
                var thoughts = Count(meta, "thoughtsTokenCount");
                if (candidates is not null || thoughts is not null)
                    _output = (candidates ?? 0) + (thoughts ?? 0);
                _total = Count(meta, "totalTokenCount") ?? _total;
                return;
            }

            bool anthropic = protocol == ProviderProtocol.Anthropic;
            if (!TryGet(container, "usage", out var usage)) return;
            _input = Count(usage, anthropic ? "input_tokens" : "prompt_tokens") ?? _input;
            if (!initialEvent)
            {
                _total = Count(usage, "total_tokens") ?? _total;
                _output = Count(usage, anthropic ? "output_tokens" : "completion_tokens") ?? _output;
            }
            if (anthropic)
            {
                _cacheCreate = Count(usage, "cache_creation_input_tokens") ?? _cacheCreate;
                _cacheRead = Count(usage, "cache_read_input_tokens") ?? _cacheRead;
            }
        }

        public ProviderMeasurements Measure()
        {
            double? first = _firstText is long textTime ? Stopwatch.GetElapsedTime(started, textTime).TotalMilliseconds : null;
            double? rate = null;
            if (_output is > 1 && _firstOutput is long firstOutput && _lastOutput is long lastOutput)
            {
                var interval = Stopwatch.GetElapsedTime(firstOutput, lastOutput);
                if (interval.TotalMilliseconds >= 1) rate = (_output.Value - 1) / interval.TotalSeconds;
            }
            long? total = _total;
            if (total is null && _input is int input && _output is int output)
                total = (long)input + output + (_cacheCreate ?? 0) + (_cacheRead ?? 0);
            return new(first, rate, total);
        }

        private static int? Count(JsonElement usage, string key) =>
            TryGet(usage, key, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt32(out var count) && count >= 0 ? count : null;
    }
}
