using System.Text.Json.Serialization;

namespace OpenTypeless.Core;

public sealed record AppSettings
{
    public Hotkey Shortcut { get; init; } = new(0x0003, 0x20);
    public List<RoleSettings> Roles { get; init; } = BuiltInRoles.Create();
    public List<ProviderSettings> Providers { get; init; } = [];
    public List<VocabularyEntry> Vocabulary { get; init; } = [];
    public LocalSpeechSettings Speech { get; init; } = new();
    public bool PolishEnabled { get; init; }
    public bool DefaultRoleEnabled { get; init; }
    public AppTheme Theme { get; init; }
    public AppMaterial Material { get; init; }
    public int HoldThresholdMilliseconds { get; init; } = 350;
}

public enum AppTheme { System, Light, Dark }

public enum AppMaterial { Mica, Acrylic, Solid }

public enum TriggerMode { Hold, Toggle, Hybrid }

public sealed class Hotkey : IEquatable<Hotkey>
{
    private readonly uint[] _keys;

    public Hotkey(uint modifiers, uint virtualKey, TriggerMode mode = TriggerMode.Toggle) : this(modifiers, [virtualKey], mode) { }

    [JsonConstructor]
    public Hotkey(uint modifiers, List<uint> keys, TriggerMode mode = TriggerMode.Toggle)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if ((modifiers & ~0xFu) != 0) throw new ArgumentException("无效的快捷键修饰键", nameof(modifiers));
        if (modifiers == 0 && keys.Count == 0 || keys.Any(key => key is 0 or > 0xFE or 0x10 or 0x11 or 0x12 or 0x1B or 0x5B or 0x5C or >= 0xA0 and <= 0xA5))
            throw new ArgumentException("快捷键包含无效的按键", nameof(keys));
        if (!Enum.IsDefined(mode)) throw new ArgumentException("无效的快捷键触发方式", nameof(mode));
        Modifiers = modifiers;
        _keys = keys.Distinct().Order().ToArray();
        Mode = mode;
    }

    public uint Modifiers { get; }
    public List<uint> Keys => [.. _keys];
    [JsonIgnore]
    public uint VirtualKey => _keys.Length == 0 ? 0 : _keys[0];
    public TriggerMode Mode { get; }

    public bool HasSameChord(Hotkey other) => Modifiers == other.Modifiers && _keys.AsSpan().SequenceEqual(other._keys);

    public bool IsChordPrefixOf(Hotkey other) => (Modifiers & other.Modifiers) == Modifiers &&
        (Modifiers != other.Modifiers || _keys.Length < other._keys.Length) &&
        _keys.All(key => Array.BinarySearch(other._keys, key) >= 0);

    public bool Equals(Hotkey? other) => other is not null && Mode == other.Mode && HasSameChord(other);
    public override bool Equals(object? obj) => obj is Hotkey other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Modifiers);
        hash.Add(Mode);
        foreach (uint key in _keys) hash.Add(key);
        return hash.ToHashCode();
    }

    public static bool operator ==(Hotkey? left, Hotkey? right) => Equals(left, right);
    public static bool operator !=(Hotkey? left, Hotkey? right) => !Equals(left, right);

    public override string ToString()
    {
        var keys = new List<string>();
        if ((Modifiers & 0x0002) != 0) keys.Add("Ctrl");
        if ((Modifiers & 0x0001) != 0) keys.Add("Alt");
        if ((Modifiers & 0x0004) != 0) keys.Add("Shift");
        if ((Modifiers & 0x0008) != 0) keys.Add("Win");

        keys.AddRange(_keys.Select(KeyLabel));
        return string.Join("+", keys);
    }

    private static string KeyLabel(uint key) => key switch
        {
            >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)key).ToString(),
            >= 0x70 and <= 0x87 => $"F{key - 0x6F}",
            >= 0x60 and <= 0x69 => $"Num {key - 0x60}",
            0x05 => "鼠标 X1",
            0x06 => "鼠标 X2",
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
            _ => $"0x{key:X2}"
        };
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
