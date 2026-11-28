using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenTypeless.Core;

public sealed class SettingsStore(string directory)
{
    private readonly string _path = Path.Combine(directory, "settings.json");

    public ICredentialStore Credentials { get; } = new DpapiCredentialStore(Path.Combine(directory, "credentials"));

    public AppSettings Load() => JsonFile.Read<AppSettings>(_path) is { } settings
        ? BuiltInRoles.UpgradePrompts(settings)
        : new AppSettings();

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

        var activeRoles = settings.Roles.Where(role => role.Enabled && role.Kind == RoleKind.Custom).ToArray();
        var shortcuts = activeRoles.Where(role => role.Shortcut is not null).Select(role => (role.Name, Key: role.Shortcut!))
            .Prepend((Name: L10n.Get("Core.DictationRole"), Key: settings.Shortcut)).ToArray();
        if (shortcuts.Any(item => item.Key.UsesPrimaryMouseButtons))
            throw new ArgumentException(L10n.Get("Core.PrimaryMouseButtonsReserved"));
        for (int first = 0; first < shortcuts.Length; first++)
        {
            for (int second = first + 1; second < shortcuts.Length; second++)
            {
                var left = shortcuts[first];
                var right = shortcuts[second];
                if (left.Key.HasSameChord(right.Key) || left.Key.IsChordPrefixOf(right.Key) || right.Key.IsChordPrefixOf(left.Key))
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
        }

        foreach (RoleSettings role in settings.Roles)
        {
            if (role.MaxOutputTokens is <= 0 || role.Temperature is double temperature &&
                (!double.IsFinite(temperature) || temperature < 0 || temperature > 2))
            {
                throw new ArgumentException(L10n.Get("Core.InvalidModelParameters"));
            }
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
    public string? Get(Guid providerId)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        byte[] encrypted;
        try
        {
            encrypted = File.ReadAllBytes(FilePath(providerId));
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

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
