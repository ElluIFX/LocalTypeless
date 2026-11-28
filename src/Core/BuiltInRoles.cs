namespace OpenTypeless.Core;

public static class BuiltInRoles
{
    public static List<RoleSettings> Create() =>
    [
        new()
        {
            Id = new("5f0fb190-76d4-4bf3-8910-02f11708dd24"),
            Kind = RoleKind.Default,
            Name = L10n.Get("Core.DefaultRoleName"),
            Prompt = L10n.Get("Core.DefaultRolePrompt")
        },
        new()
        {
            Id = new("7e921991-f4f1-431c-a7f0-876952c5f31d"),
            Kind = RoleKind.Polish,
            Name = L10n.Get("Core.PolishRoleName"),
            Prompt = L10n.Get("Core.PolishRolePrompt")
        },
        new()
        {
            Id = new("baebd4c4-beb6-47a1-bb3d-69bc95338e13"),
            Name = L10n.Get("Core.TranslateRoleName"),
            Enabled = false,
            Prompt = L10n.Get("Core.TranslateRolePrompt")
        }
    ];
}
