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

    public AppSettings Load() => JsonFile.Read<AppSettings>(_path) ?? new AppSettings();

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Validate(settings);
        JsonFile.Write(_path, settings);
    }

    public static void Validate(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Roles.Select(role => role.Id).Distinct().Count() != settings.Roles.Count ||
            settings.Providers.Select(provider => provider.Id).Distinct().Count() != settings.Providers.Count)
        {
            throw new ArgumentException("角色或服务的标识重复");
        }

        var activeRoles = settings.Roles.Where(role => role.Enabled && role.Kind == RoleKind.Custom).ToArray();
        var shortcuts = activeRoles.Where(role => role.Shortcut is not null).Select(role => (role.Name, Key: role.Shortcut!))
            .Prepend((Name: "听写", Key: settings.Shortcut)).ToArray();
        for (int first = 0; first < shortcuts.Length; first++)
        {
            for (int second = first + 1; second < shortcuts.Length; second++)
            {
                var left = shortcuts[first];
                var right = shortcuts[second];
                if (left.Key.HasSameChord(right.Key) || left.Key.IsChordPrefixOf(right.Key) || right.Key.IsChordPrefixOf(left.Key))
                {
                    throw new ArgumentException($"「{left.Name}」的快捷键 {left.Key} 与「{right.Name}」的 {right.Key} 冲突");
                }
            }
        }

        var prefixes = activeRoles.Where(role => !string.IsNullOrWhiteSpace(role.TriggerPrefix))
            .Select(role => (role.Name, Prefix: RoleRouter.NormalizePrefix(role.TriggerPrefix))).ToArray();
        foreach (var (name, prefix) in prefixes)
        {
            if (prefix.Length == 0) throw new ArgumentException($"请为「{name}」输入有效的句首触发词");
        }

        var duplicate = prefixes.GroupBy(item => item.Prefix, StringComparer.OrdinalIgnoreCase).FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new ArgumentException($"角色触发词「{duplicate.Key}」重复：{string.Join("、", duplicate.Select(item => item.Name))}");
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
                throw new ArgumentException("模型参数超出范围");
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
