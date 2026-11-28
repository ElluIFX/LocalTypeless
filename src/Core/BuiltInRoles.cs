using System.Globalization;

namespace OpenTypeless.Core;

public static class BuiltInRoles
{
    private static readonly Guid DefaultId = new("5f0fb190-76d4-4bf3-8910-02f11708dd24");
    private static readonly Guid PolishId = new("7e921991-f4f1-431c-a7f0-876952c5f31d");
    private static readonly Guid TranslateId = new("baebd4c4-beb6-47a1-bb3d-69bc95338e13");
    private static readonly CultureInfo[] PresetCultures =
        [CultureInfo.GetCultureInfo("en-US"), CultureInfo.GetCultureInfo("zh-CN")];

    public static List<RoleSettings> Create() =>
    [
        new()
        {
            Id = DefaultId,
            Kind = RoleKind.Default,
            Name = L10n.Get("Core.DefaultRoleName"),
            Prompt = L10n.Get("Core.DefaultRolePrompt")
        },
        new()
        {
            Id = PolishId,
            Kind = RoleKind.Polish,
            Name = L10n.Get("Core.PolishRoleName"),
            Prompt = L10n.Get("Core.PolishRolePrompt")
        },
        new()
        {
            Id = TranslateId,
            Name = L10n.Get("Core.TranslateRoleName"),
            Enabled = false,
            Prompt = L10n.Get("Core.TranslateRolePrompt")
        }
    ];

    internal static AppSettings UpgradePrompts(AppSettings settings) =>
        settings with { Roles = settings.Roles.Select(UpgradePrompt).ToList() };

    private static RoleSettings UpgradePrompt(RoleSettings role)
    {
        string? key = role.Kind switch
        {
            RoleKind.Default when role.Id == DefaultId => "DefaultRolePrompt",
            RoleKind.Polish when role.Id == PolishId => "PolishRolePrompt",
            RoleKind.Custom when role.Id == TranslateId => "TranslateRolePrompt",
            _ => null
        };
        if (key is null) return role;

        foreach (var culture in PresetCultures)
        {
            var legacy = L10n.GetInCulture("Core.Legacy" + key, culture);
            if (role.Prompt == legacy || role.Prompt == legacy.ReplaceLineEndings("\r\n"))
                return role with { Prompt = L10n.GetInCulture("Core." + key, culture) };
        }
        return role;
    }
}
