using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace LocalTypeless.Core;

public sealed class ProviderException(string message, HttpStatusCode? statusCode = null) : Exception(message)
{
    public HttpStatusCode? StatusCode { get; } = statusCode;
}

public sealed partial class ProviderClient(HttpClient client, Action<ProviderSettings, ProviderMeasurements>? recordMeasurements = null)
{
    public static Uri GetEndpoint(ProviderSettings provider) => GetEndpoint(provider, streaming: false);

    private static Uri GetEndpoint(ProviderSettings provider, bool streaming)
    {
        if (!Uri.TryCreate(provider.BaseUrl.Trim(), UriKind.Absolute, out Uri? baseUri) ||
            baseUri.Scheme is not ("https" or "http") || string.IsNullOrWhiteSpace(baseUri.Host) ||
            baseUri.Query.Length != 0 || baseUri.Fragment.Length != 0 || baseUri.UserInfo.Length != 0)
        {
            throw new ArgumentException(L10n.Get("Core.InvalidProviderBaseUrl"));
        }

        string path = baseUri.AbsolutePath.TrimEnd('/');
        if (path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("/messages", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(":generateContent", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(":streamGenerateContent", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(L10n.Get("Core.ProviderBaseUrlRequired"));
        }

        if (provider.Protocol == ProviderProtocol.Gemini)
        {
            var model = NormalizeGeminiModel(provider.Model);
            var action = streaming ? "streamGenerateContent" : "generateContent";
            var builder = new UriBuilder(baseUri)
            {
                Path = $"{path}/models/{Uri.EscapeDataString(model)}:{action}",
                Query = streaming ? "alt=sse" : ""
            };
            return builder.Uri;
        }

        string resource = provider.Protocol switch
        {
            ProviderProtocol.OpenAI => "chat/completions",
            ProviderProtocol.Anthropic => "messages",
            _ => throw new ArgumentException(L10n.Get("Core.InvalidProviderProtocol"))
        };
        return new UriBuilder(baseUri) { Path = $"{path}/{resource}" }.Uri;
    }

    private static string NormalizeGeminiModel(string model)
    {
        var trimmed = model.Trim();
        if (trimmed.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed["models/".Length..];
        if (trimmed.Length == 0) throw new ArgumentException(L10n.Get("Core.ModelNameRequired"));
        return trimmed;
    }

    public Task<string> CompleteAsync(ProviderSettings provider, string prompt, string? apiKey,
        CancellationToken cancellationToken = default) =>
        CompleteCoreAsync(provider, null, prompt, apiKey, cancellationToken);

    internal Task<string> CompleteWithInstructionsAsync(ProviderSettings provider, string instructions, string data,
        string? apiKey, CancellationToken cancellationToken) =>
        CompleteCoreAsync(provider, instructions, data, apiKey, cancellationToken);

    public async Task<string> CompleteWithThinkingFallbackAsync(ProviderSettings provider, string instructions, string data,
        string? apiKey, CancellationToken cancellationToken = default)
    {
        try
        {
            return await CompleteCoreAsync(provider, instructions, data, apiKey, cancellationToken, enableThinking: true)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (ProviderException)
        {
            return await CompleteCoreAsync(provider, instructions, data, apiKey, cancellationToken, enableThinking: false)
                .ConfigureAwait(false);
        }
    }

    internal static void ValidateGenerationOptions(ProviderSettings provider)
    {
        bool anthropic = provider.Protocol == ProviderProtocol.Anthropic;
        if (provider.Temperature is double temperature &&
            (!double.IsFinite(temperature) || temperature < 0 || temperature > (anthropic ? 1 : 2)))
        {
            throw new ArgumentException(provider.Protocol switch
            {
                ProviderProtocol.Anthropic => L10n.Get("Core.AnthropicTemperature"),
                ProviderProtocol.Gemini => L10n.Get("Core.GeminiTemperature"),
                _ => L10n.Get("Core.OpenAiTemperature")
            });
        }

        if (provider.TopP is double topP && (!double.IsFinite(topP) || topP is < 0 or > 1))
            throw new ArgumentException(L10n.Get("Core.TopPRange"));
        if (provider.MaxOutputTokens is <= 0) throw new ArgumentException(L10n.Get("Core.TokenLimitPositive"));
    }

    private async Task<string> CompleteCoreAsync(ProviderSettings provider, string? instructions,
        string data, string? apiKey, CancellationToken cancellationToken, bool enableThinking = false)
    {
        if (string.IsNullOrWhiteSpace(provider.Model)) throw new ArgumentException(L10n.Get("Core.ModelNameRequired"));
        ValidateGenerationOptions(provider);
        var protocol = provider.Protocol;
        GetEndpoint(provider, streaming: false);

        var body = BuildRequestBody(provider, protocol, instructions, data, enableThinking);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(client.Timeout);
        var token = deadline.Token;
        var measured = instructions is not null && recordMeasurements is not null;
        var mode = !measured ? RequestMode.Buffered
            : protocol == ProviderProtocol.OpenAI ? RequestMode.StreamedWithUsage : RequestMode.Streamed;
        while (true)
        {
            var streaming = mode != RequestMode.Buffered;
            if (protocol != ProviderProtocol.Gemini)
            {
                if (!streaming) body.Remove("stream");
                else body["stream"] = true;
                if (mode == RequestMode.StreamedWithUsage) body["stream_options"] = new { include_usage = true };
                else body.Remove("stream_options");
            }

            var endpoint = GetEndpoint(provider, streaming: protocol == ProviderProtocol.Gemini && streaming);
            using var request = CreateRequest(endpoint, body, protocol, apiKey, mode);
            var started = Stopwatch.GetTimestamp();
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var fallback = await StreamingFallbackAsync(response, mode, protocol, token).ConfigureAwait(false);
                if (fallback == mode) throw ResponseError(response.StatusCode);
                mode = fallback;
                continue;
            }

            try
            {
                await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                var reply = new ProviderReply(started);
                if (string.Equals(response.Content.Headers.ContentType?.MediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
                    await ReadStreamAsync(stream, reply, protocol, token).ConfigureAwait(false);
                else
                {
                    using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
                    ReadBuffered(document.RootElement, reply, protocol);
                }

                if (measured) recordMeasurements!(provider, reply.Measure());
                ValidateFinishReason(reply.FinishReason);
                var output = reply.Text;
                if (string.IsNullOrWhiteSpace(output)) throw new ProviderException(L10n.Get("Core.ProviderEmptyOutput"));
                token.ThrowIfCancellationRequested();
                return output;
            }
            catch (JsonException)
            {
                throw new ProviderException(L10n.Get("Core.ProviderInvalidResponse"));
            }
        }
    }

    private static Dictionary<string, object> BuildRequestBody(ProviderSettings provider, ProviderProtocol protocol,
        string? instructions, string data, bool enableThinking)
    {
        if (protocol == ProviderProtocol.Gemini)
        {
            var geminiBody = new Dictionary<string, object>
            {
                ["contents"] = new object[] { new { role = "user", parts = new object[] { new { text = data } } } }
            };
            if (instructions is not null)
                geminiBody["systemInstruction"] = new { parts = new object[] { new { text = instructions } } };
            var config = new Dictionary<string, object>();
            if (provider.Temperature is double gTemp) config["temperature"] = gTemp;
            if (provider.TopP is double gTopP) config["topP"] = gTopP;
            if (provider.MaxOutputTokens is int gMax) config["maxOutputTokens"] = gMax;
            if (enableThinking) config["thinkingConfig"] = new { thinkingBudget = 4096 };
            if (config.Count > 0) geminiBody["generationConfig"] = config;
            return geminiBody;
        }

        bool anthropic = protocol == ProviderProtocol.Anthropic;
        var messages = new List<object>();
        if (!anthropic && instructions is not null) messages.Add(new { role = "system", content = instructions });
        messages.Add(new { role = "user", content = data });

        var body = new Dictionary<string, object>
        {
            ["model"] = provider.Model.Trim(),
            ["messages"] = messages
        };
        if (anthropic)
        {
            if (instructions is not null) body["system"] = instructions;
            if (enableThinking)
            {
                const int thinkingBudget = 4096;
                body["thinking"] = new { type = "enabled", budget_tokens = thinkingBudget };
                body["max_tokens"] = Math.Max(provider.MaxOutputTokens ?? 8192, thinkingBudget + 2048);
            }
            else
            {
                if (provider.Temperature is double temperature) body["temperature"] = temperature;
                if (provider.TopP is double topP) body["top_p"] = topP;
                body["max_tokens"] = provider.MaxOutputTokens ?? 2048;
            }
        }
        else
        {
            if (enableThinking)
            {
                body["reasoning_effort"] = "medium";
            }
            else
            {
                if (provider.Temperature is double temperature) body["temperature"] = temperature;
                if (provider.TopP is double topP) body["top_p"] = topP;
            }
            if (provider.MaxOutputTokens is int limit)
                body["max_completion_tokens"] = limit;
        }
        return body;
    }

    private static HttpRequestMessage CreateRequest(Uri endpoint, Dictionary<string, object> body, ProviderProtocol protocol,
        string? apiKey, RequestMode mode)
    {
        if (apiKey?.Contains('\r') == true || apiKey?.Contains('\n') == true)
            throw new ArgumentException(L10n.Get("Core.InvalidApiKey"));
        var payload = JsonSerializer.SerializeToUtf8Bytes(body);
        var content = new ByteArrayContent(payload);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = content };
        if (mode != RequestMode.Buffered) request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (protocol == ProviderProtocol.Anthropic) request.Headers.Add("anthropic-version", "2023-06-01");
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            var trimmedKey = apiKey.Trim();
            if (protocol == ProviderProtocol.Anthropic) request.Headers.Add("x-api-key", trimmedKey);
            else if (protocol == ProviderProtocol.Gemini) request.Headers.Add("x-goog-api-key", trimmedKey);
            else request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", trimmedKey);
        }
        return request;
    }

    private static ProviderException ResponseError(HttpStatusCode status) => new(status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => L10n.Get("Core.ProviderAccessDenied"),
        HttpStatusCode.NotFound => L10n.Get("Core.ProviderNotFound"),
        HttpStatusCode.TooManyRequests => L10n.Get("Core.ProviderRateLimited"),
        _ => L10n.Get("Core.ProviderHttpError", (int)status)
    }, status);

    private static async Task<RequestMode> StreamingFallbackAsync(HttpResponseMessage response, RequestMode mode,
        ProviderProtocol protocol, CancellationToken token)
    {
        if (mode == RequestMode.Buffered) return mode;
        if (protocol == ProviderProtocol.Gemini && response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
            return RequestMode.Buffered;
        if (response.StatusCode is not (HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity))
            return mode;
        var error = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        if (mode == RequestMode.StreamedWithUsage && (error.Contains("stream_options", StringComparison.OrdinalIgnoreCase) ||
            error.Contains("include_usage", StringComparison.OrdinalIgnoreCase)))
            return RequestMode.Streamed;
        if (error.Contains("stream", StringComparison.OrdinalIgnoreCase) &&
            (error.Contains("support", StringComparison.OrdinalIgnoreCase) || error.Contains("unexpected", StringComparison.OrdinalIgnoreCase) ||
             error.Contains("not allowed", StringComparison.OrdinalIgnoreCase) || error.Contains("不支持", StringComparison.Ordinal)))
            return RequestMode.Buffered;
        return mode;
    }

    private static void ReadBuffered(JsonElement root, ProviderReply reply, ProviderProtocol protocol)
    {
        reply.ReadUsage(root, protocol);
        if (protocol == ProviderProtocol.Gemini)
        {
            ReadGeminiChunk(root, reply, measured: false);
        }
        else if (protocol == ProviderProtocol.Anthropic)
        {
            reply.FinishReason = GetString(root, "stop_reason");
            if (TryGet(root, "content", out var blocks)) reply.Append(ReadTextBlocks(blocks), measured: false);
        }
        else if (TryGetFirstChoice(root, out var choice))
        {
            reply.FinishReason = GetString(choice, "finish_reason");
            if (TryGet(choice, "message", out var message)) reply.Append(ReadContent(message), measured: false);
        }
    }

    private static void ValidateFinishReason(string? reason)
    {
        if (reason is "length" or "max_tokens" or "MAX_TOKENS")
            throw new ProviderException(L10n.Get("Core.ProviderOutputLimit"));
        if (reason is "content_filter" or "refusal" or "SAFETY" or "RECITATION" or "PROHIBITED_CONTENT" or "BLOCKLIST" or "SPII")
            throw new ProviderException(L10n.Get("Core.ProviderOutputRefused"));
    }

    private static bool TryGetFirstChoice(JsonElement root, out JsonElement choice)
    {
        choice = default;
        if (!TryGet(root, "choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            return false;
        choice = choices[0];
        return true;
    }

    private static string? ReadContent(JsonElement message)
    {
        if (!TryGet(message, "content", out var content)) return null;
        return content.ValueKind == JsonValueKind.String ? content.GetString() : ReadTextBlocks(content);
    }

    private static string? GetString(JsonElement element, string property) =>
        TryGet(element, property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private enum RequestMode { Buffered, Streamed, StreamedWithUsage }

    private static string? ReadTextBlocks(JsonElement blocks)
    {
        if (blocks.ValueKind != JsonValueKind.Array) return null;

        var text = new List<string>();
        foreach (JsonElement block in blocks.EnumerateArray())
        {
            if (TryGet(block, "type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "text" &&
                TryGet(block, "text", out var value) && value.ValueKind == JsonValueKind.String)
            {
                text.Add(value.GetString()!);
            }
        }

        return string.Join("", text);
    }

    private static bool TryGet(JsonElement element, string property, out JsonElement value)
    {
        value = default;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out value);
    }
}
