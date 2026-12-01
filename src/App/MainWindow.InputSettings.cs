using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using LocalTypeless.Core;
using LocalTypeless.Desktop;
using LocalTypeless.Speech;

namespace LocalTypeless;

public sealed partial class MainWindow
{
    private int _recordingDeviceRefreshVersion;

    private void SetupInputSettings()
    {
        AddInputOption(_settingsView.TextDeliveryChoice, TextDeliveryMode.Automatic, "DeliveryAutomatic");
        AddInputOption(_settingsView.TextDeliveryChoice, TextDeliveryMode.Keystrokes, "DeliveryKeystrokes");
        AddInputOption(_settingsView.TextDeliveryChoice, TextDeliveryMode.Clipboard, "DeliveryClipboard");
        AddInputOption(_settingsView.TextDeliveryChoice, TextDeliveryMode.ForcedKeystrokes, "DeliveryForcedKeystrokes");
        AddInputOption(_settingsView.PasteShortcutChoice, PasteShortcut.ShiftInsert, "PasteShortcutShiftInsert");
        AddInputOption(_settingsView.PasteShortcutChoice, PasteShortcut.CtrlV, "PasteShortcutCtrlV");
        AddInputOption(_settingsView.ClipboardAfterPasteChoice, ClipboardAfterPaste.Restore, "ClipboardRestore");
        AddInputOption(_settingsView.ClipboardAfterPasteChoice, ClipboardAfterPaste.Clear, "ClipboardClear");
        AddInputOption(_settingsView.ClipboardAfterPasteChoice, ClipboardAfterPaste.Keep, "ClipboardKeep");
        _settingsView.RecordingDeviceChoice.SelectionChanged += (_, _) =>
        {
            if (_settingsView.RecordingDeviceChoice.SelectedItem is ComboBoxItem { IsEnabled: true } item)
                ChangeSetting(Settings with { RecordingDeviceId = item.Tag as string });
        };
        _settingsView.Loaded += async (_, _) => await RefreshRecordingDevicesAsync();
        _settingsView.MuteMediaDuringDictationChoice.Toggled += (_, _) =>
            ChangeSetting(Settings with { MuteMediaDuringDictation = _settingsView.MuteMediaDuringDictationChoice.IsOn });
        _settingsView.TextDeliveryChoice.SelectionChanged += (_, _) =>
        {
            if (_settingsView.TextDeliveryChoice.SelectedItem is ComboBoxItem { Tag: TextDeliveryMode mode })
                ChangeSetting(Settings with { TextDeliveryMode = mode });
        };
        _settingsView.PasteShortcutChoice.SelectionChanged += (_, _) =>
        {
            if (_settingsView.PasteShortcutChoice.SelectedItem is ComboBoxItem { Tag: PasteShortcut shortcut })
                ChangeSetting(Settings with { PasteShortcut = shortcut });
        };
        _settingsView.ClipboardAfterPasteChoice.SelectionChanged += (_, _) =>
        {
            if (_settingsView.ClipboardAfterPasteChoice.SelectedItem is ComboBoxItem { Tag: ClipboardAfterPaste action })
                ChangeSetting(Settings with { ClipboardAfterPaste = action });
        };
        var overlayDuration = _settingsView.InputFailureOverlaySecondsChoice;
        overlayDuration.ValueChanged += (_, args) =>
        {
            if (_refreshingSettings || !double.IsFinite(args.NewValue)) return;
            var seconds = (int)Math.Round(args.NewValue);
            ChangeSetting(Settings with { InputFailureOverlaySeconds = seconds });
            overlayDuration.Value = Settings.InputFailureOverlaySeconds;
        };
        overlayDuration.LostFocus += (_, _) =>
        {
            if (double.IsNaN(overlayDuration.Value))
                overlayDuration.Value = Settings.InputFailureOverlaySeconds;
        };
    }

    private static void AddInputOption<T>(ComboBox control, T value, string label) where T : struct, Enum =>
        control.Items.Add(new ComboBoxItem { Content = SettingsText(label), Tag = value });

    private static void SelectInputOption<T>(ComboBox control, T value) where T : struct, Enum =>
        control.SelectedItem = control.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, value))
            ?? control.Items[0];

    private void RefreshInputSettings()
    {
        SelectRecordingDevice();
        _settingsView.MuteMediaDuringDictationChoice.IsOn = Settings.MuteMediaDuringDictation;
        SelectInputOption(_settingsView.TextDeliveryChoice, Settings.TextDeliveryMode);
        SelectInputOption(_settingsView.PasteShortcutChoice, Settings.PasteShortcut);
        SelectInputOption(_settingsView.ClipboardAfterPasteChoice, Settings.ClipboardAfterPaste);
        _settingsView.InputFailureOverlaySecondsChoice.Value = Settings.InputFailureOverlaySeconds;
        _settingsView.UpdateDeliveryRows(Settings.TextDeliveryMode);
        _settingsView.TextDeliveryHelp.Text = SettingsText(Settings.TextDeliveryMode switch
        {
            TextDeliveryMode.Keystrokes => "DeliveryKeystrokesHelp",
            TextDeliveryMode.Clipboard => "DeliveryClipboardHelp",
            TextDeliveryMode.ForcedKeystrokes => "DeliveryForcedKeystrokesHelp",
            _ => "DeliveryAutomaticHelp"
        });
    }

    private async Task RefreshRecordingDevicesAsync()
    {
        var version = ++_recordingDeviceRefreshVersion;
        IReadOnlyList<RecordingDevice> devices = [];
        string? error = null;
        try
        {
            devices = await Task.Run(MicrophoneRecorder.GetDevices);
        }
        catch (Exception exception)
        {
            DiagnosticLog.Failure("settings.recording-devices", exception);
            error = SettingsText("RecordingDevicesUnavailable", exception.Message);
        }
        if (_quitting || CurrentDestination != Destination.Settings || version != _recordingDeviceRefreshVersion) return;

        var refreshingSettings = _refreshingSettings;
        _refreshingSettings = true;
        try
        {
            var choice = _settingsView.RecordingDeviceChoice;
            choice.Items.Clear();
            choice.Items.Add(new ComboBoxItem { Content = SettingsText("RecordingDeviceDefault") });
            foreach (var device in devices)
                AddOption(choice, device.Id, device.Name);
            if (Settings.RecordingDeviceId is { } id && !devices.Any(device => device.Id == id))
            {
                choice.Items.Add(new ComboBoxItem
                {
                    Content = SettingsText(error is null ? "RecordingDeviceDisconnected" : "RecordingDeviceUnavailable"),
                    Tag = id,
                    IsEnabled = false
                });
            }
            SelectRecordingDevice();

            var status = _settingsView.RecordingDeviceStatus;
            status.Text = error ?? string.Empty;
            status.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        }
        finally { _refreshingSettings = refreshingSettings; }
    }

    private void SelectRecordingDevice()
    {
        var choice = _settingsView.RecordingDeviceChoice;
        choice.SelectedItem = choice.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => Equals(item.Tag, Settings.RecordingDeviceId)) ?? choice.Items[0];
    }
}
