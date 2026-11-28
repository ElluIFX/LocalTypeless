using System.Net;
using System.Text.Json;
using OpenTypeless.Core;

Require(L10n.ResolveLanguage("system", ["fr-FR", "zh-Hans-SG", "en-GB"]) == "zh-CN" &&
    L10n.ResolveLanguage("en-US", ["zh-CN"]) == "en-US" &&
    L10n.ResolveLanguage(null, ["fr-FR"]) == "en-US", "UI preference and supported language fallback");
L10n.Apply("zh-CN");
Require(L10n.Get("Editor.Save") == "保存", "Chinese satellite is available");
L10n.Apply("en-US");
Require(L10n.Get("Editor.Save") == "Save", "English resources are available");

using var temporary = new TestDirectory();
string directory = temporary.Path;
var store = new SettingsStore(directory);
AppSettings initial = store.Load();
Require(!initial.PolishEnabled && !initial.DefaultRoleEnabled && initial.Roles.Count == 3, "Initial raw dictation");
ProviderSettings openAi = new() { Name = "OpenAI fixture", BaseUrl = "https://example.test/proxy/v1/" };
ProviderSettings anthropic = openAi with { Id = Guid.NewGuid(), Name = "Anthropic fixture", Protocol = ProviderProtocol.Anthropic };
RoleSettings polish = initial.Roles.Single(role => role.Kind == RoleKind.Polish) with
    { ProviderId = openAi.Id, Model = "demo", Temperature = 0.25, MaxOutputTokens = 1024 };
RoleSettings shortRole = new() { Name = "Short", TriggerPrefix = "翻译", ProviderId = anthropic.Id, Model = "demo" };
RoleSettings longRole = shortRole with { Id = Guid.NewGuid(), TriggerPrefix = "翻译一下", Prompt = "{{input}} + {{selection}}" };
AppSettings settings = initial with
{
    Roles = [polish, shortRole, longRole],
    Providers = [openAi, anthropic],
    PolishEnabled = true,
    Vocabulary = [new("凯瑟", "Kaiser"), new("Kaiser", "Incorrect second pass"), new("box", "crate")]
};
store.Save(settings);
settings = store.Load();
Require(settings.Roles.Count == 3 && settings.Providers.Count == 2, "Settings round trip");
Hotkey mouseChord = new(2, [0x46, 0x05, 0x46], TriggerMode.Hybrid);
Require(mouseChord == new Hotkey(2, [0x05, 0x46], TriggerMode.Hybrid) && mouseChord.Keys.Count == 2,
    "Hotkey normalizes keys and compares by value");
var chordSettings = settings with { Shortcut = mouseChord };
store.Save(chordSettings);
Require(store.Load().Shortcut == mouseChord, "Hotkey mode and mouse chord round trip");
var conflicting = shortRole with { Shortcut = new Hotkey(0, 0x05, TriggerMode.Hold) };
try
{
    store.Save(chordSettings with { Roles = [conflicting] });
    throw new InvalidOperationException("Ambiguous chord was accepted");
}
catch (ArgumentException) { }
Require(store.Load().Shortcut == mouseChord && store.Load().Roles.Count == 3, "Conflicting hotkey preserves settings");
Hotkey onlyModifiers = new(2 | 4, [], TriggerMode.Hold);
store.Save(settings with { Shortcut = onlyModifiers });
Require(store.Load().Shortcut == onlyModifiers && onlyModifiers.VirtualKey == 0 && onlyModifiers.ToString() == "Ctrl+Shift",
    "Modifier-only chord and its mode are persisted");
Require(onlyModifiers.IsChordPrefixOf(new Hotkey(2 | 4, 0x46)), "Modifier-only prefix conflict");

var hold = new RecordingGesture(TriggerMode.Hold);
Require(!hold.ShouldFinish(true, TimeSpan.FromMilliseconds(200)), "Repeated hold down does not finish");
Require(hold.ShouldFinish(false, TimeSpan.FromMilliseconds(200)), "Hold finishes on release");
Require(!hold.ShouldFinish(false, TimeSpan.FromMilliseconds(201)), "Hold ignores repeated release");

