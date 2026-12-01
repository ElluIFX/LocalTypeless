using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using LocalTypeless.Core;

namespace LocalTypeless;

public sealed class SettingsView : UserControl
{
    internal ComboBox ThemeChoice { get; } = Choice(nameof(ThemeChoice), "FollowSystem", "Light", "Dark");
    internal ComboBox MaterialChoice { get; } = Choice(nameof(MaterialChoice), "Mica", "Acrylic", "Solid");
    internal ComboBox InterfaceLanguageChoice { get; } = Choice(nameof(InterfaceLanguageChoice));
    internal ComboBox RecordingDeviceChoice { get; } = Choice(nameof(RecordingDeviceChoice));
    internal ComboBox TextDeliveryChoice { get; } = Choice(nameof(TextDeliveryChoice));
    internal ComboBox PasteShortcutChoice { get; } = Choice(nameof(PasteShortcutChoice));
    internal ComboBox ClipboardAfterPasteChoice { get; } = Choice(nameof(ClipboardAfterPasteChoice));
    internal ShortcutField PostDeliveryKeyChoice { get; } = new(null, showMode: false, allowMouse: false, unsetTextKey: "Settings.PostDeliveryKeyUnset");
    internal ComboBox CloseBehaviorChoice { get; } = Choice(nameof(CloseBehaviorChoice));
    internal ComboBox HistoryRetentionChoice { get; } = Choice(nameof(HistoryRetentionChoice));
    internal ToggleSwitch MuteMediaDuringDictationChoice { get; } = new() { Name = nameof(MuteMediaDuringDictationChoice) };
    internal ToggleSwitch CopyLastTranscriptOnDoubleTapChoice { get; } = new() { Name = nameof(CopyLastTranscriptOnDoubleTapChoice) };
    internal TextBlock MaterialState { get; } = SettingsPageRegistry.Description();
    internal TextBlock RecordingDeviceStatus { get; } = SettingsPageRegistry.Description(live: true);
    internal TextBlock TextDeliveryHelp { get; } = SettingsPageRegistry.Description();
    internal TextBlock LoginStartupStatus { get; } = SettingsPageRegistry.Description("Settings.LoginStartupReading", live: true);
    internal ToggleSwitch LoginStartupChoice { get; } = new() { Name = nameof(LoginStartupChoice), IsEnabled = false };
    internal ToggleSwitch AutoCheckUpdatesChoice { get; } = new() { Name = nameof(AutoCheckUpdatesChoice) };
    internal ComboBox UpdateCheckFrequencyChoice { get; } = Choice(nameof(UpdateCheckFrequencyChoice));
    internal ComboBox ModelDownloadProxyModeChoice { get; } = Choice(nameof(ModelDownloadProxyModeChoice));
    internal TextBox ModelDownloadProxyAddressBox { get; } = ProxyAddressBox(nameof(ModelDownloadProxyAddressBox));
    internal TextBlock ModelDownloadProxyError { get; } = ProxyErrorText();
    internal ComboBox LlmProxyModeChoice { get; } = Choice(nameof(LlmProxyModeChoice));
    internal TextBox LlmProxyAddressBox { get; } = ProxyAddressBox(nameof(LlmProxyAddressBox));
    internal TextBlock LlmProxyError { get; } = ProxyErrorText();
    internal NumberBox HoldThresholdChoice { get; } = new()
    {
        Name = nameof(HoldThresholdChoice),
        Minimum = 100,
        Maximum = 1000,
        SmallChange = 10,
        LargeChange = 50,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline
    };
    internal NumberBox InputFailureOverlaySecondsChoice { get; } = new()
    {
        Name = nameof(InputFailureOverlaySecondsChoice),
        Minimum = 1,
        Maximum = AppSettings.MaximumInputFailureOverlaySeconds,
        SmallChange = 1,
        LargeChange = 5,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline
    };
    private readonly RegisteredSettingsRow _pasteShortcutRow;
    private readonly RegisteredSettingsRow _clipboardAfterPasteRow;
    private readonly RegisteredSettingsRow _inputFailureOverlayRow;

