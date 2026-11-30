namespace LocalTypeless.Core;

public sealed record ProviderPreset(
    string Id,
    string Name,
    ProviderProtocol Protocol,
    string BaseUrl,
    string DefaultModel,
    bool RequiresApiKey = true);

public static class ProviderPresets
{
    public static IReadOnlyList<ProviderPreset> All { get; } = Array.AsReadOnly(
    [
        new ProviderPreset("deepseek", "DeepSeek", ProviderProtocol.OpenAI, "https://api.deepseek.com/v1", "deepseek-flash"),
        new ProviderPreset("openrouter", "OpenRouter", ProviderProtocol.OpenAI, "https://openrouter.ai/api/v1", "openai/gpt-6.1-terra"),
        new ProviderPreset("openai", "OpenAI", ProviderProtocol.OpenAI, "https://api.openai.com/v1", "gpt-6.1-terra"),
        new ProviderPreset("anthropic", "Anthropic", ProviderProtocol.Anthropic, "https://api.anthropic.com/v1", "claude-haiku-5-5"),
        new ProviderPreset("gemini", "Google Gemini", ProviderProtocol.Gemini, "https://generativelanguage.googleapis.com/v1beta", "gemini-4-hydrogen"),
        new ProviderPreset("siliconflow", "SiliconFlow", ProviderProtocol.OpenAI, "https://api.siliconflow.cn/v1", "Qwen/Qwen3.8-27B"),
        new ProviderPreset("ollama", "Ollama (Local)", ProviderProtocol.OpenAI, "http://127.0.0.1:11434/v1", "qwen3:8b", RequiresApiKey: false),
        new ProviderPreset("llamacpp", "llama.cpp (Local)", ProviderProtocol.OpenAI, "http://127.0.0.1:8080/v1", "qwen3-8b", RequiresApiKey: false)
    ]);
}
