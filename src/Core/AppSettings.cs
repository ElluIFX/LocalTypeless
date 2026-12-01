using System.Text.Json.Serialization;

namespace LocalTypeless.Core;

public sealed record AppSettings
{
    public const int DefaultHoldThresholdMilliseconds = 150;
    public const int MaximumInputFailureOverlaySeconds = int.MaxValue / 1000;
    public const int CurrentOnboardingVersion = 1;

    public int CompletedOnboardingVersion { get; init; }
    public string InterfaceLanguage { get; init; } = "system";
    [JsonPropertyName("Shortcut")]
    public Hotkey? DefaultShortcut { get; init; } = new(0, [0xA5], TriggerMode.Hybrid);
    public List<RoleSettings> Roles { get; init; } = BuiltInRoles.Create();
    public List<ProviderSettings> Providers { get; init; } = [];
    public List<VocabularyEntry> Vocabulary { get; init; } = [];
    public LocalSpeechSettings Speech { get; init; } = new();
    public LiveTranscriptionSettings LiveTranscription { get; init; } = new();
    public HistoryRetention DictationHistoryRetention { get; init; } = HistoryRetention.SevenDays;
    public AppTheme Theme { get; init; }
    public AppMaterial Material { get; init; } = AppMaterial.Acrylic;
    public int HoldThresholdMilliseconds { get; init; } = DefaultHoldThresholdMilliseconds;
    public bool CopyLastTranscriptOnDoubleTap { get; init; }
    public string? RecordingDeviceId { get; init; }
    public bool MuteMediaDuringDictation { get; init; }
    public TextDeliveryMode TextDeliveryMode { get; init; }
    public int InputFailureOverlaySeconds
    {
        get;
        init => field = Math.Clamp(value, 1, MaximumInputFailureOverlaySeconds);
    } = 5;
    public ClipboardAfterPaste ClipboardAfterPaste { get; init; }
    public PasteShortcut PasteShortcut { get; init; } = PasteShortcut.ShiftInsert;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Hotkey? PostDeliveryKey { get; init; }
    public WindowCloseBehavior CloseBehavior { get; init; }
    public ProxySettings LlmProxy { get; init; } = new();
    public ProxySettings ModelDownloadProxy { get; init; } = new();
    public bool AutoCheckUpdates { get; init; } = true;
    public UpdateCheckFrequency UpdateCheckFrequency { get; init; } = UpdateCheckFrequency.Daily;
    public long LastUpdateCheckUnixSeconds { get; init; }
    public long UpdateRetryAfterUnixSeconds { get; init; }
    public string SkippedUpdateVersion { get; init; } = "";
}

public enum AppTheme { System, Light, Dark }

public enum AppMaterial { Mica, Acrylic, Solid }

public enum TextDeliveryMode { Automatic, Keystrokes, Clipboard, ForcedKeystrokes }

public enum ClipboardAfterPaste { Restore, Clear, Keep }

public enum PasteShortcut { ShiftInsert, CtrlV }

public enum WindowCloseBehavior { HideToTray, Exit }

public enum UpdateCheckFrequency { Hourly, Daily, Weekly, Monthly }

public enum HistoryRetention { Off, OneDay, SevenDays, OneMonth, OneYear }

public enum NetworkProxyMode { Direct, System, Custom }

public sealed record ProxySettings
{
    public NetworkProxyMode Mode { get; init; } = NetworkProxyMode.System;
    public string Address { get; init; } = "";
}

public enum TriggerMode { Hold, Toggle, Hybrid }

public sealed class Hotkey : IEquatable<Hotkey>
{
    private readonly uint[] _keys;

    public Hotkey(uint modifiers, uint virtualKey, TriggerMode mode = TriggerMode.Toggle) : this(modifiers, [virtualKey], mode) { }

