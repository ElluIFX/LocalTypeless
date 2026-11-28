using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace OpenTypeless.Core;

public sealed class ProviderException(string message, HttpStatusCode? statusCode = null) : Exception(message)
{
    public HttpStatusCode? StatusCode { get; } = statusCode;
}

public sealed class ProviderClient(HttpClient client)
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

    public Task<string> CompleteAsync(ProviderSettings provider, RoleSettings role, string prompt, string? apiKey,
        CancellationToken cancellationToken = default) =>
        CompleteCoreAsync(provider, role, null, prompt, apiKey, cancellationToken);

    internal Task<string> CompleteRoleAsync(ProviderSettings provider, RoleSettings role, string instructions, string data,
        string? apiKey, CancellationToken cancellationToken) =>
        CompleteCoreAsync(provider, role, instructions, data, apiKey, cancellationToken);

    private async Task<string> CompleteCoreAsync(ProviderSettings provider, RoleSettings role, string? instructions,
        string data, string? apiKey, CancellationToken cancellationToken)
    {
        Uri endpoint = GetEndpoint(provider);
        if (string.IsNullOrWhiteSpace(role.Model)) throw new ArgumentException(L10n.Get("Core.ModelNameRequired"));
        bool anthropic = provider.Protocol == ProviderProtocol.Anthropic;
        if (role.Temperature is double temperature &&
            (!double.IsFinite(temperature) || temperature < 0 || temperature > (anthropic ? 1 : 2)))
        {
            throw new ArgumentException(anthropic ? L10n.Get("Core.AnthropicTemperature") : L10n.Get("Core.OpenAiTemperature"));
        }

        if (role.MaxOutputTokens is <= 0) throw new ArgumentException(L10n.Get("Core.TokenLimitPositive"));

        var messages = new List<object>();
        if (!anthropic && instructions is not null) messages.Add(new { role = "system", content = instructions });
        messages.Add(new { role = "user", content = data });

        var body = new Dictionary<string, object>
        {
            ["model"] = role.Model.Trim(),
            ["messages"] = messages
        };
        if (role.Temperature.HasValue) body["temperature"] = role.Temperature.Value;
        if (anthropic)
        {
            if (instructions is not null) body["system"] = instructions;
            body["max_tokens"] = role.MaxOutputTokens ?? 2048;
        }
        else if (role.MaxOutputTokens.HasValue)
        {
            body["max_completion_tokens"] = role.MaxOutputTokens.Value;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(body) };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (anthropic) request.Headers.Add("anthropic-version", "2023-06-01");
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            if (apiKey.Contains('\r') || apiKey.Contains('\n')) throw new ArgumentException(L10n.Get("Core.InvalidApiKey"));
            if (anthropic)
                request.Headers.Add("x-api-key", apiKey.Trim());
            else
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        }

        using HttpResponseMessage response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            string error = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => L10n.Get("Core.ProviderAccessDenied"),
                HttpStatusCode.NotFound => L10n.Get("Core.ProviderNotFound"),
                HttpStatusCode.TooManyRequests => L10n.Get("Core.ProviderRateLimited"),
                _ => L10n.Get("Core.ProviderHttpError", (int)response.StatusCode)
            };
            throw new ProviderException(error, response.StatusCode);
        }

        try
        {
            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            string? output = anthropic ? ReadAnthropic(document.RootElement) : ReadOpenAi(document.RootElement);
            if (string.IsNullOrWhiteSpace(output)) throw new ProviderException(L10n.Get("Core.ProviderEmptyOutput"));
            cancellationToken.ThrowIfCancellationRequested();
            return output;
        }
        catch (JsonException)
        {
            throw new ProviderException(L10n.Get("Core.ProviderInvalidResponse"));
        }
    }

    private static string? ReadOpenAi(JsonElement root)
    {
        if (!TryGet(root, "choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            return null;

        JsonElement choice = choices[0];
        if (TryGet(choice, "finish_reason", out var finish) && finish.ValueKind == JsonValueKind.String)
        {
            if (finish.GetString() == "length") throw new ProviderException(L10n.Get("Core.ProviderOutputLimit"));
            if (finish.GetString() == "content_filter") throw new ProviderException(L10n.Get("Core.ProviderOutputRefused"));
        }

        if (!TryGet(choice, "message", out var message) || !TryGet(message, "content", out var content)) return null;
        return content.ValueKind == JsonValueKind.String ? content.GetString() : ReadTextBlocks(content);
    }

    private static string? ReadAnthropic(JsonElement root)
    {
        if (TryGet(root, "stop_reason", out var reason) && reason.ValueKind == JsonValueKind.String)
        {
            if (reason.GetString() == "max_tokens") throw new ProviderException(L10n.Get("Core.ProviderOutputLimit"));
            if (reason.GetString() == "refusal") throw new ProviderException(L10n.Get("Core.ProviderOutputRefused"));
        }

        return TryGet(root, "content", out var content) ? ReadTextBlocks(content) : null;
    }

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