    public SettingsView()
    {
        InterfaceLanguageChoice.Items.Add(Option("FollowSystem", "system"));
        InterfaceLanguageChoice.Items.Add(Option("UiLanguageChinese", "zh-CN"));
        InterfaceLanguageChoice.Items.Add(Option("UiLanguageEnglish", "en-US"));
        MaterialState.Text = L10n.Get("Settings.WindowBackgroundHelp");
        RecordingDeviceStatus.Visibility = Visibility.Collapsed;

        RecordingDeviceChoice.Items.Add(Option("RecordingDeviceDefault"));

        var registry = new SettingsPageRegistry();
        var appearance = registry.RegisterGroup("Settings.Appearance");
        appearance.RegisterRow(new("Settings.AppTheme", ThemeChoice)
        {
            DescriptionKey = "Settings.AppThemeHelp",
            Icon = new FontIcon { Glyph = "\uE790", FontSize = 20 }
        });
        appearance.RegisterRow(new("Settings.WindowBackground", MaterialChoice)
        {
            Description = MaterialState,
            Icon = new FontIcon { Glyph = "\uE81E", FontSize = 20 }
        });
        appearance.RegisterRow(new("Settings.InterfaceLanguage", InterfaceLanguageChoice)
        {
            DescriptionKey = "Settings.InterfaceLanguageHelp",
            Icon = new SymbolIcon { Symbol = Symbol.World }
        });

        var recording = registry.RegisterGroup("Settings.Recording");
        recording.RegisterRow(new("Settings.RecordingDevice", RecordingDeviceChoice)
        {
            DescriptionKey = "Settings.RecordingDeviceHelp",
            Details = [RecordingDeviceStatus],
            Icon = new FontIcon { Glyph = "\uE720", FontSize = 20 }
        });
        recording.RegisterRow(new("Settings.MuteMediaDuringDictation", MuteMediaDuringDictationChoice)
        {
            DescriptionKey = "Settings.MuteMediaDuringDictationHelp",
            Icon = new FontIcon { Glyph = "\uE74F", FontSize = 20 }
        });
        var input = registry.RegisterGroup("Settings.Input");
        input.RegisterRow(new("Settings.TextDeliveryMode", TextDeliveryChoice)
        {
            Description = TextDeliveryHelp,
            Icon = new FontIcon { Glyph = "\uE765", FontSize = 20 }
        });
        _pasteShortcutRow = input.RegisterRow(new("Settings.PasteShortcut", PasteShortcutChoice)
        {
            Icon = new SymbolIcon { Symbol = Symbol.Paste }
        });
        _clipboardAfterPasteRow = input.RegisterRow(new("Settings.ClipboardAfterPaste", ClipboardAfterPasteChoice)
        {
            DescriptionKey = "Settings.ClipboardAfterPasteHelp",
            Icon = new SymbolIcon { Symbol = Symbol.Paste }
        });
        input.RegisterRow(new("Settings.PostDeliveryKey", PostDeliveryKeyChoice)
        {
            DescriptionKey = "Settings.PostDeliveryKeyHelp",
            Icon = new FontIcon { Glyph = "\uE724", FontSize = 20 }
        });
        _inputFailureOverlayRow = input.RegisterRow(new("Settings.InputFailureOverlayDuration", InputFailureOverlaySecondsChoice)
        {
            DescriptionKey = "Settings.InputFailureOverlayDurationHelp",
            Icon = new FontIcon { Glyph = "\uE916", FontSize = 20 }
        });

        var shortcuts = registry.RegisterGroup("Settings.Shortcuts");
        shortcuts.RegisterRow(new("Settings.HoldThreshold", HoldThresholdChoice)
        {
            DescriptionKey = "Settings.HoldThresholdHelp",
            Icon = new FontIcon { Glyph = "\uE823", FontSize = 20 }
        });
        shortcuts.RegisterRow(new("Settings.CopyLastTranscriptOnDoubleTap", CopyLastTranscriptOnDoubleTapChoice)
        {
            DescriptionKey = "Settings.CopyLastTranscriptOnDoubleTapHelp",
            Icon = new SymbolIcon { Symbol = Symbol.Paste }
        });

        var history = registry.RegisterGroup("Settings.DictationHistory");
        history.RegisterRow(new("Settings.HistoryRetention", HistoryRetentionChoice)
        {
            DescriptionKey = "Settings.HistoryRetentionHelp",
            Icon = new FontIcon { Glyph = "\uE81C", FontSize = 20 }
        });

        var lifecycle = registry.RegisterGroup("Settings.StartupAndClose");
        lifecycle.RegisterRow(new("Settings.LoginStartup", LoginStartupChoice)
        {
            Description = LoginStartupStatus,
            Icon = new FontIcon { Glyph = "\uE7E8", FontSize = 20 }
        });
        lifecycle.RegisterRow(new("Settings.CloseBehavior", CloseBehaviorChoice)
        {
            DescriptionKey = "Settings.CloseBehaviorHelp",
            Icon = new SymbolIcon { Symbol = Symbol.Cancel }
        });

        var network = registry.RegisterGroup("Settings.NetworkProxy");
        network.RegisterRow(new("Settings.ModelDownloadProxy",
            ProxyControlStack(ModelDownloadProxyModeChoice, ModelDownloadProxyAddressBox, ModelDownloadProxyError))
        {
            DescriptionKey = "Settings.ModelDownloadProxyHelp",
            Icon = new FontIcon { Glyph = "\uE896", FontSize = 20 }
        });
        network.RegisterRow(new("Settings.LlmProxy",
            ProxyControlStack(LlmProxyModeChoice, LlmProxyAddressBox, LlmProxyError))
        {
            DescriptionKey = "Settings.LlmProxyHelp",
            Icon = new FontIcon { Glyph = "\uE774", FontSize = 20 }
        });

        var updates = registry.RegisterGroup("Settings.Updates");
        updates.RegisterRow(new("Settings.AutoCheckUpdates", AutoCheckUpdatesChoice)
        {
            DescriptionKey = "Settings.AutoCheckUpdatesHelp",
            Icon = new FontIcon { Glyph = "\uE895", FontSize = 20 }
        });
        updates.RegisterRow(new("Settings.UpdateCheckFrequency", UpdateCheckFrequencyChoice)
        {
            DescriptionKey = "Settings.UpdateCheckFrequencyHelp",
            Icon = new FontIcon { Glyph = "\uE823", FontSize = 20 }
        });

        Content = registry.Render();
    }

