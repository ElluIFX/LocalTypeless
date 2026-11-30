using Microsoft.UI.Xaml;
using LocalTypeless.Core;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace LocalTypeless;

public partial class App : Application
{
    internal static readonly string LegacyConfigDirectory =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LocalTypeless");
    private MainWindow? _window;
    private EventWaitHandle? _activate;
    private RegisteredWaitHandle? _activationWait;

    public App()
    {
        var directory = AppContext.GetData("LocalTypeless.DataDirectory") as string ??
            Path.Combine(PortableResources.DirectoryPath, "Config");
        string? preference = null;
        try
        {
            var settingsPath = Path.Combine(directory, "settings.json");
            if (!File.Exists(settingsPath)) settingsPath = Path.Combine(LegacyConfigDirectory, "settings.json");
            if (File.Exists(settingsPath))
            {
                using var stream = File.OpenRead(settingsPath);
                using var settings = JsonDocument.Parse(stream);
                if (settings.RootElement.ValueKind == JsonValueKind.Object &&
                    settings.RootElement.TryGetProperty(nameof(AppSettings.InterfaceLanguage), out var value) &&
                    value.ValueKind == JsonValueKind.String) preference = value.GetString();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Desktop.DiagnosticLog.Failure("settings.language", ex);
        }
        var language = L10n.ResolveLanguage(preference, Windows.System.UserProfile.GlobalizationPreferences.Languages);
        L10n.Apply(language);
        Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = language;
        // Native dialogs use the thread's preferred MUI language when installed.
        SetThreadPreferredUILanguages(0x8, language + "\0\0", out _);
        UnhandledException += (_, e) => Desktop.DiagnosticLog.Failure("app.unhandled", e.Exception);
        InitializeComponent();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool SetThreadPreferredUILanguages(uint flags, string languages, out uint count);

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var startInTray = Environment.GetCommandLineArgs().Skip(1)
            .Contains("--startup", StringComparer.OrdinalIgnoreCase);
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\LocalTypeless.Activate", out var first);
        if (!first)
        {
            if (!startInTray) _activate.Set();
            Exit();
            return;
        }
        _window = new MainWindow();
        _window.Closed += (_, _) =>
        {
            _activationWait?.Unregister(null);
            _activate.Dispose();
        };
        _activationWait = ThreadPool.RegisterWaitForSingleObject(_activate,
            (_, _) => _window.DispatcherQueue.TryEnqueue(_window.Reveal), null, Timeout.Infinite, false);
        if (!startInTray) _window.Activate();
    }
}
