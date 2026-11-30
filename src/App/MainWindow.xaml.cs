using System.Net.Http;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using LocalTypeless.Core;
using LocalTypeless.Desktop;
using LocalTypeless.Speech;
using Windows.Graphics;

namespace LocalTypeless;

public sealed partial class MainWindow : Window
{
    private static readonly string DataDirectory = AppContext.GetData("LocalTypeless.DataDirectory") as string ??
        Path.Combine(PortableResources.DirectoryPath, "Config");
    private readonly SettingsStore Store = new(DataDirectory);
    private readonly StatisticsStore _statistics = new(DataDirectory);
    private readonly HttpClient _http;
    private readonly HttpClient _updateHttp;
    private readonly ProviderClient _provider;
    private readonly SpeechModelStore _models = new();
    private readonly ConfigurableSpeechRecognizer _recognizer;
    private readonly RolePipeline _roles;
    private readonly StatusOverlay _overlay;
    private readonly NativeHotkeys _hotkeys;
    private readonly NativeTray _tray;
    private readonly nint _hwnd;
    private readonly DictationView _home = new();
    private readonly SubtitleView _files = new();
    private readonly Dictionary<int, (Hotkey Key, Guid? Role)> _registered = [];
    private readonly Dictionary<Guid, int> _roleIds = [];
    private int _nextRoleId = 100;
    private bool _capturingKey, _quitting, _allowClose, _shortcutsPaused, _persistentGlobalWarning;
    private ShortcutField? _captureField;
    private OnboardingDialog? _onboardingDialog;
    private bool _onboardingPending;
    private AppSettings Settings { get; set; }
    private XamlRoot DialogRoot => Layout.XamlRoot;
    private DictationStatistics _totals;
    private const int MainKey = 1, CancelKey = 2;

