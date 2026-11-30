using Microsoft.UI.Xaml.Controls;
using LocalTypeless.Core;
using LocalTypeless.Desktop;

namespace LocalTypeless;

public sealed partial class MainWindow
{
    private bool _loginStartupBusy;
    private bool _lastLoginStartupState;
    private bool _confirmingHistoryRetention;

    private void SetupGeneralSettings()
    {
        AddInputOption(_settingsView.CloseBehaviorChoice, WindowCloseBehavior.HideToTray, "CloseToTray");
        AddInputOption(_settingsView.CloseBehaviorChoice, WindowCloseBehavior.Exit, "CloseAndExit");
        _settingsView.CloseBehaviorChoice.SelectionChanged += (_, _) =>
        {
            if (_settingsView.CloseBehaviorChoice.SelectedItem is ComboBoxItem { Tag: WindowCloseBehavior behavior })
                ChangeSetting(Settings with { CloseBehavior = behavior });
        };
        var retention = _settingsView.HistoryRetentionChoice;
        AddInputOption(retention, HistoryRetention.OneYear, "HistoryOneYear");
        AddInputOption(retention, HistoryRetention.OneMonth, "HistoryOneMonth");
        AddInputOption(retention, HistoryRetention.SevenDays, "HistorySevenDays");
        AddInputOption(retention, HistoryRetention.OneDay, "HistoryOneDay");
        AddInputOption(retention, HistoryRetention.Off, "HistoryOff");
        retention.SelectionChanged += async (_, _) =>
        {
            if (!_refreshingSettings && !_confirmingHistoryRetention &&
                retention.SelectedItem is ComboBoxItem { Tag: HistoryRetention requested } &&
                requested != Settings.DictationHistoryRetention)
                await ChangeHistoryRetentionAsync(requested);
        };
        _settingsView.Loaded += async (_, _) => await UpdateLoginStartupAsync();
        _settingsView.LoginStartupChoice.Toggled += async (_, _) =>
        {
            if (!_loginStartupBusy)
                await UpdateLoginStartupAsync(_settingsView.LoginStartupChoice.IsOn);
        };
        var frequency = _settingsView.UpdateCheckFrequencyChoice;
        AddInputOption(frequency, UpdateCheckFrequency.Hourly, "UpdateFrequencyHourly");
        AddInputOption(frequency, UpdateCheckFrequency.Daily, "UpdateFrequencyDaily");
        AddInputOption(frequency, UpdateCheckFrequency.Weekly, "UpdateFrequencyWeekly");
        AddInputOption(frequency, UpdateCheckFrequency.Monthly, "UpdateFrequencyMonthly");
        _settingsView.AutoCheckUpdatesChoice.Toggled += (_, _) =>
        {
            if (_refreshingSettings) return;
            var enabled = _settingsView.AutoCheckUpdatesChoice.IsOn;
            _settingsView.UpdateCheckFrequencyChoice.IsEnabled = enabled;
            ChangeSetting(Settings with { AutoCheckUpdates = enabled });
        };
        frequency.SelectionChanged += (_, _) =>
        {
            if (!_refreshingSettings &&
                frequency.SelectedItem is ComboBoxItem { Tag: UpdateCheckFrequency selected } &&
                selected != Settings.UpdateCheckFrequency)
                ChangeSetting(Settings with { UpdateCheckFrequency = selected });
        };
    }

    private async Task ChangeHistoryRetentionAsync(HistoryRetention requested)
    {
        _confirmingHistoryRetention = true;
        _settingsView.HistoryRetentionChoice.IsEnabled = false;
        try
        {
            if (requested == HistoryRetention.Off && await Task.Run(_history.HasEntries) && !_quitting &&
                !await ConfirmAsync(SettingsText("DisableHistoryTitle"), SettingsText("DisableHistoryConfirmation"),
                    SettingsText("DisableHistoryAction")))
            {
                RefreshSettings();
                return;
            }
            ChangeSetting(Settings with { DictationHistoryRetention = requested });
            await _historyPolicyUpdate;
        }
        catch (Exception exception)
        {
            DiagnosticLog.Failure("history.retention", exception);
            if (!_quitting)
            {
                Inform(SettingsText("HistoryReadFailed"), InfoBarSeverity.Warning);
                RefreshSettings();
            }
        }
        finally
        {
            _settingsView.HistoryRetentionChoice.IsEnabled = true;
            _confirmingHistoryRetention = false;
        }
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
