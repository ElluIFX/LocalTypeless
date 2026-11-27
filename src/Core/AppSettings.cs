namespace OpenTypeless.Core;

public sealed record AppSettings
{
    public Hotkey Shortcut { get; init; } = new(0x0003, 0x20);
    public List<RoleSettings> Roles { get; init; } = BuiltInRoles.Create();
    public List<ProviderSettings> Providers { get; init; } = [];
    public List<VocabularyEntry> Vocabulary { get; init; } = [];
    public bool PolishEnabled { get; init; }
    public bool DefaultRoleEnabled { get; init; }
    public string? MicrophoneId { get; init; }
}

public sealed record Hotkey(uint Modifiers, uint VirtualKey)
{
    public override string ToString()
    {
        var keys = new List<string>();
        if ((Modifiers & 0x0002) != 0) keys.Add("Ctrl");
        if ((Modifiers & 0x0001) != 0) keys.Add("Alt");
        if ((Modifiers & 0x0004) != 0) keys.Add("Shift");
        if ((Modifiers & 0x0008) != 0) keys.Add("Win");

        keys.Add(VirtualKey switch
        {
            >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)VirtualKey).ToString(),
            >= 0x70 and <= 0x87 => $"F{VirtualKey - 0x6F}",
            >= 0x60 and <= 0x69 => $"Num {VirtualKey - 0x60}",
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => "Enter",
            0x14 => "Caps Lock",
            0x20 => "Space",
            0x21 => "Page Up",
            0x22 => "Page Down",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x2D => "Insert",
            0x2E => "Delete",
            _ => $"0x{VirtualKey:X2}"
        });
        return string.Join("+", keys);
    }
}

public enum RoleKind { Default, Polish, Custom }

public sealed record RoleSettings
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public string Prompt { get; init; } = "{{input}}";
    public RoleKind Kind { get; init; } = RoleKind.Custom;
    public bool Enabled { get; init; } = true;
    public Hotkey? Shortcut { get; init; }
    public string TriggerPrefix { get; init; } = "";
    public Guid? ProviderId { get; init; }
    public string Model { get; init; } = "";
    public double? Temperature { get; init; }
    public int? MaxOutputTokens { get; init; }
}

public enum ProviderProtocol { OpenAI, Anthropic }

public sealed record ProviderSettings
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public ProviderProtocol Protocol { get; init; }
    public string BaseUrl { get; init; } = "https://api.openai.com/v1";
}

public sealed record VocabularyEntry(string Recognition, string Replacement);
