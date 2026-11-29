using System.Diagnostics;
using System.Reflection;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenTypeless.Core;
using OpenTypeless.Desktop;
using OpenTypeless.Speech;

namespace OpenTypeless;

public sealed partial class MainWindow
{
    private readonly SettingsView _settingsView = new();
    private readonly SpeechSettingsView _speechView = new();
    private readonly DispatcherQueueTimer _speechReleaseTimer;
    private long? _speechIdleSince;
    private bool _releasingIdleSpeech;
    private bool _refreshingSettings;
    private string? _startupSpeechModelId;
    private bool _preparingAtStartup => _startupSpeechModelId is not null;
    private AppMaterial? _appliedMaterial;

    private SpeechModelDefinition SelectedModel =>
        SpeechModelStore.Models.FirstOrDefault(model => model.Id == Settings.Speech.ModelId) ?? SpeechModelStore.Models[0];

    private bool SelectedIsQwen => SelectedModel.Engine == "qwen_asr";
    private bool SelectedIsParaformer => SelectedModel.Engine == "paraformer";
    private bool SelectedUsesAligner => SelectedModel.Engine is "qwen_asr" or "fun_asr_nano";
    private static string SettingsText(string key, params object?[] args) => L10n.Get("Settings." + key, args);
    private static readonly (string Value, string Label)[] QwenLanguages =
    [
        ("arabic", SettingsText("LanguageArabic")), ("german", SettingsText("LanguageGerman")), ("french", SettingsText("LanguageFrench")), ("spanish", SettingsText("LanguageSpanish")),
        ("portuguese", SettingsText("LanguagePortuguese")), ("indonesian", SettingsText("LanguageIndonesian")), ("italian", SettingsText("LanguageItalian")), ("russian", SettingsText("LanguageRussian")),
        ("thai", SettingsText("LanguageThai")), ("vietnamese", SettingsText("LanguageVietnamese")), ("turkish", SettingsText("LanguageTurkish")), ("hindi", SettingsText("LanguageHindi")),
        ("malay", SettingsText("LanguageMalay")), ("dutch", SettingsText("LanguageDutch")), ("swedish", SettingsText("LanguageSwedish")), ("danish", SettingsText("LanguageDanish")),
        ("finnish", SettingsText("LanguageFinnish")), ("polish", SettingsText("LanguagePolish")), ("czech", SettingsText("LanguageCzech")), ("filipino", SettingsText("LanguageFilipino")),
        ("persian", SettingsText("LanguagePersian")), ("greek", SettingsText("LanguageGreek")), ("romanian", SettingsText("LanguageRomanian")),
        ("hungarian", SettingsText("LanguageHungarian")), ("macedonian", SettingsText("LanguageMacedonian"))
    ];
    private string? _languageEngine;