var toggle = new RecordingGesture(TriggerMode.Toggle);
Require(!toggle.ShouldFinish(true, TimeSpan.FromMilliseconds(500)), "Repeated toggle down does not finish");
Require(!toggle.ShouldFinish(false, TimeSpan.FromMilliseconds(600)), "Toggle release keeps recording");
Require(toggle.ShouldFinish(true, TimeSpan.FromMilliseconds(700)), "Toggle finishes on second press");

var quickHybrid = new RecordingGesture(TriggerMode.Hybrid);
Require(!quickHybrid.ShouldFinish(true, TimeSpan.FromMilliseconds(300)), "Repeated hybrid down does not finish");
Require(!quickHybrid.ShouldFinish(false, TimeSpan.FromMilliseconds(349)), "Hybrid keeps recording below threshold");
Require(quickHybrid.ShouldFinish(true, TimeSpan.FromMilliseconds(800)), "Quick hybrid finishes on second press");

var longHybrid = new RecordingGesture(TriggerMode.Hybrid);
Require(!longHybrid.ShouldFinish(true, TimeSpan.FromMilliseconds(350)), "Hybrid reaches threshold while still recording");
Require(longHybrid.ShouldFinish(false, TimeSpan.FromMilliseconds(350)), "Hybrid finishes on release at threshold");
var configuredHybrid = new RecordingGesture(TriggerMode.Hybrid, 600);
Require(!configuredHybrid.ShouldFinish(false, TimeSpan.FromMilliseconds(599)), "Hybrid uses the configured threshold");
Require(new RecordingGesture(TriggerMode.Hybrid, 600).ShouldFinish(false, TimeSpan.FromMilliseconds(600)),
    "Hybrid finishes at the configured threshold");
Require(RoleRouter.GetPotentialContext(settings) == RoleContext.Selection, "Prefix role context availability");
Require(RoleRouter.Resolve(settings, "翻译一下，凯瑟", shortRole.Id).Role?.Id == shortRole.Id, "Explicit shortcut priority");
RoleRoute route = RoleRouter.Resolve(settings, "，翻译一下，凯瑟 boxing box");
Require(route.Role?.Id == longRole.Id && route.Input == "Kaiser boxing crate", "Longest trigger and simultaneous correction");
Require(RoleRouter.Expand("{{input}} {{selection}}", "{{selection}}", "selected", null) == "{{selection}} selected", "Template values are not recursively expanded");

store.Credentials.Set(openAi.Id, "fixture-openai-secret");
store.Credentials.Set(anthropic.Id, "fixture-anthropic-secret");
Require(store.Credentials.Get(openAi.Id) == "fixture-openai-secret", "DPAPI round trip");
Require(!File.ReadAllText(Path.Combine(directory, "settings.json")).Contains("fixture-openai-secret"), "Secret excluded from settings");
Require(!File.ReadAllText(Directory.GetFiles(Path.Combine(directory, "credentials"))[0]).Contains("fixture-"), "Encrypted credential storage");

