using System.Net.Http;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenTypeless.Core;
using OpenTypeless.Desktop;
using OpenTypeless.Speech;
using Windows.Graphics;

namespace OpenTypeless;

public sealed partial class MainWindow : Window
{
    private static readonly string DataDirectory = AppContext.GetData("OpenTypeless.DataDirectory") as string ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenTypeless");
    private readonly SettingsStore Store = new(DataDirectory);
    private readonly StatisticsStore _statistics = new(DataDirectory);
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(90) };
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
    private bool _capturingKey, _quitting, _allowClose;
    private ShortcutField? _captureField;
    private string _page = "home";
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
            Settings = Store.Load();
            if (Settings.Speech is null || SpeechModelStore.Models.All(model => model.Id != Settings.Speech.ModelId))
            {
                Settings = Settings with { Speech = new LocalSpeechSettings() };
                startupWarning = "已恢复默认语音模型设置";
            }
        }
        catch (Exception ex) { Settings = new AppSettings(); startupWarning = $"无法加载设置：{ex.Message}"; }
        try { _totals = _statistics.Load(); }
        catch (Exception ex) { _totals = new(0, 0, TimeSpan.Zero); startupWarning = $"无法加载听写统计：{ex.Message}"; }
        _recognizer = new(_models, () => Settings.Speech);
        _roles = new(_http, Store.Credentials);
        _hotkeys = new(_hwnd);
        _tray = new(_hwnd);
        _overlay = new();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleArea);
        Layout.ActualThemeChanged += (_, _) => ApplyCaptionTheme();
        ApplyTheme();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        var scale = GetDpiForWindow(_hwnd) / 96.0;
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        AppWindow.Resize(new SizeInt32(Math.Min((int)(1100 * scale), work.Width),
            Math.Min((int)(810 * scale), work.Height)));
        _hotkeys.Edge += OnHotkey;
        _hotkeys.CaptureMouseEdge += (key, down) => _captureField?.CaptureMouseEdge(key, down);
        _tray.OpenRequested += () => DispatcherQueue.TryEnqueue(Reveal);
        _tray.CancelRequested += () => DispatcherQueue.TryEnqueue(CancelSession);
        _tray.QuitRequested += () => DispatcherQueue.TryEnqueue(RequestQuit);
        ShortcutField.CaptureChanged += CaptureChanged;
        AppWindow.Closing += (_, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            AppWindow.Hide();
        };
        SetupHome();
        SetupFiles();
        SetupSettings();
        StartupShortcuts();
        Nav.SelectedItem = Nav.MenuItems[0];
        if (startupWarning is not null) Inform(startupWarning, InfoBarSeverity.Warning);
    }

    internal void Reveal()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter presenter && presenter.State == OverlappedPresenterState.Minimized)
            presenter.Restore();
        Activate();
        SetForegroundWindow(_hwnd);
    }

    private void Navigate(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is not string tag || Surface is null) return;
        _page = tag;
        PageTitle.Text = args.SelectedItemContainer.Content?.ToString();
        RefreshPage();
    }

    private void RefreshPage()
    {
        Surface.Content = _page switch
        {
            "roles" => BuildRoles(),
            "words" => BuildWords(),
            "files" => _files,
            "settings" => _settingsView,
            "about" => BuildAbout(),
            _ => _home
        };
        RefreshHome();
        if (_page == "settings") RefreshSettings();
    }

    private void Inform(string message, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        Notice.Message = message;
        Notice.Severity = severity;
        Notice.IsOpen = true;
    }

    private async Task<bool> ConfirmAsync(string title, string message, string verb)
    {
        var dialog = new ContentDialog { XamlRoot = DialogRoot, RequestedTheme = Layout.RequestedTheme, Title = title, Content = message,
            PrimaryButtonText = verb, CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private IEnumerable<(int Id, Hotkey Key, Guid? Role)> Bindings(AppSettings settings)
    {
        yield return (MainKey, settings.Shortcut, null);
        foreach (var role in settings.Roles.Where(r => r.Kind == RoleKind.Custom && r.Enabled && r.Shortcut is not null))
        {
            if (!_roleIds.TryGetValue(role.Id, out var id)) _roleIds[role.Id] = id = _nextRoleId++;
            yield return (id, role.Shortcut!, role.Id);
        }
    }

    private void ApplyBindings(AppSettings settings, bool continueOnError = false)
    {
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
                var reason = $"无法注册 {key}。{error}";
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
        RefreshHome();
    }

    private void CaptureChanged(ShortcutField? field)
    {
        _captureField = field;
        _capturingKey = field is not null;
        _hotkeys.IsSuspended = _capturingKey;
    }

    private void OnHotkey(int id, bool down, long timestamp)
    {
        if (_quitting || _capturingKey) return;
        if (id == CancelKey) { if (down) CancelSession(); return; }
        if (!_registered.TryGetValue(id, out var binding)) return;
        if (_active is not null)
        {
            if (!_listening || _active.Preview || id != _active.BindingId) return;
            if (_active.Gesture.ShouldFinish(down, Stopwatch.GetElapsedTime(_active.StartStamp, timestamp)))
                _ = FinishRecordingAsync();
            return;
        }
        if (VisualTreeHelper.GetOpenPopupsForXamlRoot(DialogRoot).Count > 0) return;
        if (down) BeginRecording(binding.Role, preview: false, id, binding.Key.Mode, timestamp);
    }

    private async void RequestQuit()
    {
        if (_quitting) return;
        _quitting = true;
        _closing.Cancel();
        CancelSession();
        _fileCancel?.Cancel();
        _modelOperation?.Cancel();
        try
        {
            while (_active is not null || _fileCancel is not null || _modelOperation is not null || _retrying || _savingSubtitles)
                await Task.Delay(50);
            ShortcutField.CaptureChanged -= CaptureChanged;
            _hotkeys.Dispose();
            _overlay.Dispose();
            _tray.Dispose();
            _recognizer.Dispose();
            _http.Dispose();
            _closing.Dispose();
        }
        finally { _allowClose = true; Close(); }
    }

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
}