    internal void UpdateDeliveryRows(TextDeliveryMode mode)
    {
        var pasteVisibility = mode is TextDeliveryMode.Automatic or TextDeliveryMode.Clipboard
            ? Visibility.Visible : Visibility.Collapsed;
        _pasteShortcutRow.Element.Visibility = pasteVisibility;
        _clipboardAfterPasteRow.Element.Visibility = pasteVisibility;
        _inputFailureOverlayRow.Element.Visibility = mode == TextDeliveryMode.ForcedKeystrokes ? Visibility.Collapsed : Visibility.Visible;
    }

    private static ComboBox Choice(string name, params string[] values)
    {
        var choice = new ComboBox { Name = name };
        foreach (var value in values) choice.Items.Add(Option(value));
        return choice;
    }

    private static ComboBoxItem Option(string key, string? tag = null) =>
        new() { Content = L10n.Get("Settings." + key), Tag = tag };

    private static StackPanel ProxyControlStack(ComboBox modeChoice, TextBox addressBox, TextBlock errorText)
    {
        modeChoice.MinWidth = 0;
        modeChoice.MinHeight = 32;
        modeChoice.Width = SettingsGroup.ChoiceWidth;
        addressBox.Width = SettingsGroup.ChoiceWidth;
        errorText.MaxWidth = SettingsGroup.ChoiceWidth;
        return new StackPanel
        {
            Spacing = 8,
            Width = SettingsGroup.ChoiceWidth,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { modeChoice, addressBox, errorText }
        };
    }

    private static TextBox ProxyAddressBox(string name) => new()
    {
        Name = name,
        PlaceholderText = L10n.Get("Settings.CustomProxyPlaceholder"),
        MinHeight = 32,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Visibility = Visibility.Collapsed
    };

    private static TextBlock ProxyErrorText() => new()
    {
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed
    };
}
