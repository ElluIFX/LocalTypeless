using System.Collections.Concurrent;
using System.Globalization;
using System.Resources;

namespace LocalTypeless.Core;

public static class L10n
{
    private static readonly ConcurrentDictionary<string, ResourceManager> Tables = new(StringComparer.Ordinal);

    public static string ResolveLanguage(string? preference, IEnumerable<string> systemLanguages)
    {
        if (preference is "en-US" or "zh-CN") return preference;
        foreach (var tag in systemLanguages)
        {
            var language = tag.Replace('_', '-').ToLowerInvariant();
            if (language is "zh" or "zh-cn" or "zh-sg" or "zh-hans" || language.StartsWith("zh-hans-")) return "zh-CN";
            if (language == "en" || language.StartsWith("en-")) return "en-US";
        }
        return "en-US";
    }

    public static void Apply(string language)
    {
        var culture = CultureInfo.GetCultureInfo(language);
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = culture;
    }

    public static string Get(string key, params object?[] arguments)
    {
        var value = GetInCulture(key, CultureInfo.CurrentUICulture);
        return arguments.Length == 0 ? value : string.Format(CultureInfo.CurrentCulture, value, arguments);
    }

    internal static string GetInCulture(string key, CultureInfo culture)
    {
        var separator = key.IndexOf('.');
        if (separator < 1) throw new ArgumentException("A resource area and key are required.", nameof(key));
        var resource = Tables.GetOrAdd(key[..separator], area =>
            new ResourceManager("LocalTypeless.Core.Resources." + area, typeof(L10n).Assembly));
        return resource.GetString(key[(separator + 1)..], culture)
            ?? throw new MissingManifestResourceException($"Missing localized string {key}.");
    }
}
