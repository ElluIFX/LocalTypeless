using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LocalTypeless.Core;

public sealed class SettingsStore(string directory)
{
    private readonly string _path = Path.Combine(directory, "settings.json");

    public DpapiCredentialStore Credentials { get; } = new(Path.Combine(directory, "credentials"));

    public AppSettings Load()
    {
        using var document = JsonFile.Read<JsonDocument>(_path);
        if (document is null || JsonFile.Deserialize<AppSettings>(document.RootElement) is not { } settings)
            return new AppSettings();
        settings = MigrateRoleModels(settings, document.RootElement);
        if (settings.Speech is { } speech)
        {
            if (document.RootElement.TryGetProperty(nameof(AppSettings.Speech), out var savedSpeech) &&
                savedSpeech.ValueKind == JsonValueKind.Object &&
                !savedSpeech.TryGetProperty(nameof(LocalSpeechSettings.ReleasePolicy), out _) &&
                savedSpeech.TryGetProperty("ReleaseAfterUse", out var releaseAfterUse) && releaseAfterUse.ValueKind == JsonValueKind.True)
                settings = settings with { Speech = speech with { ReleasePolicy = ModelReleasePolicy.Immediately } };
            else if (!Enum.IsDefined(speech.ReleasePolicy))
                settings = settings with { Speech = speech with { ReleasePolicy = ModelReleasePolicy.Never } };
        }
        if (document.RootElement.TryGetProperty("PolishEnabled", out var polish) && polish.ValueKind == JsonValueKind.False)
        {
            settings = settings with
            {
                Roles = settings.Roles.Select(role => role.Kind == RoleKind.Polish ? role with { Enabled = false } : role).ToList()
            };
        }
        return BuiltInRoles.UpgradeRoles(settings);
    }

    private static AppSettings MigrateRoleModels(AppSettings settings, JsonElement document)
    {
        if (!document.TryGetProperty(nameof(AppSettings.Roles), out var savedRoles)) return settings;
        var legacy = JsonFile.Deserialize<List<LegacyRoleModel>>(savedRoles)?
            .Where(role => !string.IsNullOrWhiteSpace(role.Model)).ToDictionary(role => role.Id);
        if (legacy is null || legacy.Count == 0) return settings;

        var services = settings.Providers.ToList();
        var modelsByService = new Dictionary<Guid, List<ProviderSettings>>();
        var roles = new List<RoleSettings>(settings.Roles.Count);
        foreach (var role in settings.Roles)
        {
            var service = settings.Providers.Find(item => item.Id == role.ProviderId);
            if (service is null || !legacy.TryGetValue(role.Id, out var old))
            {
                roles.Add(role);
                continue;
            }

            if (!modelsByService.TryGetValue(service.Id, out var models))
            {
                models = [service];
                modelsByService.Add(service.Id, models);
            }
            string model = old.Model!.Trim();
            var profile = models.Find(item => item.Model == model && item.Temperature == old.Temperature &&
                item.TopP == old.TopP && item.MaxOutputTokens == old.MaxOutputTokens);
            if (profile is null)
            {
                profile = service with { Model = model, Temperature = old.Temperature, TopP = old.TopP, MaxOutputTokens = old.MaxOutputTokens };
                if (string.IsNullOrWhiteSpace(models[0].Model))
                {
                    services[services.IndexOf(service)] = models[0] = profile;
                }
                else
                {
                    profile = profile with { Id = Guid.NewGuid(), Name = $"{service.Name} ({models.Count + 1})", CredentialId = service.CredentialKey };
                    models.Add(profile);
                    services.Add(profile);
                }
            }
            roles.Add(role with { ProviderId = profile.Id });
        }

        return settings with { Providers = services, Roles = roles };
    }

    private sealed record LegacyRoleModel(Guid Id, string? Model, double? Temperature, double? TopP, int? MaxOutputTokens);

