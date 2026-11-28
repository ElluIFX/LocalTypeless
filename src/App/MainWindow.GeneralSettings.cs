using Microsoft.UI.Xaml.Controls;
using OpenTypeless.Core;
using OpenTypeless.Desktop;

namespace OpenTypeless;

public sealed partial class MainWindow
{
    private bool _loginStartupBusy;
    private bool _lastLoginStartupState;

    private void SetupGeneralSettings()
    {
        AddInputOption(_settingsView.CloseBehaviorChoice, WindowCloseBehavior.HideToTray, "CloseToTray");
        AddInputOption(_settingsView.CloseBehaviorChoice, WindowCloseBehavior.Exit, "CloseAndExit");
        _settingsView.CloseBehaviorChoice.SelectionChanged += (_, _) =>
        {
            if (_settingsView.CloseBehaviorChoice.SelectedItem is ComboBoxItem { Tag: WindowCloseBehavior behavior })
                ChangeSetting(Settings with { CloseBehavior = behavior });
        };
        _settingsView.Loaded += async (_, _) => await UpdateLoginStartupAsync();
        _settingsView.LoginStartupChoice.Toggled += async (_, _) =>
        {
            if (!_loginStartupBusy)
                await UpdateLoginStartupAsync(_settingsView.LoginStartupChoice.IsOn);
        };
    }

    private async Task UpdateLoginStartupAsync(bool? requested = null)
    {
        if (_loginStartupBusy || _quitting) return;
        _loginStartupBusy = true;
        var choice = _settingsView.LoginStartupChoice;
        var status = _settingsView.LoginStartupStatus;
        choice.IsEnabled = false;
        status.Text = SettingsText(requested is null ? "LoginStartupReading" : "LoginStartupUpdating");
        Exception? writeError = null;
        try
        {
            if (requested is bool enabled)
            {
                try { await Task.Run(() => LoginStartup.SetEnabled(enabled)); }
                catch (Exception exception) { writeError = exception; }
            }

            _lastLoginStartupState = await Task.Run(LoginStartup.IsEnabled);
            if (_quitting) return;
            choice.IsOn = _lastLoginStartupState;
            choice.IsEnabled = true;
            status.Text = SettingsText("LoginStartupHelp");
            if (writeError is not null)
                Inform(SettingsText("LoginStartupWriteFailed", writeError.Message), InfoBarSeverity.Error);
            else if (requested is bool target && target != _lastLoginStartupState)
                Inform(SettingsText("LoginStartupStateMismatch"), InfoBarSeverity.Warning);
        }
        catch (Exception exception)
        {
            if (_quitting) return;
            choice.IsOn = _lastLoginStartupState;
            status.Text = SettingsText("LoginStartupUnavailable");
            Inform(writeError is null
                ? SettingsText("LoginStartupReadFailed", exception.Message)
                : SettingsText("LoginStartupWriteFailed", writeError.Message), InfoBarSeverity.Error);
        }
        finally { _loginStartupBusy = false; }
    }
}
