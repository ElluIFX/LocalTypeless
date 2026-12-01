using System.Globalization;

namespace LocalTypeless.Core;

public static class BuiltInRoles
{
    private static readonly Guid PolishId = new("7e921991-f4f1-431c-a7f0-876952c5f31d");
    private static readonly Guid TranslateId = new("baebd4c4-beb6-47a1-bb3d-69bc95338e13");
    private static readonly CultureInfo[] PresetCultures =
        [CultureInfo.GetCultureInfo("en-US"), CultureInfo.GetCultureInfo("zh-CN")];

    public static List<RoleSettings> Create() =>
    [
        CreatePolish(),
        new()
        {
            Id = TranslateId,
            Name = L10n.Get("Core.TranslateRoleName"),
            Enabled = false,
            Prompt = L10n.Get("Core.TranslateRolePrompt")
        }
    ];

    public static RoleSettings CreatePolish() => new()
    {
        Id = PolishId,
        Kind = RoleKind.Polish,
        Name = L10n.Get("Core.PolishRoleName"),
        Prompt = L10n.Get("Core.PolishRolePrompt"),
        Enabled = false
    };

    internal static AppSettings UpgradeRoles(AppSettings settings)
    {
        var roles = new List<RoleSettings>();
        foreach (var role in settings.Roles)
        {
            if (role.Kind != RoleKind.Default)
            {
                roles.Add(UpgradePreset(role));
                continue;
            }

            var presetName = IsPresetValue(role.Name, "DefaultRoleName");
            var presetPrompt = IsPresetValue(role.Prompt, "DefaultRolePrompt") ||
                IsPresetValue(role.Prompt, "LegacyDefaultRolePrompt");
            if (!presetName || !presetPrompt || role.ProviderId is not null)
            {
                roles.Add(role with
                {
                    Name = presetName ? L10n.Get("Core.MigratedTextRoleName") : role.Name,
                    Kind = RoleKind.Custom,
                    Enabled = false
                });
            }
        }
        if (roles.All(role => role.Kind != RoleKind.Polish)) roles.Insert(0, CreatePolish());
        for (var index = 0; index < roles.Count; index++)
        {
            var role = roles[index];
            if (role.Kind == RoleKind.Polish)
            {
                bool automatic = role.Enabled && role.Shortcut is null && role.TriggerPrefix.Length == 0 &&
                    settings.Providers.Exists(service => service.Id == role.ProviderId && !string.IsNullOrWhiteSpace(service.Model));
                roles[index] = role with { Enabled = automatic, Shortcut = null, TriggerPrefix = "" };
            }
        }
        return settings with { Roles = roles };
    }

    private static bool IsPresetValue(string value, string key) => PresetCultures.Any(culture =>
        value.ReplaceLineEndings("\n") == L10n.GetInCulture("Core." + key, culture).ReplaceLineEndings("\n"));

    private static RoleSettings UpgradePreset(RoleSettings role)
    {
        if (role.Kind == RoleKind.Polish)
        {
            bool useDefaultPrompt = IsPresetValue(role.Prompt, "PolishRolePrompt") ||
                IsPresetValue(role.Prompt, "LegacyPolishRolePrompt") ||
                IsPresetValue(role.Prompt, "PreviousPolishRolePrompt") ||
                IsPresetValue(role.Prompt, "PreviousTaggedPolishRolePrompt") ||
                IsPresetValue(role.Prompt, "PreviousV3PolishRolePrompt") ||
                IsPresetValue(role.Prompt, "PreviousV4PolishRolePrompt") ||
                IsPresetValue(role.Prompt, "PreviousV5PolishRolePrompt") ||
                IsPresetValue(role.Prompt, "PreviousV6PolishRolePrompt") ||
                IsPresetValue(role.Prompt, "PreviousV7PolishRolePrompt");
            return role with
            {
                Name = L10n.Get("Core.PolishRoleName"),
                Prompt = useDefaultPrompt ? L10n.Get("Core.PolishRolePrompt") : role.Prompt
            };
        }

        if (role.Kind != RoleKind.Custom || role.Id != TranslateId) return role;
        bool upgradePrompt = IsPresetValue(role.Prompt, "LegacyTranslateRolePrompt") ||
            IsPresetValue(role.Prompt, "PreviousTranslateRolePrompt");
        bool updateName = IsPresetValue(role.Name, "TranslateRoleName") ||
            upgradePrompt && IsPresetValue(role.Name, "LegacyTranslateRoleName");
        return role with
        {
            Name = updateName ? L10n.Get("Core.TranslateRoleName") : role.Name,
            Prompt = upgradePrompt ? L10n.Get("Core.TranslateRolePrompt") : role.Prompt
        };
    }
}