    public void InitializeFrom(string previousDirectory)
    {
        if (File.Exists(_path)) return;
        Directory.CreateDirectory(directory);
        var oldCredentials = Path.Combine(previousDirectory, "credentials");
        if (Directory.Exists(oldCredentials))
        {
            foreach (var file in Directory.EnumerateFiles(oldCredentials, "*.dat"))
            {
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _))
                    Import(file, Path.Combine(directory, "credentials", Path.GetFileName(file)));
            }
        }
        Import(Path.Combine(previousDirectory, "statistics.json"), Path.Combine(directory, "statistics.json"));
        // Install settings last so an interrupted import can resume on the next start.
        if (File.Exists(Path.Combine(previousDirectory, "settings.json")))
            Import(Path.Combine(previousDirectory, "settings.json"), _path);
        else
            Save(new AppSettings());
    }

    private static void Import(string source, string destination)
    {
        if (File.Exists(source) && !File.Exists(destination))
            JsonFile.WriteBytes(destination, File.ReadAllBytes(source));
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Validate(settings);
        JsonFile.Write(_path, settings);
    }

    public static void Validate(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Speech.ValidateEngineOptions();
        if (settings.HoldThresholdMilliseconds is < 100 or > 1000)
            throw new ArgumentOutOfRangeException(nameof(settings), L10n.Get("Core.HoldThresholdRange"));
        if (settings.Roles.Select(role => role.Id).Distinct().Count() != settings.Roles.Count ||
            settings.Providers.Select(provider => provider.Id).Distinct().Count() != settings.Providers.Count)
        {
            throw new ArgumentException(L10n.Get("Core.DuplicateIdentifier"));
        }

        var activeRoles = settings.Roles.Where(role => role.Kind == RoleKind.Custom && role.Enabled).ToArray();
        var shortcuts = activeRoles.Where(role => role.Shortcut is not null).Select(role => (role.Name, Key: role.Shortcut!)).ToList();
        if (settings.DefaultShortcut is { } defaultShortcut)
            shortcuts.Insert(0, (L10n.Get("Core.DictationRole"), defaultShortcut));
        if (shortcuts.Any(item => item.Key.UsesPrimaryMouseButtons))
            throw new ArgumentException(L10n.Get("Core.PrimaryMouseButtonsReserved"));
        for (int first = 0; first < shortcuts.Count; first++)
        {
            for (int second = first + 1; second < shortcuts.Count; second++)
            {
                var left = shortcuts[first];
                var right = shortcuts[second];
                if (Hotkey.ChordsOverlap(left.Key.MatchingKeys(), right.Key.MatchingKeys()))
                {
                    throw new ArgumentException(L10n.Get("Core.ShortcutCollision", left.Name, left.Key, right.Name, right.Key));
                }
            }
        }

        var prefixes = activeRoles.Where(role => !string.IsNullOrWhiteSpace(role.TriggerPrefix))
            .Select(role => (role.Name, Prefix: RoleRouter.NormalizePrefix(role.TriggerPrefix))).ToArray();
        foreach (var (name, prefix) in prefixes)
        {
            if (prefix.Length == 0) throw new ArgumentException(L10n.Get("Core.InvalidRolePrefix", name));
        }

        var duplicate = prefixes.GroupBy(item => item.Prefix, StringComparer.OrdinalIgnoreCase).FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new ArgumentException(L10n.Get("Core.DuplicateRolePrefix", duplicate.Key, string.Join(L10n.Get("Core.ListSeparator"), duplicate.Select(item => item.Name))));
        }

        foreach (ProviderSettings provider in settings.Providers)
        {
            ProviderClient.GetEndpoint(provider);
            ProviderClient.ValidateGenerationOptions(provider);
        }
    }
}

public interface ICredentialStore
{
    string? Get(Guid providerId);
    void Set(Guid providerId, string secret);
    void Delete(Guid providerId);
}

public sealed class DpapiCredentialStore(string directory) : ICredentialStore
{
    public bool Exists(Guid providerId) => File.Exists(FilePath(providerId));

    public string? Get(Guid providerId)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (ReadProtected(FilePath(providerId)) is not { } encrypted) return null;

        byte[] plaintext = Unprotect(encrypted, providerId);
        try
        {
            return Encoding.UTF8.GetString(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public void Set(Guid providerId, string secret)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        byte[] plaintext = Encoding.UTF8.GetBytes(secret);
        try
        {
            JsonFile.WriteBytes(FilePath(providerId), Protect(plaintext, providerId));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public void Delete(Guid providerId) => File.Delete(FilePath(providerId));

    public void Update(Guid providerId, string? secret, Action commit)
    {
        var path = FilePath(providerId);
        var previous = ReadProtected(path);
        if (secret is not null) Set(providerId, secret);
        else if (previous is not null) File.Delete(path);
        try { commit(); }
        catch
        {
            if (previous is not null) JsonFile.WriteBytes(path, previous);
            else if (secret is not null) File.Delete(path);
            throw;
        }
    }

    private static byte[]? ReadProtected(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private string FilePath(Guid providerId) => Path.Combine(directory, providerId.ToString("N") + ".dat");

    [SupportedOSPlatform("windows")]
    private static byte[] Protect(byte[] plaintext, Guid providerId) =>
        ProtectedData.Protect(plaintext, providerId.ToByteArray(), DataProtectionScope.CurrentUser);

    [SupportedOSPlatform("windows")]
    private static byte[] Unprotect(byte[] encrypted, Guid providerId) =>
        ProtectedData.Unprotect(encrypted, providerId.ToByteArray(), DataProtectionScope.CurrentUser);
}

internal static class JsonFile
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    internal static T? Deserialize<T>(JsonElement element) => element.Deserialize<T>(Options);

    public static T? Read<T>(string path) where T : class
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<T>(stream, Options);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    public static void Write<T>(string path, T value) => WriteBytes(path, JsonSerializer.SerializeToUtf8Bytes(value, Options));

    public static void WriteBytes(string path, byte[] bytes)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