    public MainWindow()
    {
        InitializeComponent();
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        string? startupWarning = null;
        try
        {
            Store.InitializeFrom(App.LegacyConfigDirectory);
            Settings = Store.Load();
            if (Settings.Speech is null || SpeechModelStore.Models.All(model => model.Id != Settings.Speech.ModelId))
            {
                Settings = Settings with { Speech = new LocalSpeechSettings() };
                startupWarning = L10n.Get("Editor.RestoredModel");
            }
            if (Settings.DefaultShortcut?.UsesPrimaryMouseButtons == true || Settings.Roles.Any(role => role.Shortcut?.UsesPrimaryMouseButtons == true))
            {
                Settings = Settings with
                {
                    DefaultShortcut = Settings.DefaultShortcut?.UsesPrimaryMouseButtons == true ? null : Settings.DefaultShortcut,
                    Roles = Settings.Roles.Select(role => role.Shortcut?.UsesPrimaryMouseButtons == true
                        ? role with { Shortcut = null } : role).ToList()
                };
                startupWarning = L10n.Get("Editor.PrimaryMouseBindingsRestored");
            }
        }
        catch (Exception ex) { Settings = new AppSettings(); startupWarning = L10n.Get("Editor.SettingsLoad", ex.Message); }
        try { _totals = _statistics.Load(); }
        catch (Exception ex) { _totals = new(0, 0, TimeSpan.Zero); startupWarning = L10n.Get("Editor.StatisticsLoad", ex.Message); }
        _models.ProxyProvider = () => Settings.ModelDownloadProxy;
        _http = ProviderHttp.CreateClient(() => Settings.LlmProxy);
        _updateHttp = ProviderHttp.CreateClient(() => Settings.ModelDownloadProxy);
        _recognizer = new(_models, () => Settings.Speech);
        _recognizer.TraceLogged += DiagnosticLog.Write;
        _provider = new(_http, RecordProviderUsage);
        _roles = new(_provider, Store.Credentials);
        _hotkeys = new(_hwnd);
        _tray = new(_hwnd, DispatcherQueue);
        _overlay = new(DispatcherQueue);
        _overlay.CancelRequested += CancelSession;
        _overlay.CopyRequested += CopyLatestFromOverlay;
        _meterTimer = DispatcherQueue.CreateTimer();
        _speechReleaseTimer = DispatcherQueue.CreateTimer();
        _speechReleaseTimer.IsRepeating = false;
        _speechReleaseTimer.Tick += (_, _) => ScheduleSpeechRelease();
        _modelProgressTimer = DispatcherQueue.CreateTimer();
        _modelProgressTimer.Interval = TimeSpan.FromMilliseconds(180);
        _modelProgressTimer.Tick += (_, _) => RefreshModelTransferProgress();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleArea);
        Layout.ActualThemeChanged += (_, _) =>
        {
            ApplyCaptionTheme();
            _overlay.SetAppearance(Layout.ActualTheme, Settings.Material);
        };
        ApplyTheme();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        var scale = GetDpiForWindow(_hwnd) / 96.0;
        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var work = display.WorkArea;
        var width = Math.Min((int)(1100 * scale), work.Width);
        var height = Math.Min((int)(810 * scale), work.Height);
        AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2,
            work.Y + (work.Height - height) / 2, width, height), display);
        _hotkeys.Edge += OnHotkey;
        _hotkeys.HoldPreparing += () =>
        {
            if (!_quitting && !_capturingKey && !_retrying && _active is null && _onboardingDialog is null)
                _overlay.PrepareRecordingFrame(L10n.Get("Desktop.Recording"));
        };
        _hotkeys.InputReset += () =>
        {
            if (_listening) CancelSession();
        };
        _hotkeys.AvailabilityChanged += available =>
        {
            _persistentGlobalWarning = !available;
            Inform(available ? L10n.Get("Editor.ShortcutsRecovered") : L10n.Get("Editor.ShortcutsUnavailable"),
                available ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        };
        _hotkeys.CaptureMouseEdge += (key, down) => _captureField?.CaptureEdge(key, down);
        _hotkeys.CaptureKeyboardEdge += (key, down) => _captureField?.CaptureEdge(key, down);
        _tray.Invoked += command => DispatcherQueue.TryEnqueue(() => ExecuteTrayCommand(command));
        ShortcutField.CaptureChanged += CaptureChanged;
        AppWindow.Closing += (_, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            if (Settings.CloseBehavior == WindowCloseBehavior.Exit) RequestQuit();
            else
            {
                AppWindow.Hide();
                ScheduleMemoryTrim(aggressive: true);
            }
        };
        SetupHome();
        SetupFiles();
        SetupSettings();
        StartupShortcuts();
        RegisterDestinations();
        ShowDestination(Destination.Dictation);
        if (startupWarning is not null) Inform(startupWarning, InfoBarSeverity.Warning);
        _ = PrepareSpeechAtStartupAsync();
        _ = StartAutomaticUpdateCheckAsync();
        WarmProviderDns(Settings);
        ScheduleMemoryTrim(aggressive: true, delayMs: 5000);
        if (!Environment.GetCommandLineArgs().Skip(1).Contains("--startup", StringComparer.OrdinalIgnoreCase))
            Layout.Loaded += ShowOnboardingWhenLoaded;
    }

    private void ShowOnboardingWhenLoaded(object sender, RoutedEventArgs args)
    {
        Layout.Loaded -= ShowOnboardingWhenLoaded;
        _ = MaybeShowOnboardingAsync();
    }

    private async Task MaybeShowOnboardingAsync()
    {
        if (_quitting || _onboardingDialog is not null || Settings.CompletedOnboardingVersion >= AppSettings.CurrentOnboardingVersion)
            return;

        if (Layout.XamlRoot is not { } root)
        {
            Layout.Loaded -= ShowOnboardingWhenLoaded;
            Layout.Loaded += ShowOnboardingWhenLoaded;
            return;
        }

        if (_active is not null || _retrying)
        {
            _onboardingPending = true;
            return;
        }

        _onboardingPending = false;
        try
        {
            _onboardingDialog = new OnboardingDialog(_models, _provider, Store.Credentials, () => Settings, SaveSettings)
            {
                XamlRoot = root,
                RequestedTheme = Layout.RequestedTheme
            };
            StartupShortcuts();
            await _onboardingDialog.ShowAsync();
        }
        catch (Exception ex)
        {
            DiagnosticLog.Failure("onboarding.show", ex);
        }
        finally
        {
            _onboardingDialog = null;
        }

        if (_quitting) return;
        StartupShortcuts();
        RefreshHome();
        RefreshSettings();
        RefreshPage();
        _ = PrepareSpeechAtStartupAsync();
    }

    private void ShowPendingOnboarding()
    {
        if (_onboardingPending && AppWindow.IsVisible)
            _ = MaybeShowOnboardingAsync();
    }

    private static void WarmProviderDns(AppSettings settings)
    {
        foreach (var provider in settings.Providers)
            ProviderHttp.WarmDns(provider.BaseUrl);
    }

    private void ScheduleMemoryTrim(bool aggressive, int delayMs = 400)
    {
        var token = _closing.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                if (delayMs > 0) await Task.Delay(delayMs, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested) ProcessMemory.Trim(aggressive);
            }
            catch { }
        });
    }

    internal void Reveal()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter presenter && presenter.State == OverlappedPresenterState.Minimized)
            presenter.Restore();
        Activate();
        SetForegroundWindow(_hwnd);
        _ = MaybeShowOnboardingAsync();
    }

    private void NavigationModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args)
    {
        if (PageHeadingArea is not null)
            PageHeadingArea.Margin = args.DisplayMode == NavigationViewDisplayMode.Minimal
                ? new Thickness(36, 0, 0, 0) : new Thickness();
    }

    private void OnPageStatusClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        sender.Visibility = Visibility.Collapsed;
        _persistentGlobalWarning = false;
    }

    private void Inform(string message, InfoBarSeverity severity = InfoBarSeverity.Informational,
        string? actionLabel = null, Action? action = null)
    {
        if (message.Length == 0)
        {
            PageStatus.IsOpen = false;
            PageStatus.Visibility = Visibility.Collapsed;
            PageStatus.ActionButton = null;
            _persistentGlobalWarning = false;
            return;
        }
        PageStatus.Severity = severity;
        PageStatus.Message = message;
        if (actionLabel is { Length: > 0 } && action is not null)
        {
            var button = new Button { Content = actionLabel };
            button.Click += (_, _) =>
            {
                Inform("");
                action();
            };
            PageStatus.ActionButton = button;
        }
        else
        {
            PageStatus.ActionButton = null;
        }
        PageStatus.Visibility = Visibility.Visible;
        PageStatus.IsOpen = true;
    }

    private async Task<bool> ConfirmAsync(string title, string message, string verb)
    {
        var dialog = new ContentDialog { XamlRoot = DialogRoot, RequestedTheme = Layout.RequestedTheme, Title = title, Content = message,
            PrimaryButtonText = verb, CloseButtonText = L10n.Get("Editor.Cancel"), DefaultButton = ContentDialogButton.Close };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private IEnumerable<(int Id, Hotkey Key, Guid? Role)> Bindings(AppSettings settings)
    {
        if (_shortcutsPaused || _onboardingDialog is not null) yield break;
        if (settings.DefaultShortcut is { } shortcut) yield return (MainKey, shortcut, null);
        foreach (var role in settings.Roles.Where(r => r.Kind == RoleKind.Custom && r.Enabled && r.Shortcut is not null))
        {
            if (!_roleIds.TryGetValue(role.Id, out var id)) _roleIds[role.Id] = id = _nextRoleId++;
            yield return (id, role.Shortcut!, role.Id);
        }
    }

    private void ApplyBindings(AppSettings settings, bool continueOnError = false)
    {
        _hotkeys.HoldThresholdMilliseconds = settings.HoldThresholdMilliseconds;
        var bindings = Bindings(settings).ToArray();
        foreach (var id in _registered.Keys.Where(id => !bindings.Any(b => b.Id == id && b.Key == _registered[id].Key)).ToArray())
        {
            _hotkeys.Remove(id);
            _registered.Remove(id);
        }
        foreach (var (id, key, role) in bindings)
        {
            if (_registered.ContainsKey(id)) continue;
            if (!_hotkeys.TrySet(id, key, out var error))
            {
                DiagnosticLog.Write("shortcuts.binding", "invalid-or-overlapping");
                var reason = L10n.Get("Editor.RegistrationFailed", key, error);
                if (!continueOnError) throw new InvalidOperationException(reason);
                Inform(reason, InfoBarSeverity.Warning);
                continue;
            }
            _registered[id] = (key, role);
        }
    }

    private void StartupShortcuts() => ApplyBindings(Settings, continueOnError: true);

    private void SaveSettings(AppSettings next)
    {
        SettingsStore.Validate(next);
        var historyChanged = Settings.DictationHistoryRetention != next.DictationHistoryRetention;
        try
        {
            ApplyBindings(next);
            Store.Save(next);
            Settings = next;
        }
        catch
        {
            StartupShortcuts();
            throw;
        }
        ApplyTheme();
        WarmProviderDns(next);
        if (historyChanged) ApplyHistoryRetention();
        RefreshHome();
        RefreshSubtitleActions();
    }

    private void CaptureChanged(ShortcutField? field)
    {
        _captureField = field;
        _capturingKey = field is not null;
        _hotkeys.IsSuspended = _capturingKey;
        _tray.CanToggleShortcuts = !_capturingKey && _active is null;
    }

    private void OnHotkey(int id, bool down, long timestamp)
    {
        if (_quitting || _capturingKey) return;
        if (id == CancelKey) { if (down) CancelSession(); return; }
        if (!_registered.TryGetValue(id, out var binding)) return;
        if (_active is not null)
        {
            if (!_listening || id != _active.BindingId) return;
            if (_active.Gesture.ShouldFinish(down, Stopwatch.GetElapsedTime(_active.StartStamp, timestamp)))
                _ = FinishRecordingAsync();
            return;
        }
        if (Layout.XamlRoot is { } root && VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Count > 0) return;
        if (down) BeginRecording(binding.Role, id, binding.Key.Mode, timestamp);
    }

    private void ExecuteTrayCommand(TrayCommand command)
    {
        if (_quitting) return;
        switch (command)
        {
            case TrayCommand.Open: Reveal(); break;
            case TrayCommand.Speech:
            case TrayCommand.Settings:
                Reveal();
                if (_onboardingDialog is null)
                    ShowDestination(command == TrayCommand.Speech ? Destination.Speech : Destination.Settings);
                break;
            case TrayCommand.CopyLatest:
                if (_active is null) CopyLatestDictation();
                break;
            case TrayCommand.Cancel: CancelSession(); break;
            case TrayCommand.ToggleShortcuts:
                if (_active is not null || _capturingKey) return;
                _shortcutsPaused = !_shortcutsPaused;
                StartupShortcuts();
                RefreshHome();
                break;
            case TrayCommand.Quit: RequestQuit(); break;
        }
    }

    private async void RequestQuit()
    {
        if (_quitting) return;
        _quitting = true;
        ResetSpeechIdleTime();
        _closing.Cancel();
        _onboardingDialog?.Hide();
        _historyMaintenance?.Stop();
        CancelSession();
        _fileCancel?.Cancel();
        _ffmpegDownloadCts?.Cancel();
        _updateDownloadCancel?.Cancel();
        _modelProgressTimer.Stop();
        foreach (var transfer in _modelTransfers.Values.ToArray()) transfer.Cancellation.Cancel();
        try
        {
            while (_active is not null || _fileCancel is not null || _modelTransfers.Count > 0 ||
                _retrying || _savingSubtitles || _loginStartupBusy || !_historyPolicyUpdate.IsCompleted)
                await Task.Delay(50);
            ShortcutField.CaptureChanged -= CaptureChanged;
            _hotkeys.Dispose();
            _overlay.Dispose();
            _tray.Dispose();
            _recognizer.Dispose();
            _http.Dispose();
            _updateHttp.Dispose();
            _closing.Dispose();
        }
        finally { _allowClose = true; Close(); }
    }

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
}