    private void SetupSettings()
    {
        foreach (var model in SpeechModelStore.Models)
            _speechView.ModelChoice.Items.Add(new ComboBoxItem { Tag = model.Id, Content = model.DisplayName });
        AddOption(_speechView.ProviderChoice, "CPU", "CPU");
        AddOption(_speechView.ProviderChoice, "DML", "DirectML");
        foreach (var policy in Enum.GetValues<ModelReleasePolicy>().OrderBy(policy => (int)policy))
        {
            var label = policy switch
            {
                ModelReleasePolicy.Never => SettingsText("ReleaseModelNever"),
                ModelReleasePolicy.Immediately => SettingsText("ReleaseModelImmediately"),
                _ => SettingsText("ReleaseModelDelay", (int)policy)
            };
            _speechView.ReleaseModelChoice.Items.Add(new ComboBoxItem { Tag = policy, Content = label });
        }
        SetupInputSettings();
        SetupGeneralSettings();

        _settingsView.ThemeChoice.SelectionChanged += (_, _) =>
        {
            if (_settingsView.ThemeChoice.SelectedIndex >= 0)
                ChangeSetting(Settings with { Theme = (AppTheme)_settingsView.ThemeChoice.SelectedIndex });
        };
        _settingsView.MaterialChoice.SelectionChanged += (_, _) =>
        {
            if (_settingsView.MaterialChoice.SelectedIndex >= 0)
                ChangeSetting(Settings with { Material = (AppMaterial)_settingsView.MaterialChoice.SelectedIndex });
        };
        _settingsView.InterfaceLanguageChoice.SelectionChanged += (_, _) =>
        {
            if (_refreshingSettings || _settingsView.InterfaceLanguageChoice.SelectedItem is not ComboBoxItem { Tag: string language })
                return;
            var previous = Settings.InterfaceLanguage;
            ChangeSetting(Settings with { InterfaceLanguage = language });
            if (Settings.InterfaceLanguage != previous)
                Inform(SettingsText("InterfaceLanguageChanged"), InfoBarSeverity.Success);
        };
        _settingsView.HoldThresholdChoice.ValueChanged += (_, args) =>
        {
            if (_refreshingSettings || !double.IsFinite(args.NewValue)) return;
            var milliseconds = (int)Math.Round(args.NewValue);
            ChangeSetting(Settings with { HoldThresholdMilliseconds = milliseconds });
            _settingsView.HoldThresholdChoice.Value = Settings.HoldThresholdMilliseconds;
        };
        _settingsView.HoldThresholdChoice.LostFocus += (_, _) =>
        {
            if (double.IsNaN(_settingsView.HoldThresholdChoice.Value))
                _settingsView.HoldThresholdChoice.Value = Settings.HoldThresholdMilliseconds;
        };
        _speechView.ModelChoice.SelectionChanged += (_, _) =>
        {
            if (_speechView.ModelChoice.SelectedItem is ComboBoxItem { Tag: string id } && id != Settings.Speech.ModelId)
            {
                var engine = SpeechModelStore.Models.First(model => model.Id == id).Engine;
                var language = Settings.Speech.Language;
                if (!RecognitionLanguages(engine).Any(option => option.Value == language)) language = "auto";
                ChangeSetting(Settings with { Speech = Settings.Speech with { ModelId = id, Language = language } });
            }
        };
        _speechView.LanguageChoice.SelectionChanged += (_, _) =>
        {
            if (_speechView.LanguageChoice.SelectedItem is ComboBoxItem { Tag: string language })
                ChangeSetting(Settings with { Speech = Settings.Speech with { Language = language } });
        };
        _speechView.ProviderChoice.SelectionChanged += (_, _) =>
        {
            if (_speechView.ProviderChoice.SelectedItem is ComboBoxItem { Tag: string provider })
                ChangeSetting(Settings with { Speech = Settings.Speech with { OnnxProvider = provider } });
        };
        _speechView.GpuChoice.Toggled += (_, _) =>
            ChangeSetting(Settings with { Speech = Settings.Speech with { UseGpu = _speechView.GpuChoice.IsOn } });
        _speechView.PreloadModelChoice.Toggled += (_, _) =>
            ChangeSetting(Settings with { Speech = Settings.Speech with { PreloadOnLaunch = _speechView.PreloadModelChoice.IsOn } });
        _speechView.ReleaseModelChoice.SelectionChanged += (_, _) =>
        {
            if (_refreshingSettings || _speechView.ReleaseModelChoice.SelectedItem is not ComboBoxItem { Tag: ModelReleasePolicy policy })
                return;
            ChangeSetting(Settings with { Speech = Settings.Speech with { ReleasePolicy = policy } });
            ScheduleSpeechRelease();
        };
        _speechView.TemperatureChoice.ValueChanged += (_, args) =>
        {
            if (double.IsFinite(args.NewValue))
                ChangeSetting(Settings with { Speech = Settings.Speech with { Temperature = args.NewValue } });
        };
        _speechView.TemperatureChoice.LostFocus += (_, _) =>
        {
            if (double.IsNaN(_speechView.TemperatureChoice.Value))
                _speechView.TemperatureChoice.Value = Settings.Speech.Temperature;
        };
        _speechView.NormalizationChoice.Toggled += (_, _) =>
            ChangeSetting(Settings with { Speech = Settings.Speech with { InverseTextNormalization = _speechView.NormalizationChoice.IsOn } });
        SetupEngineOptions();

        SetupModelPackages();
    }