int calls = 0;
using var http = new HttpClient(new FixtureHandler(async (request, cancellationToken) =>
{
    calls++;
    using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
    Require(request.Method == HttpMethod.Post, "POST protocol");
    Require(body.RootElement.GetProperty("model").GetString() == "demo", "Model request field");
    string? prompt = body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
    if (request.RequestUri!.AbsolutePath == "/proxy/v1/messages")
    {
        Require(request.Headers.GetValues("x-api-key").Single() == "fixture-anthropic-secret", "Anthropic authentication");
        Require(request.Headers.GetValues("anthropic-version").Single() == "2023-06-01", "Anthropic version");
        Require(body.RootElement.GetProperty("max_tokens").GetInt32() == 2048, "Anthropic output limit");
        Require(prompt == "Kaiser boxing crate + context", "Anthropic exact prompt");
        return Response(HttpStatusCode.OK, """{"content":[{"type":"thinking","thinking":"hidden"},{"type":"text","text":"First"},{"type":"text","text":" second"}]}""");
    }

    Require(request.RequestUri.AbsolutePath == "/proxy/v1/chat/completions", "OpenAI provider path");
    Require(request.Headers.Authorization?.Parameter == "fixture-openai-secret", "OpenAI authentication");
    Require(prompt!.Contains("Kaiser"), "OpenAI assembled prompt");
    Require(body.RootElement.GetProperty("temperature").GetDouble() == 0.25, "OpenAI temperature");
    Require(body.RootElement.GetProperty("max_completion_tokens").GetInt32() == 1024, "OpenAI output limit");
    return prompt.Contains("successful response")
        ? Response(HttpStatusCode.OK, """{"choices":[{"message":{"content":"OpenAI output"}}]}""")
        : Response(HttpStatusCode.OK, """{"choices":[{"message":{"content":""}}]}""");
}));
var pipeline = new RolePipeline(http, store.Credentials);
RoleResult success = await pipeline.ProcessAsync(settings, route, "context", "not sent");
Require(success.Outcome == RoleOutcome.Processed && success.Text == "First second", "Anthropic response");
RoleResult missingContext = await pipeline.ProcessAsync(settings, route, null, null);
Require(missingContext.Outcome == RoleOutcome.Failed && missingContext.Text == route.OriginalText && calls == 1, "Explicit failure recovery");
RoleResult fallback = await pipeline.ProcessAsync(settings, RoleRouter.Resolve(settings, "凯瑟"), null, null);
Require(fallback.Outcome == RoleOutcome.Fallback && fallback.Text == "Kaiser" && calls == 2, "Blank polish response falls back without a second request");
RoleResult openAiSuccess = await pipeline.ProcessAsync(settings, RoleRouter.Resolve(settings, "凯瑟 successful response"), null, null);
Require(openAiSuccess.Outcome == RoleOutcome.Processed && openAiSuccess.Text == "OpenAI output", "OpenAI successful response");
RoleResult triggerOnly = await pipeline.ProcessAsync(settings, RoleRouter.Resolve(settings, "翻译一下"), null, null);
Require(triggerOnly.Outcome == RoleOutcome.Failed && triggerOnly.Text == "翻译一下" && calls == 3, "Trigger-only session remains recoverable");

var stats = new StatisticsStore(directory);
Guid sessionId = Guid.NewGuid();
var count = stats.Record(sessionId, "语音 isn't 123", TimeSpan.FromSeconds(5));
Require(count == new DictationStatistics(1, 4, TimeSpan.FromSeconds(5)), "Aggregate counting");
Require(new StatisticsStore(directory).Record(sessionId, "retry", TimeSpan.FromSeconds(10)) == count, "Persisted deduplication");
using var installation = new TestDirectory();
var portableDirectory = Path.Combine(installation.Path, "Resources", "Config");
var portableStore = new SettingsStore(portableDirectory);
portableStore.InitializeFrom(directory);
Require(portableStore.Load().Shortcut == onlyModifiers && new StatisticsStore(portableDirectory).Load() == count,
    "Portable configuration imports settings and statistics");
Require(portableStore.Credentials.Get(openAi.Id) == store.Credentials.Get(openAi.Id), "Portable credentials decrypt for the same user");
portableStore.Save(initial);
portableStore.Credentials.Delete(openAi.Id);
portableStore.InitializeFrom(directory);
Require(portableStore.Load().Shortcut == initial.Shortcut && portableStore.Credentials.Get(openAi.Id) is null,
    "Later starts preserve portable edits and deleted credentials");
store.Credentials.Delete(openAi.Id);
Require(store.Credentials.Get(openAi.Id) is null, "Credential removal");
Console.WriteLine("Core checks passed.");

static void Require(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
}

static HttpResponseMessage Response(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body) };

sealed class FixtureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
}

sealed class TestDirectory : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("OpenTypeless.CoreChecks-").FullName;
    public void Dispose() => Directory.Delete(Path, recursive: true);
}
