using System.Diagnostics;
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using LocalTypeless.Core;
using LocalTypeless.Desktop;

namespace LocalTypeless;

public sealed partial class MainWindow
{
    private bool _updateCheckBusy;
    private bool _updateDownloadBusy;
    private CancellationTokenSource? _updateDownloadCancel;
    private Button? _checkUpdatesButton;
    private ProgressRing? _checkUpdatesRing;
    private StackPanel? _updateProgressPanel;
    private TextBlock? _updateProgressText;
    private ProgressBar? _updateProgressBar;
    private Button? _updateCancelButton;

    private static string CurrentAppVersion()
    {
        var assembly = typeof(MainWindow).Assembly;
        return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? assembly.GetName().Version?.ToString(3)
            ?? "0.0.0";
    }

    private FrameworkElement BuildUpdateAboutCard()
    {
        _checkUpdatesRing = new ProgressRing
        {
            Width = 18,
            Height = 18,
            IsActive = _updateCheckBusy,
            Visibility = _updateCheckBusy ? Visibility.Visible : Visibility.Collapsed
        };
        _checkUpdatesButton = EditorAction(SettingsText("CheckForUpdates"), CheckForUpdatesManualAsync);
        _checkUpdatesButton.IsEnabled = !_updateCheckBusy && !_updateDownloadBusy;

        var actionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _checkUpdatesButton, _checkUpdatesRing }
        };

        _updateProgressText = EditorText("", secondary: true);
        _updateProgressBar = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0 };
        _updateCancelButton = new Button
        {
            Content = L10n.Get("Editor.Cancel"),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        _updateCancelButton.Click += (_, _) => _updateDownloadCancel?.Cancel();

        _updateProgressPanel = new StackPanel
        {
            Spacing = 6,
            Visibility = _updateDownloadBusy ? Visibility.Visible : Visibility.Collapsed,
            Children = { _updateProgressText, _updateProgressBar, _updateCancelButton }
        };

        var cardContent = new StackPanel
        {
            Spacing = 10,
            Children = { actionRow, _updateProgressPanel }
        };

        return AboutActionCard(
            "\uE895", BadgeTone.Accent,
            SettingsText("SoftwareUpdates"), SettingsText("SoftwareUpdatesDescription"),
            cardContent);
    }

    private async Task StartAutomaticUpdateCheckAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), _closing.Token);
            if (_quitting) return;

            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!AppUpdater.IsAutomaticCheckDue(Settings, now)) return;

            var result = await AppUpdater.CheckForUpdatesAsync(_updateHttp, CurrentAppVersion(), _closing.Token);
            if (_quitting) return;

            var afterCheck = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (result.Status is UpdateCheckStatus.UpToDate or UpdateCheckStatus.UpdateAvailable or UpdateCheckStatus.NoRelease)
            {
                ChangeSetting(Settings with { LastUpdateCheckUnixSeconds = afterCheck, UpdateRetryAfterUnixSeconds = 0 });
            }
            else if (result.Status == UpdateCheckStatus.RateLimited)
            {
                ChangeSetting(Settings with { UpdateRetryAfterUnixSeconds = afterCheck + 3600 });
            }

            if (result.Status == UpdateCheckStatus.UpdateAvailable &&
                !AppUpdater.IsVersionSkipped(Settings, result.LatestVersion))
            {
                var captured = result;
                Inform(
                    SettingsText("UpdateAvailableBanner", AppUpdater.NormalizeVersion(captured.LatestVersion)),
                    InfoBarSeverity.Informational,
                    SettingsText("ViewUpdate"),
                    () => _ = ShowUpdateResultDialogAsync(captured, automatic: true));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            DiagnosticLog.Failure("update.auto_check", exception);
        }
    }

    private async Task CheckForUpdatesManualAsync()
    {
        if (_updateCheckBusy || _updateDownloadBusy || _quitting) return;
        _updateCheckBusy = true;
        SetUpdateCheckUiBusy(true);
        UpdateCheckResult result;
        try
        {
            result = await AppUpdater.CheckForUpdatesAsync(_updateHttp, CurrentAppVersion(), _closing.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            DiagnosticLog.Failure("update.manual_check", exception);
            result = new UpdateCheckResult(UpdateCheckStatus.Error);
        }
        finally
        {
            _updateCheckBusy = false;
            SetUpdateCheckUiBusy(false);
        }

        if (_quitting) return;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (result.Status is UpdateCheckStatus.UpToDate or UpdateCheckStatus.UpdateAvailable or UpdateCheckStatus.NoRelease)
            ChangeSetting(Settings with { LastUpdateCheckUnixSeconds = now, UpdateRetryAfterUnixSeconds = 0 });
        else if (result.Status == UpdateCheckStatus.RateLimited)
            ChangeSetting(Settings with { UpdateRetryAfterUnixSeconds = now + 3600 });

        await ShowUpdateResultDialogAsync(result, automatic: false);
    }

    private async Task ShowUpdateResultDialogAsync(UpdateCheckResult result, bool automatic)
    {
        if (_quitting || Content?.XamlRoot is null) return;

        if (result.Status == UpdateCheckStatus.UpdateAvailable)
        {
            var versionLabel = AppUpdater.NormalizeVersion(result.LatestVersion);
            var releaseUrl = AppUpdater.SafeReleaseUrl(result.ReleaseUrl);
            var hasAsset = result.Asset is not null;
            var dialog = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = SettingsText("UpdateAvailableTitle"),
                Content = SettingsText(hasAsset ? "UpdateAvailableMessage" : "UpdateAvailableNoAssetMessage", versionLabel),
                PrimaryButtonText = SettingsText(hasAsset ? "UpdateDownloadAndInstall" : "UpdateOpenRelease"),
                SecondaryButtonText = automatic
                    ? SettingsText("UpdateSkipVersion")
                    : (hasAsset ? SettingsText("UpdateOpenRelease") : ""),
                CloseButtonText = SettingsText("UpdateLater"),
                DefaultButton = ContentDialogButton.Primary
            };

            var choice = await dialog.ShowAsync();
            if (_quitting) return;

            if (choice == ContentDialogResult.Primary)
            {
                if (hasAsset && result.Asset is not null)
                    await DownloadAndInstallUpdateAsync(result.Asset, releaseUrl);
                else
                    OpenExternalUrl(releaseUrl);
            }
            else if (choice == ContentDialogResult.Secondary)
            {
                if (automatic)
                {
                    ChangeSetting(Settings with { SkippedUpdateVersion = versionLabel });
                    Inform("");
                }
                else
                {
                    OpenExternalUrl(releaseUrl);
                }
            }
            return;
        }

        var (titleKey, message) = result.Status switch
        {
            UpdateCheckStatus.UpToDate => ("UpdateUpToDateTitle", SettingsText("UpdateUpToDateMessage", CurrentAppVersion())),
            UpdateCheckStatus.NoRelease => ("UpdateNoReleaseTitle", SettingsText("UpdateNoReleaseMessage")),
            UpdateCheckStatus.RateLimited => ("UpdateRateLimitedTitle", SettingsText("UpdateRateLimitedMessage")),
            _ => ("UpdateCheckFailedTitle", SettingsText("UpdateCheckFailedMessage"))
        };

        var infoDialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = SettingsText(titleKey),
            Content = message,
            CloseButtonText = SettingsText("UpdateClose")
        };
        await infoDialog.ShowAsync();
    }

    private async Task DownloadAndInstallUpdateAsync(UpdateAsset asset, string releaseUrl)
    {
        if (_updateDownloadBusy || _quitting) return;
        _updateDownloadBusy = true;
        _updateDownloadCancel = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        ShowDestination(Destination.About);
        SetUpdateDownloadUi(active: true, indeterminate: false, progressPercent: 0,
            SettingsText("UpdateDownloadingStatus", asset.Version, 0.0, asset.Size / (1024.0 * 1024.0)),
            canCancel: true);

        UpdateDownloadResult download;
        try
        {
            var progress = new Progress<(long Downloaded, long Total)>(report =>
            {
                var pct = report.Total > 0 ? Math.Clamp(report.Downloaded * 100.0 / report.Total, 0, 100) : 0;
                var downloadedMb = report.Downloaded / (1024.0 * 1024.0);
                var totalMb = report.Total / (1024.0 * 1024.0);
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_updateDownloadBusy) return;
                    SetUpdateDownloadUi(active: true, indeterminate: false, progressPercent: pct,
                        SettingsText("UpdateDownloadingStatus", asset.Version, downloadedMb, totalMb),
                        canCancel: true);
                });
            });

            download = await AppUpdater.DownloadUpdateAsync(_updateHttp, asset, progress, _updateDownloadCancel.Token);
        }
        finally
        {
            _updateDownloadCancel.Dispose();
            _updateDownloadCancel = null;
        }

        if (_quitting)
        {
            _updateDownloadBusy = false;
            return;
        }

        if (download.Status == UpdateDownloadStatus.Cancelled)
        {
            _updateDownloadBusy = false;
            SetUpdateDownloadUi(active: false, indeterminate: false, progressPercent: 0, "", canCancel: false);
            return;
        }

        if (download.Status != UpdateDownloadStatus.Succeeded || string.IsNullOrEmpty(download.ZipPath))
        {
            _updateDownloadBusy = false;
            SetUpdateDownloadUi(active: false, indeterminate: false, progressPercent: 0, "", canCancel: false);

            var messageKey = download.Status switch
            {
                UpdateDownloadStatus.FileFailed => "UpdateDownloadFileFailedMessage",
                UpdateDownloadStatus.IntegrityFailed => "UpdateDownloadIntegrityFailedMessage",
                _ => "UpdateDownloadNetworkFailedMessage"
            };
            if (Content?.XamlRoot is not null)
            {
                var failedDialog = new ContentDialog
                {
                    XamlRoot = Content.XamlRoot,
                    Title = SettingsText("UpdateDownloadFailedTitle"),
                    Content = SettingsText(messageKey),
                    PrimaryButtonText = SettingsText("UpdateRetry"),
                    SecondaryButtonText = SettingsText("UpdateOpenRelease"),
                    CloseButtonText = SettingsText("UpdateClose"),
                    DefaultButton = ContentDialogButton.Primary
                };
                var choice = await failedDialog.ShowAsync();
                if (choice == ContentDialogResult.Primary)
                    await DownloadAndInstallUpdateAsync(asset, releaseUrl);
                else if (choice == ContentDialogResult.Secondary)
                    OpenExternalUrl(releaseUrl);
            }
            return;
        }

        SetUpdateDownloadUi(active: true, indeterminate: true, progressPercent: 100,
            SettingsText("UpdateInstallingStatus"), canCancel: false);

        var currentExe = Environment.ProcessPath ?? "";
        var launched = await Task.Run(() =>
            AppUpdater.StageAndLaunchUpdate(download.ZipPath, asset.Version, currentExe, Environment.ProcessId));

        _updateDownloadBusy = false;
        if (launched)
        {
            RequestQuit();
            return;
        }

        SetUpdateDownloadUi(active: false, indeterminate: false, progressPercent: 0, "", canCancel: false);
        if (Content?.XamlRoot is not null)
        {
            var launchDialog = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = SettingsText("UpdateLaunchFailedTitle"),
                Content = SettingsText("UpdateLaunchFailedMessage"),
                PrimaryButtonText = SettingsText("UpdateOpenRelease"),
                CloseButtonText = SettingsText("UpdateClose"),
                DefaultButton = ContentDialogButton.Primary
            };
            if (await launchDialog.ShowAsync() == ContentDialogResult.Primary)
                OpenExternalUrl(releaseUrl);
        }
    }

    private void SetUpdateCheckUiBusy(bool busy)
    {
        if (_checkUpdatesButton is not null)
            _checkUpdatesButton.IsEnabled = !busy && !_updateDownloadBusy;
        if (_checkUpdatesRing is not null)
        {
            _checkUpdatesRing.IsActive = busy;
            _checkUpdatesRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void SetUpdateDownloadUi(bool active, bool indeterminate, double progressPercent, string statusText, bool canCancel)
    {
        if (_checkUpdatesButton is not null)
            _checkUpdatesButton.IsEnabled = !active && !_updateCheckBusy;
        if (_updateProgressPanel is not null)
            _updateProgressPanel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (_updateProgressText is not null)
            _updateProgressText.Text = statusText;
        if (_updateProgressBar is not null)
        {
            _updateProgressBar.IsIndeterminate = indeterminate;
            _updateProgressBar.Value = progressPercent;
        }
        if (_updateCancelButton is not null)
            _updateCancelButton.Visibility = canCancel ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void OpenExternalUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }
}