    [JsonConstructor]
    public Hotkey(uint modifiers, List<uint> keys, TriggerMode mode = TriggerMode.Toggle)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if ((modifiers & ~0xFu) != 0) throw new ArgumentException(L10n.Get("Core.InvalidModifiers"), nameof(modifiers));
        if (modifiers == 0 && keys.Count == 0 || keys.Any(key => key is 0 or > 0xFE or 0x10 or 0x11 or 0x12 or 0x1B))
            throw new ArgumentException(L10n.Get("Core.InvalidShortcutKeys"), nameof(keys));
        if (!Enum.IsDefined(mode)) throw new ArgumentException(L10n.Get("Core.InvalidTriggerMode"), nameof(mode));
        Modifiers = modifiers;
        _keys = keys.Distinct().Order().ToArray();
        Mode = mode;
    }

    public uint Modifiers { get; }
    public List<uint> Keys => [.. _keys];
    [JsonIgnore]
    public uint VirtualKey => _keys.Length == 0 ? 0 : _keys[0];
    [JsonIgnore]
    public bool UsesPrimaryMouseButtons => _keys.Any(key => key is 1 or 2);
    public TriggerMode Mode { get; }

    public bool HasSameChord(Hotkey other) => Modifiers == other.Modifiers && _keys.AsSpan().SequenceEqual(other._keys);

    public IEnumerable<byte> MatchingKeys()
    {
        if ((Modifiers & 1) != 0) yield return 0x12;
        if ((Modifiers & 2) != 0) yield return 0x11;
        if ((Modifiers & 4) != 0) yield return 0x10;
        if ((Modifiers & 8) != 0) yield return 0x5B;
        foreach (var key in _keys) yield return (byte)key;
    }

    public static byte PhysicalKey(byte key, uint scanCode, bool extended) => key switch
    {
        0x10 => scanCode == 0x36 ? (byte)0xA1 : (byte)0xA0,
        0x11 => extended ? (byte)0xA3 : (byte)0xA2,
        0x12 => extended ? (byte)0xA5 : (byte)0xA4,
        _ => key
    };

    public static byte ModifierGroup(byte key) => key switch
    {
        0xA0 or 0xA1 => 0x10,
        0xA2 or 0xA3 => 0x11,
        0xA4 or 0xA5 => 0x12,
        0x5C => 0x5B,
        _ => key
    };

    public static bool ChordsOverlap(IEnumerable<byte> left, IEnumerable<byte> right) =>
        OverlapsPrefix(left, right) || OverlapsPrefix(right, left);

    private static bool OverlapsPrefix(IEnumerable<byte> shorter, IEnumerable<byte> longer) =>
        shorter.All(key => longer.Any(other => key == other || key == ModifierGroup(other) || other == ModifierGroup(key)));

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

        keys.AddRange(_keys.OrderBy(KeyLabelOrder).Select(KeyLabel));
        return string.Join("+", keys);
    }

    private static int KeyLabelOrder(uint key) => key switch
    {
        0xA2 or 0xA3 => 0,
        0xA4 or 0xA5 => 1,
        0xA0 or 0xA1 => 2,
        0x5B or 0x5C => 3,
        _ => 4
    };

    private static string KeyLabel(uint key) => key switch
        {
            >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)key).ToString(),
            >= 0x70 and <= 0x87 => $"F{key - 0x6F}",
            >= 0x60 and <= 0x69 => $"Num {key - 0x60}",
            0x01 => L10n.Get("Core.MouseLeft"),
            0x02 => L10n.Get("Core.MouseRight"),
            0x04 => L10n.Get("Core.MouseMiddle"),
            0x05 => L10n.Get("Core.MouseX1"),
            0x06 => L10n.Get("Core.MouseX2"),
            0x08 => L10n.Get("Core.Backspace"),
            0x09 => "Tab",
            0x0D => "Enter",
            0x14 => L10n.Get("Core.CapsLock"),
            0x20 => L10n.Get("Core.Space"),
            0x21 => L10n.Get("Core.PageUp"),
            0x22 => L10n.Get("Core.PageDown"),
            0x23 => "End",
            0x24 => "Home",
            0x25 => L10n.Get("Core.LeftArrow"),
            0x26 => L10n.Get("Core.UpArrow"),
            0x27 => L10n.Get("Core.RightArrow"),
            0x28 => L10n.Get("Core.DownArrow"),
            0x2D => "Insert",
            0x2E => "Delete",
            0x13 => L10n.Get("Core.PauseKey"),
            0x2C => L10n.Get("Core.PrintScreen"),
            0x5D => L10n.Get("Core.MenuKey"),
            0x5B or 0x5C => "Win",
            0x6A => "Num *",
            0x6B => "Num +",
            0x6D => "Num -",
            0x6E => "Num .",
            0x6F => "Num /",
            0x90 => L10n.Get("Core.NumLock"),
            0x91 => L10n.Get("Core.ScrollLock"),
            0xA0 => L10n.Get("Core.LeftShift"),
            0xA1 => L10n.Get("Core.RightShift"),
            0xA2 => L10n.Get("Core.LeftCtrl"),
            0xA3 => L10n.Get("Core.RightCtrl"),
            0xA4 => L10n.Get("Core.LeftAlt"),
            0xA5 => L10n.Get("Core.RightAlt"),
            0xA6 => L10n.Get("Core.BrowserBack"),
            0xA7 => L10n.Get("Core.BrowserForward"),
            0xAD => L10n.Get("Core.VolumeMute"),
            0xAE => L10n.Get("Core.VolumeDown"),
            0xAF => L10n.Get("Core.VolumeUp"),
            0xB0 => L10n.Get("Core.NextTrack"),
            0xB1 => L10n.Get("Core.PreviousTrack"),
            0xB2 => L10n.Get("Core.MediaStop"),
            0xB3 => L10n.Get("Core.MediaPlayPause"),
            >= 0xBA and <= 0xE2 => SystemKeyLabel(key),
            _ => $"0x{key:X2}"
        };

    private static string SystemKeyLabel(uint key)
    {
        var text = new System.Text.StringBuilder(64);
        var scanCode = MapVirtualKey(key, 0);
        return scanCode != 0 && GetKeyNameText((int)(scanCode << 16), text, text.Capacity) > 0
            ? text.ToString() : $"0x{key:X2}";
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
    private static extern uint MapVirtualKey(uint code, uint mapType);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetKeyNameText(int data, System.Text.StringBuilder text, int size);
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
}

public enum ProviderProtocol { OpenAI, Anthropic, Gemini }

public enum ReasoningEffort { Default, None, Minimum, Low, Medium, High, XHigh, Max }

public sealed record ProviderSettings
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public ProviderProtocol Protocol { get; init; }
    public string BaseUrl { get; init; } = "https://api.openai.com/v1";
    public string Model { get; init; } = "";
    public double? Temperature { get; init; }
    public double? TopP { get; init; }
    public int? MaxOutputTokens { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ReasoningEffort ReasoningEffort { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? CredentialId { get; init; }
    [JsonIgnore]
    public Guid CredentialKey => CredentialId ?? Id;
}
