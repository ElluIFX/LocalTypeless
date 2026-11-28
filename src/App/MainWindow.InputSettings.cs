using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenTypeless.Core;
using OpenTypeless.Speech;

namespace OpenTypeless;

public sealed partial class MainWindow
{
    private void SetupInputSettings()
    {
        AddInputOption(_settingsView.TextDeliveryChoice, TextDeliveryMode.Automatic, "DeliveryAutomatic");
        AddInputOption(_settingsView.TextDeliveryChoice, TextDeliveryMode.Keystrokes, "DeliveryKeystrokes");
        AddInputOption(_settingsView.TextDeliveryChoice, TextDeliveryMode.Clipboard, "DeliveryClipboard");
        AddInputOption(_settingsView.ClipboardAfterPasteChoice, ClipboardAfterPaste.Restore, "ClipboardRestore");
        AddInputOption(_settingsView.ClipboardAfterPasteChoice, ClipboardAfterPaste.Clear, "ClipboardClear");
        AddInputOption(_settingsView.ClipboardAfterPasteChoice, ClipboardAfterPaste.Keep, "ClipboardKeep");
        _settingsView.RecordingDeviceChoice.SelectionChanged += (_, _) =>
        {
            if (_settingsView.RecordingDeviceChoice.SelectedItem is ComboBoxItem { IsEnabled: true } item)
                ChangeSetting(Settings with { RecordingDeviceId = item.Tag as string });
        };
        _settingsView.RefreshRecordingDevices.Click += (_, _) =>
        {
            _refreshingSettings = true;
            try { RefreshRecordingDevices(); }
            finally { _refreshingSettings = false; }
        };
        _settingsView.TextDeliveryChoice.SelectionChanged += (_, _) =>
        {
            if (_settingsView.TextDeliveryChoice.SelectedItem is ComboBoxItem { Tag: TextDeliveryMode mode })
                ChangeSetting(Settings with { TextDeliveryMode = mode });
        };
        _settingsView.ClipboardAfterPasteChoice.SelectionChanged += (_, _) =>
        {
            if (_settingsView.ClipboardAfterPasteChoice.SelectedItem is ComboBoxItem { Tag: ClipboardAfterPaste action })
                ChangeSetting(Settings with { ClipboardAfterPaste = action });
        };
    }

    private static void AddInputOption<T>(ComboBox control, T value, string label) where T : struct, Enum =>
        control.Items.Add(new ComboBoxItem { Content = SettingsText(label), Tag = value });

    private static void SelectInputOption<T>(ComboBox control, T value) where T : struct, Enum =>
        control.SelectedItem = control.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, value))
            ?? control.Items[0];

    private void RefreshInputSettings()
    {
        if (_settingsView.RecordingDeviceChoice.Items.Count == 0)
            RefreshRecordingDevices();
        else
            SelectRecordingDevice();

        SelectInputOption(_settingsView.TextDeliveryChoice, Settings.TextDeliveryMode);
        SelectInputOption(_settingsView.ClipboardAfterPasteChoice, Settings.ClipboardAfterPaste);
        _settingsView.ClipboardOptions.Visibility = Settings.TextDeliveryMode == TextDeliveryMode.Keystrokes
            ? Visibility.Collapsed : Visibility.Visible;
        _settingsView.TextDeliveryHelp.Text = SettingsText(Settings.TextDeliveryMode switch
        {
            TextDeliveryMode.Keystrokes => "DeliveryKeystrokesHelp",
            TextDeliveryMode.Clipboard => "DeliveryClipboardHelp",
            _ => "DeliveryAutomaticHelp"
        });
    }

    private void RefreshRecordingDevices()
    {
        var choice = _settingsView.RecordingDeviceChoice;
        choice.Items.Clear();
        choice.Items.Add(new ComboBoxItem { Content = SettingsText("RecordingDeviceDefault") });
        var status = _settingsView.RecordingDeviceStatus;
        status.Visibility = Visibility.Collapsed;
        var listedDevices = true;
        try
        {
            foreach (var device in MicrophoneRecorder.GetDevices())
                AddOption(choice, device.Id, device.Name);
        }
        catch (Exception exception)
        {
            listedDevices = false;
            status.Text = SettingsText("RecordingDevicesUnavailable", exception.Message);
            status.Visibility = Visibility.Visible;
        }
        if (Settings.RecordingDeviceId is { } id &&
            !choice.Items.OfType<ComboBoxItem>().Any(item => Equals(item.Tag, id)))
        {
            choice.Items.Add(new ComboBoxItem
            {
                Content = SettingsText(listedDevices ? "RecordingDeviceDisconnected" : "RecordingDeviceUnavailable"),
                Tag = id,
                IsEnabled = false
            });
        }
        SelectRecordingDevice();
    }

    private void SelectRecordingDevice()
    {
        var choice = _settingsView.RecordingDeviceChoice;
        choice.SelectedItem = choice.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => Equals(item.Tag, Settings.RecordingDeviceId)) ?? choice.Items[0];
    }
}
