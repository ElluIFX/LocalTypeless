using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalTypeless.Core;

[Flags]
public enum RoleContext { None = 0, Selection = 1, Clipboard = 2, Hotword = 4 }

public sealed record RoleRoute(RoleSettings? Role, string Input, string OriginalText)
{
    public RoleContext Context => RoleRouter.GetRequestedContext(Role);
}

public static partial class RoleRouter
{
    [GeneratedRegex(@"\{\{(input|selection|clipboard|hotword)\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex Variables();

    public static RoleRoute Resolve(AppSettings settings, string transcript, Guid? explicitRoleId = null)
    {
        string spoken = transcript.Trim();
        if (string.IsNullOrWhiteSpace(spoken)) return new(null, "", "");

        if (explicitRoleId is Guid roleId)
        {
            RoleSettings? explicitRole = settings.Roles.FirstOrDefault(role => role.Id == roleId && role.Enabled && role.Kind == RoleKind.Custom);
            return CreateRoute(explicitRole, spoken, spoken, settings.Vocabulary);
        }

        string normalized = spoken.TrimStart(Separators);
        var prefixRoles = settings.Roles.Where(role => role.Enabled && role.Kind == RoleKind.Custom)
            .Select(role => (Role: role, Prefix: NormalizePrefix(role.TriggerPrefix)))
            .Where(item => item.Prefix.Length != 0)
            .OrderByDescending(item => item.Prefix.Length);
        foreach (var (role, prefix) in prefixRoles)
        {
            if (!normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !Vocabulary.HasBoundaryAfter(normalized, prefix.Length, prefix))
            {
                continue;
            }

            string payload = normalized[prefix.Length..].TrimStart(Separators);
            return CreateRoute(role, payload, spoken, settings.Vocabulary);
        }

        var polish = settings.Roles.Find(role => role.Kind == RoleKind.Polish && role.Enabled);
        return CreateRoute(polish, spoken, spoken, settings.Vocabulary);
    }

    public static RoleContext GetRequestedContext(RoleSettings? role)
    {
        var context = RoleContext.None;
        if (role is null) return context;

        foreach (Match match in Variables().Matches(role.Prompt))
        {
            context |= match.Groups[1].Value switch
            {
                "selection" => RoleContext.Selection,
                "clipboard" => RoleContext.Clipboard,
                "hotword" => RoleContext.Hotword,
                _ => RoleContext.None
            };
        }

        return context;
    }

    internal static string NormalizePrefix(string prefix) => prefix.Trim(Separators);

    private static readonly char[] Separators =
        [' ', '\t', '\r', '\n', '\u3000', ',', '，', ':', '：', '.', '。', '、', '!', '！', '?', '？', ';', '；'];

    private static RoleRoute CreateRoute(RoleSettings? role, string payload, string original, List<VocabularyEntry> vocabulary) =>
        new(role, Vocabulary.Apply(payload, vocabulary), original);
}

public enum RoleOutcome { Raw, Processed, Failed }

public enum RoleRecovery { None, Retry, RecordAgain }

public sealed record RoleResult(string Text, RoleOutcome Outcome, string? Error = null)
{
    public RoleRecovery Recovery { get; init; }
}

public sealed class RolePipeline(ProviderClient providerClient, ICredentialStore credentials)
{
    public RolePipeline(HttpClient client, ICredentialStore credentials) : this(new ProviderClient(client), credentials) { }

    private static readonly JsonSerializerOptions DataJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public async Task<RoleResult> ProcessAsync(AppSettings settings, RoleRoute route, string? selection, string? clipboard,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (route.Role is not { } role) return new(route.Input, RoleOutcome.Raw);

        var context = route.Context;
        selection = context.HasFlag(RoleContext.Selection) ? selection ?? "" : "";
        clipboard = context.HasFlag(RoleContext.Clipboard) ? clipboard ?? "" : "";
        if (string.IsNullOrWhiteSpace(route.Input) && string.IsNullOrWhiteSpace(selection) && string.IsNullOrWhiteSpace(clipboard))
            return Failure(route, L10n.Get("Core.RoleEmptyInput"), RoleRecovery.RecordAgain);

        var provider = settings.Providers.Find(provider => provider.Id == role.ProviderId);
        if (provider is null || string.IsNullOrWhiteSpace(provider.Model))
        {
            return Failure(route, L10n.Get("Core.RoleModelMissing"));
        }

        try
        {
            string instructions = L10n.Get("Core.RoleDataBoundary") + "\n\n" + role.Prompt.ReplaceLineEndings("\n");
            var fields = new Dictionary<string, object> { ["input"] = route.Input };
            if (context.HasFlag(RoleContext.Selection)) fields.Add("selection", selection);
            if (context.HasFlag(RoleContext.Clipboard)) fields.Add("clipboard", clipboard);
            if (context.HasFlag(RoleContext.Hotword)) fields.Add("hotword", Vocabulary.PreferredTerms(settings.Vocabulary));
            string? apiKey = credentials.Get(provider.CredentialKey);
            string output = await providerClient.CompleteWithInstructionsAsync(provider, instructions,
                JsonSerializer.Serialize(fields, DataJson), apiKey, cancellationToken).ConfigureAwait(false);
            return new(output, RoleOutcome.Processed);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failure(route, L10n.Get("Core.RoleProviderTimeout"));
        }
        catch (HttpRequestException)
        {
            return Failure(route, L10n.Get("Core.RoleProviderUnreachable"));
        }
        catch (Exception exception) when (exception is CryptographicException or IOException or UnauthorizedAccessException)
        {
            return Failure(route, L10n.Get("Core.RoleProviderReadFailed"));
        }
        catch (Exception exception) when (exception is ProviderException or ArgumentException)
        {
            return Failure(route, exception.Message);
        }
    }

    private static RoleResult Failure(RoleRoute route, string message, RoleRecovery recovery = RoleRecovery.Retry) =>
        new(route.OriginalText, RoleOutcome.Failed, message) { Recovery = recovery };
}
