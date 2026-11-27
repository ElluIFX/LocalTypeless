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
            throw new ArgumentException("请输入有效的 HTTP 或 HTTPS 基础地址");
        }

        string path = baseUri.AbsolutePath.TrimEnd('/');
        if (path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("/messages", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("请输入 API 基础地址，保留版本路径");
        }

        string resource = provider.Protocol switch
        {
            ProviderProtocol.OpenAI => "chat/completions",
            ProviderProtocol.Anthropic => "messages",
            _ => throw new ArgumentException("模型服务的 API 类型无效")
        };
        return new UriBuilder(baseUri) { Path = $"{path}/{resource}" }.Uri;
    }

    public async Task<string> CompleteAsync(ProviderSettings provider, RoleSettings role, string prompt, string? apiKey,
        CancellationToken cancellationToken = default)
    {
        Uri endpoint = GetEndpoint(provider);
        if (string.IsNullOrWhiteSpace(role.Model)) throw new ArgumentException("请输入模型名称");
        bool anthropic = provider.Protocol == ProviderProtocol.Anthropic;
        if (role.Temperature is double temperature &&
            (!double.IsFinite(temperature) || temperature < 0 || temperature > (anthropic ? 1 : 2)))
        {
            throw new ArgumentException(anthropic ? "Anthropic 温度范围为 0 至 1" : "OpenAI 温度范围为 0 至 2");
        }

        if (role.MaxOutputTokens is <= 0) throw new ArgumentException("最大输出长度必须大于零");

        var body = new Dictionary<string, object>
        {
            ["model"] = role.Model.Trim(),
            ["messages"] = new[] { new { role = "user", content = prompt } }
        };
        if (role.Temperature.HasValue) body["temperature"] = role.Temperature.Value;
        if (anthropic)
        {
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
            if (apiKey.Contains('\r') || apiKey.Contains('\n')) throw new ArgumentException("API 密钥格式无效");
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
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "模型服务拒绝访问，请检查 API 密钥",
                HttpStatusCode.NotFound => "模型或 API 地址不存在",
                HttpStatusCode.TooManyRequests => "模型服务请求过多，请稍后重试",
                _ => $"模型服务返回错误（HTTP {(int)response.StatusCode}）"
            };
            throw new ProviderException(error, response.StatusCode);
        }

        try
        {
            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            string? output = anthropic ? ReadAnthropic(document.RootElement) : ReadOpenAi(document.RootElement);
            if (string.IsNullOrWhiteSpace(output)) throw new ProviderException("模型服务未返回文本");
            cancellationToken.ThrowIfCancellationRequested();
            return output.Trim();
        }
        catch (JsonException)
        {
            throw new ProviderException("模型服务响应格式无效");
        }
    }

    private static string? ReadOpenAi(JsonElement root)
    {
        if (!TryGet(root, "choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            return null;

        JsonElement choice = choices[0];
        if (TryGet(choice, "finish_reason", out var finish) && finish.ValueKind == JsonValueKind.String)
        {
            if (finish.GetString() == "length") throw new ProviderException("模型输出超过长度限制");
            if (finish.GetString() == "content_filter") throw new ProviderException("模型服务拒绝输出");
        }

        if (!TryGet(choice, "message", out var message) || !TryGet(message, "content", out var content)) return null;
        return content.ValueKind == JsonValueKind.String ? content.GetString() : ReadTextBlocks(content);
    }

    private static string? ReadAnthropic(JsonElement root)
    {
        if (TryGet(root, "stop_reason", out var reason) && reason.ValueKind == JsonValueKind.String)
        {
            if (reason.GetString() == "max_tokens") throw new ProviderException("模型输出超过长度限制");
            if (reason.GetString() == "refusal") throw new ProviderException("模型服务拒绝输出");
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
