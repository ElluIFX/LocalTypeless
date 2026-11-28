using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenTypeless.Core;

[Flags]
public enum RoleContext { None = 0, Selection = 1, Clipboard = 2 }

public sealed record RoleRoute(RoleSettings? Role, string Input, string OriginalText)
{
    public RoleContext Context => RoleRouter.GetRequiredContext(Role);
}

public static partial class RoleRouter
{
    [GeneratedRegex(@"\{\{(input|selection|clipboard)\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex Variables();

    public static RoleRoute Resolve(AppSettings settings, string transcript, Guid? explicitRoleId = null)
    {
        string spoken = transcript.Trim();
        if (string.IsNullOrWhiteSpace(spoken)) return new(null, "", "");

        if (explicitRoleId is Guid roleId)
        {
            RoleSettings? explicitRole = settings.Roles.FirstOrDefault(role => role.Id == roleId && role.Enabled);
            return CreateRoute(explicitRole, spoken, spoken, settings.Vocabulary);
        }

        string normalized = spoken.TrimStart(Separators);
        var prefixRoles = settings.Roles.Where(role => role.Kind == RoleKind.Custom && role.Enabled)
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

        return CreateRoute(FindOrdinaryRole(settings), spoken, spoken, settings.Vocabulary);
    }

    public static RoleContext GetRequiredContext(RoleSettings? role)
    {
        var context = RoleContext.None;
        if (role is null) return context;

        foreach (Match match in Variables().Matches(role.Prompt))
        {
            context |= match.Groups[1].Value switch
            {
                "selection" => RoleContext.Selection,
                "clipboard" => RoleContext.Clipboard,
                _ => RoleContext.None
            };
        }

        return context;
    }

    internal static string UseFieldReferences(string template) =>
        Variables().Replace(template, match => $"`{match.Groups[1].Value}`");

    internal static string NormalizePrefix(string prefix) => prefix.Trim(Separators);

    private static readonly char[] Separators =
        [' ', '\t', '\r', '\n', '\u3000', ',', '，', ':', '：', '.', '。', '、', '!', '！', '?', '？', ';', '；'];

    private static RoleSettings? FindOrdinaryRole(AppSettings settings)
    {
        if (settings.PolishEnabled)
        {
            RoleSettings? polish = settings.Roles.FirstOrDefault(role => role.Kind == RoleKind.Polish && role.Enabled);
            if (polish is not null) return polish;
        }

        return settings.DefaultRoleEnabled
            ? settings.Roles.FirstOrDefault(role => role.Kind == RoleKind.Default && role.Enabled)
            : null;
    }

    private static RoleRoute CreateRoute(RoleSettings? role, string payload, string original, List<VocabularyEntry> vocabulary) =>
        new(role, Vocabulary.Apply(payload, vocabulary), original);
}

public enum RoleOutcome { Raw, Processed, Fallback, Failed }

public enum RoleRecovery { None, Retry, RecordAgain }

public sealed record RoleResult(string Text, RoleOutcome Outcome, string? Error = null)
{
    public RoleRecovery Recovery { get; init; }
}

public sealed class RolePipeline(HttpClient client, ICredentialStore credentials)
{
    private static readonly JsonSerializerOptions DataJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly ProviderClient _provider = new(client);

    public async Task<RoleResult> ProcessAsync(AppSettings settings, RoleRoute route, string? selection, string? clipboard,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (route.Role is not { } role) return new(route.Input, RoleOutcome.Raw);

        var context = route.Context;
        if (context.HasFlag(RoleContext.Selection) && string.IsNullOrWhiteSpace(selection))
            return Failure(role, route, L10n.Get("Core.RoleSelectionUnavailable"), RoleRecovery.RecordAgain);
        if (context.HasFlag(RoleContext.Clipboard) && string.IsNullOrWhiteSpace(clipboard))
            return Failure(role, route, L10n.Get("Core.RoleClipboardUnavailable"), RoleRecovery.RecordAgain);
        if (context == RoleContext.None && string.IsNullOrWhiteSpace(route.Input))
            return new(route.OriginalText, RoleOutcome.Failed, L10n.Get("Core.RoleEmptyInput"))
            {
                Recovery = RoleRecovery.RecordAgain
            };

        var provider = settings.Providers.Find(provider => provider.Id == role.ProviderId);
        if (provider is null || string.IsNullOrWhiteSpace(role.Model))
        {
            return Failure(role, route, L10n.Get("Core.RoleModelMissing"));
        }

        try
        {
            string instructions = L10n.Get("Core.RoleDataBoundary") + "\n\n" + RoleRouter.UseFieldReferences(role.Prompt);
            var fields = new Dictionary<string, string> { ["input"] = route.Input };
            if (context.HasFlag(RoleContext.Selection)) fields.Add("selection", selection!);
            if (context.HasFlag(RoleContext.Clipboard)) fields.Add("clipboard", clipboard!);
            string? apiKey = credentials.Get(provider.Id);
            string output = await _provider.CompleteRoleAsync(provider, role, instructions,
                JsonSerializer.Serialize(fields, DataJson), apiKey, cancellationToken).ConfigureAwait(false);
            return new(output, RoleOutcome.Processed);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failure(role, route, L10n.Get("Core.RoleProviderTimeout"));
        }
        catch (HttpRequestException)
        {
            return Failure(role, route, L10n.Get("Core.RoleProviderUnreachable"));
        }
        catch (Exception exception) when (exception is CryptographicException or IOException or UnauthorizedAccessException)
        {
            return Failure(role, route, L10n.Get("Core.RoleProviderReadFailed"));
        }
        catch (Exception exception) when (exception is ProviderException or ArgumentException)
        {
            return Failure(role, route, exception.Message);
        }
    }

    private static RoleResult Failure(RoleSettings role, RoleRoute route, string message, RoleRecovery recovery = RoleRecovery.Retry) =>
        role.Kind is RoleKind.Polish or RoleKind.Default
            ? new(route.Input, RoleOutcome.Fallback, message) { Recovery = recovery }
            : new(route.OriginalText, RoleOutcome.Failed, message) { Recovery = recovery };
}