    private void ChangeSetting(AppSettings next)
    {
        if (_refreshingSettings || _quitting || next == Settings) return;
        try { SaveSettings(next); }
        catch (Exception exception) { Inform(SettingsText("SettingsSaveFailed", exception.Message), InfoBarSeverity.Error); }
        RefreshSettings();
        RefreshSubtitleActions();
    }

    private static void AddOption(ComboBox control, string value, string label) =>
        control.Items.Add(new ComboBoxItem { Content = label, Tag = value });

    private static void SelectOption(ComboBox control, string value) =>
        control.SelectedItem = control.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, value))
            ?? control.Items[0];

    private void RefreshSettings()
    {
        _refreshingSettings = true;
        try
        {
            if (CurrentDestination == Destination.Speech)
            {
                RefreshSpeechSettings();
                return;
            }

            _settingsView.ThemeChoice.SelectedIndex = Enum.IsDefined(Settings.Theme) ? (int)Settings.Theme : 0;
            _settingsView.MaterialChoice.SelectedIndex = Enum.IsDefined(Settings.Material) ? (int)Settings.Material : 0;
            SelectOption(_settingsView.InterfaceLanguageChoice, Settings.InterfaceLanguage);
            RefreshInputSettings();
            SelectInputOption(_settingsView.CloseBehaviorChoice, Settings.CloseBehavior);
            SelectInputOption(_settingsView.HistoryRetentionChoice, Settings.DictationHistoryRetention);
            _settingsView.HoldThresholdChoice.Value = Settings.HoldThresholdMilliseconds;
            _settingsView.MaterialState.Text = SettingsText("SolidFallback");
            _settingsView.MaterialState.Visibility = Settings.Material != AppMaterial.Solid && _appliedMaterial == AppMaterial.Solid
                ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _refreshingSettings = false; }
    }

    private void RefreshSpeechSettings()
    {
        var model = SelectedModel;
        SelectOption(_speechView.ModelChoice, model.Id);
        if (_languageEngine != model.Engine)
        {
            var languages = _speechView.LanguageChoice;
            languages.Items.Clear();
            foreach (var (value, label) in RecognitionLanguages(model.Engine)) AddOption(languages, value, label);
            _languageEngine = model.Engine;
        }
        SelectOption(_speechView.LanguageChoice, Settings.Speech.Language);
        _speechView.LanguageChoice.IsEnabled = _speechView.LanguageChoice.Items.Count > 1;
        SelectOption(_speechView.ProviderChoice, SelectedIsParaformer ? "CPU" : Settings.Speech.OnnxProvider);
        _speechView.ProviderChoice.IsEnabled = !SelectedIsParaformer;
        _speechView.GpuOptions.Visibility = SelectedUsesAligner ? Visibility.Visible : Visibility.Collapsed;
        _speechView.GpuChoice.IsOn = Settings.Speech.UseGpu;
        _speechView.PreloadModelChoice.IsOn = Settings.Speech.PreloadOnLaunch;
        SelectInputOption(_speechView.ReleaseModelChoice, Settings.Speech.ReleasePolicy);
        _speechView.TemperatureOptions.Visibility = SelectedIsQwen ? Visibility.Visible : Visibility.Collapsed;
        _speechView.TemperatureChoice.Value = Settings.Speech.Temperature;
        _speechView.NormalizationOptions.Visibility = model.Engine == "sensevoice" ? Visibility.Visible : Visibility.Collapsed;
        _speechView.NormalizationChoice.IsOn = Settings.Speech.InverseTextNormalization;
        _speechView.RecognitionOptions.Visibility = SelectedIsParaformer ? Visibility.Collapsed : Visibility.Visible;
        RefreshEngineOptions(model.Engine);
        _speechView.ModelDescription.Text = SelectedIsQwen
            ? SettingsText("QwenDescription")
            : model.Engine switch
            {
                "fun_asr_nano" => SettingsText("FunAsrDescription"),
                "sensevoice" => SettingsText("SenseVoiceDescription"),
                _ => SettingsText("ParaformerDescription")
            };
        RefreshSettingsModelState();
    }

    private static IEnumerable<(string Value, string Label)> RecognitionLanguages(string engine)
    {
        yield return ("auto", SettingsText(engine == "paraformer" ? "LanguageChinese" : "RecognitionAuto"));
        if (engine == "paraformer") yield break;
        yield return ("chinese", SettingsText("LanguageChinese"));
        yield return ("english", SettingsText("LanguageEnglish"));
        yield return ("japanese", SettingsText("LanguageJapanese"));
        if (engine != "fun_asr_nano")
        {
            yield return ("cantonese", SettingsText("LanguageCantonese"));
            yield return ("korean", SettingsText("LanguageKorean"));
        }
        if (engine == "qwen_asr")
            foreach (var option in QwenLanguages) yield return option;
    }

    private void RefreshSettingsModelState()
    {
        var runtime = _recognizer.LastRuntime;
        _speechView.RuntimeStatus.Visibility = runtime is null ? Visibility.Collapsed : Visibility.Visible;
        if (runtime is not null)
        {
            var backend = runtime.Backend.Replace("qwen_asr", "Qwen3-ASR", StringComparison.Ordinal)
                .Replace("fun_asr_nano", "Fun-ASR-Nano", StringComparison.Ordinal)
                .Replace("sensevoice", "SenseVoice-Small", StringComparison.Ordinal)
                .Replace("paraformer", "Paraformer", StringComparison.Ordinal);
            var fallback = runtime.UsedAccelerationFallback ? SettingsText("RuntimeFallback") : "";
            var modelName = SpeechModelStore.Models.First(model => model.Id == runtime.ModelId).DisplayName;
            _speechView.RuntimeStatus.Text = SettingsText("LastRuntime", $"{modelName} · {backend}", fallback);
        }
        RefreshModelPackageCards();
    }

    private void RefreshModelStatus()
    {
        RefreshHome();
        RefreshSubtitleActions();
    }

    private bool CanReleaseIdleSpeech => !_quitting && _active is null && _fileCancel is null &&
        !_preparingAtStartup && !_releasingIdleSpeech && _recognizer.LastRuntime is not null;

    private void ResetSpeechIdleTime()
    {
        _speechReleaseTimer.Stop();
        _speechIdleSince = null;
    }

    private void ScheduleSpeechRelease()
    {
        _speechReleaseTimer.Stop();
        if (!CanReleaseIdleSpeech) return;
        var idleSince = _speechIdleSince ??= Stopwatch.GetTimestamp();
        var policy = Settings.Speech.ReleasePolicy;
        if (policy == ModelReleasePolicy.Never) return;

        var remaining = TimeSpan.FromMinutes((int)policy) - Stopwatch.GetElapsedTime(idleSince);
        if (remaining <= TimeSpan.Zero)
            _ = ReleaseIdleSpeechAsync();
        else
        {
            _speechReleaseTimer.Interval = remaining;
            _speechReleaseTimer.Start();
        }
    }

    private async Task ReleaseIdleSpeechAsync()
    {
        if (!CanReleaseIdleSpeech) return;
        _releasingIdleSpeech = true;
        try { await _recognizer.ReleaseAsync(_closing.Token); }
        catch (OperationCanceledException) when (_quitting) { return; }
        catch (Exception exception) { DiagnosticLog.Failure("speech.release", exception); }
        finally { _releasingIdleSpeech = false; }
        if (!_quitting && CurrentDestination == Destination.Speech) RefreshSettingsModelState();
    }

    private async Task PrepareSpeechAtStartupAsync()
    {
        var speech = Settings.Speech;
        if (!speech.PreloadOnLaunch || !SpeechRuntimeFilesPresent() || !_models.IsReady(speech.ModelId, SpeechTask.Dictation))
            return;
        _startupSpeechModelId = speech.ModelId;
        RefreshHome();
        try
        {
            var token = _closing.Token;
            await Task.Run(() => _recognizer.PrepareAsync(speech, token), token);
        }
        catch (OperationCanceledException) when (_quitting) { }
        catch (Exception exception)
        {
            DiagnosticLog.Failure("speech.preload", exception);
            if (!_quitting) Inform(L10n.Get("Desktop.DictationFailedDetail", exception.Message), InfoBarSeverity.Warning);
        }
        finally
        {
            _startupSpeechModelId = null;
            if (!_quitting) RefreshHome();
        }
    }

    private void ApplyTheme()
    {
        var theme = Settings.Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        Layout.RequestedTheme = theme;
        _overlay.SetAppearance(theme, Settings.Material);
        ApplyWindowMaterial();
        ApplyCaptionTheme();
    }

    private void ApplyWindowMaterial()
    {
        var material = Settings.Material switch
        {
            AppMaterial.Mica when MicaController.IsSupported() => AppMaterial.Mica,
            AppMaterial.Acrylic when DesktopAcrylicController.IsSupported() => AppMaterial.Acrylic,
            _ => AppMaterial.Solid
        };
        if (_appliedMaterial == material) return;
        SystemBackdrop = material switch
        {
            AppMaterial.Mica => new MicaBackdrop(),
            AppMaterial.Acrylic => new DesktopAcrylicBackdrop(),
            _ => null
        };
        Layout.Style = material == AppMaterial.Solid ? (Style)Layout.Resources["SolidWindowStyle"] : null;
        _appliedMaterial = material;
    }

    private void ApplyCaptionTheme()
    {
        var titleBar = AppWindow.TitleBar;
        if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
        {
            titleBar.ResetToDefault();
            return;
        }
        var dark = Layout.ActualTheme == ElementTheme.Dark;
        titleBar.ButtonForegroundColor = dark ? Colors.White : Colors.Black;
        titleBar.ButtonInactiveForegroundColor = dark ? Colors.LightGray : Colors.DimGray;
        titleBar.ButtonHoverForegroundColor = titleBar.ButtonPressedForegroundColor = titleBar.ButtonForegroundColor;
        titleBar.ButtonHoverBackgroundColor = ColorHelper.FromArgb(24, dark ? (byte)255 : (byte)0,
            dark ? (byte)255 : (byte)0, dark ? (byte)255 : (byte)0);
        titleBar.ButtonPressedBackgroundColor = ColorHelper.FromArgb(42, dark ? (byte)255 : (byte)0,
            dark ? (byte)255 : (byte)0, dark ? (byte)255 : (byte)0);
    }

    private FrameworkElement BuildAbout()
    {
        var assembly = typeof(MainWindow).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? assembly.GetName().Version?.ToString(3) ?? "";
        var title = EditorText("OpenTypeless");
        title.Style = (Style)Application.Current.Resources["SectionHeadingText"];
        var hero = new StackPanel { Spacing = 6, Children =
        {
            title,
            EditorText(SettingsText("Version", version), secondary: true),
            EditorText(SettingsText("AboutDescription"))
        } };
        var appSummary = new Grid { ColumnSpacing = 18 };
        appSummary.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        appSummary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        appSummary.Children.Add(new FontIcon { Glyph = "\uE720", FontSize = 30, VerticalAlignment = VerticalAlignment.Center });
        appSummary.Children.Add(hero);
        Grid.SetColumn(hero, 1);
        var licensesPath = Path.Combine(PortableResources.DirectoryPath, "Licenses");
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(EditorCard(appSummary));
        if (Directory.Exists(licensesPath))
            content.Children.Add(EditorCard(EditorRow(SettingsText("ThirdPartyLicenses"), SettingsText("LicensesDescription"),
                EditorAction(SettingsText("OpenLicenseFolder"), () => { OpenFolder(licensesPath); return Task.CompletedTask; }))));
        content.Children.Add(EditorCard(EditorRow(SettingsText("Diagnostics"), SettingsText("DiagnosticsDescription"),
            EditorAction(SettingsText("OpenDiagnosticFolder"), () =>
            {
                OpenFolder(DataDirectory);
                return Task.CompletedTask;
            }))));
        content.Children.Add(new HyperlinkButton
        {
            Content = SettingsText("OpenModelReleases"), NavigateUri = new Uri(SpeechModelStore.DownloadUrl),
            Padding = new Thickness(4, 6, 4, 6)
        });
        return EditorPage(content);
    }

    private void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception exception) { Inform(SettingsText("OpenFolderFailed", exception.Message), InfoBarSeverity.Error); }
    }
}
