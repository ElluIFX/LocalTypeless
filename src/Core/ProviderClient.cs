using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace OpenTypeless.Core;

public sealed class ProviderException(string message, HttpStatusCode? statusCode = null) : Exception(message)
{
    public HttpStatusCode? StatusCode { get; } = statusCode;
}

public sealed partial class ProviderClient(HttpClient client, Action<ProviderSettings, ProviderMeasurements>? recordMeasurements = null)
{
    public static Uri GetEndpoint(ProviderSettings provider)
    {
        if (!Uri.TryCreate(provider.BaseUrl.Trim(), UriKind.Absolute, out Uri? baseUri) ||
            baseUri.Scheme is not ("https" or "http") || string.IsNullOrWhiteSpace(baseUri.Host) ||
            baseUri.Query.Length != 0 || baseUri.Fragment.Length != 0 || baseUri.UserInfo.Length != 0)
        {
            throw new ArgumentException(L10n.Get("Core.InvalidProviderBaseUrl"));
        }

        string path = baseUri.AbsolutePath.TrimEnd('/');
        if (path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("/messages", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(L10n.Get("Core.ProviderBaseUrlRequired"));
        }

        string resource = provider.Protocol switch
        {
            ProviderProtocol.OpenAI => "chat/completions",
            ProviderProtocol.Anthropic => "messages",
            _ => throw new ArgumentException(L10n.Get("Core.InvalidProviderProtocol"))
        };
        return new UriBuilder(baseUri) { Path = $"{path}/{resource}" }.Uri;
    }

    public Task<string> CompleteAsync(ProviderSettings provider, string prompt, string? apiKey,
        CancellationToken cancellationToken = default) =>
        CompleteCoreAsync(provider, null, prompt, apiKey, cancellationToken);

    internal Task<string> CompleteWithInstructionsAsync(ProviderSettings provider, string instructions, string data,
        string? apiKey, CancellationToken cancellationToken) =>
        CompleteCoreAsync(provider, instructions, data, apiKey, cancellationToken);

    internal static void ValidateGenerationOptions(ProviderSettings provider)
    {
        bool anthropic = provider.Protocol == ProviderProtocol.Anthropic;
        if (provider.Temperature is double temperature &&
            (!double.IsFinite(temperature) || temperature < 0 || temperature > (anthropic ? 1 : 2)))
        {
            throw new ArgumentException(anthropic ? L10n.Get("Core.AnthropicTemperature") : L10n.Get("Core.OpenAiTemperature"));
        }

        if (provider.TopP is double topP && (!double.IsFinite(topP) || topP is < 0 or > 1))
            throw new ArgumentException(L10n.Get("Core.TopPRange"));
        if (provider.MaxOutputTokens is <= 0) throw new ArgumentException(L10n.Get("Core.TokenLimitPositive"));
    }

    private async Task<string> CompleteCoreAsync(ProviderSettings provider, string? instructions,
        string data, string? apiKey, CancellationToken cancellationToken)
    {
        Uri endpoint = GetEndpoint(provider);
        if (string.IsNullOrWhiteSpace(provider.Model)) throw new ArgumentException(L10n.Get("Core.ModelNameRequired"));
        ValidateGenerationOptions(provider);
        bool anthropic = provider.Protocol == ProviderProtocol.Anthropic;

        var messages = new List<object>();
        if (!anthropic && instructions is not null) messages.Add(new { role = "system", content = instructions });
        messages.Add(new { role = "user", content = data });

        var body = new Dictionary<string, object>
        {
            ["model"] = provider.Model.Trim(),
            ["messages"] = messages
        };
        if (provider.Temperature is double temperature) body["temperature"] = temperature;
        if (provider.TopP is double topP) body["top_p"] = topP;
        if (anthropic)
        {
            if (instructions is not null) body["system"] = instructions;
            body["max_tokens"] = provider.MaxOutputTokens ?? 2048;
        }
        else if (provider.MaxOutputTokens is int limit)
        {
            body["max_completion_tokens"] = limit;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(client.Timeout);
        var token = deadline.Token;
        var measured = instructions is not null && recordMeasurements is not null;
        var mode = !measured ? RequestMode.Buffered : anthropic ? RequestMode.Streamed : RequestMode.StreamedWithUsage;
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            if (mode == RequestMode.Buffered) body.Remove("stream");
            else body["stream"] = true;
            if (mode == RequestMode.StreamedWithUsage) body["stream_options"] = new { include_usage = true };
            else body.Remove("stream_options");

            using var request = CreateRequest(endpoint, body, anthropic, apiKey, mode);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var fallback = await StreamingFallbackAsync(response, mode, token).ConfigureAwait(false);
                if (fallback == mode) throw ResponseError(response.StatusCode);
                mode = fallback;
                continue;
            }

            try
            {
                await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                var reply = new ProviderReply(started);
                if (string.Equals(response.Content.Headers.ContentType?.MediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
                    await ReadStreamAsync(stream, reply, anthropic, token).ConfigureAwait(false);
                else
                {
                    using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
                    ReadBuffered(document.RootElement, reply, anthropic);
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

    private static HttpRequestMessage CreateRequest(Uri endpoint, Dictionary<string, object> body, bool anthropic, string? apiKey,
        RequestMode mode)
    {
        if (apiKey?.Contains('\r') == true || apiKey?.Contains('\n') == true)
            throw new ArgumentException(L10n.Get("Core.InvalidApiKey"));
        var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(body) };
        if (mode != RequestMode.Buffered) request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (anthropic) request.Headers.Add("anthropic-version", "2023-06-01");
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            if (anthropic) request.Headers.Add("x-api-key", apiKey.Trim());
            else request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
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

    private static async Task<RequestMode> StreamingFallbackAsync(HttpResponseMessage response, RequestMode mode, CancellationToken token)
    {
        if (mode == RequestMode.Buffered || response.StatusCode is not (HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity))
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

    private static void ReadBuffered(JsonElement root, ProviderReply reply, bool anthropic)
    {
        reply.ReadUsage(root, anthropic);
        if (anthropic)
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
        if (reason is "length" or "max_tokens") throw new ProviderException(L10n.Get("Core.ProviderOutputLimit"));
        if (reason is "content_filter" or "refusal") throw new ProviderException(L10n.Get("Core.ProviderOutputRefused"));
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
