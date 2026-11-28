using System.Diagnostics;
using System.Reflection;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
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
    private CancellationTokenSource? _modelOperation;
    private bool _refreshingSettings;
    private AppMaterial? _appliedMaterial;

    private SpeechModelDefinition SelectedModel =>
        SpeechModelStore.Models.FirstOrDefault(model => model.Id == Settings.Speech.ModelId) ?? SpeechModelStore.Models[0];

    private bool SelectedIsQwen => SelectedModel.Engine == "qwen_asr";
    private bool SelectedIsParaformer => SelectedModel.Engine == "paraformer";
    private bool CanInstallModel => !_quitting && _modelOperation is null && _active is null && _fileCancel is null;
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
            _settingsView.ModelChoice.Items.Add(new ComboBoxItem { Tag = model.Id, Content = model.DisplayName });
        AddOption(_settingsView.ProviderChoice, "CPU", "CPU");
        AddOption(_settingsView.ProviderChoice, "DML", "DirectML");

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
        _settingsView.ModelChoice.SelectionChanged += (_, _) =>
        {
            if (_settingsView.ModelChoice.SelectedItem is ComboBoxItem { Tag: string id } && id != Settings.Speech.ModelId)
                ChangeSetting(Settings with { Speech = Settings.Speech with { ModelId = id, Language = "auto" } });
        };
        _settingsView.LanguageChoice.SelectionChanged += (_, _) =>
        {
            if (_settingsView.LanguageChoice.SelectedItem is ComboBoxItem { Tag: string language })
                ChangeSetting(Settings with { Speech = Settings.Speech with { Language = language } });
        };
        _settingsView.ProviderChoice.SelectionChanged += (_, _) =>
        {
            if (_settingsView.ProviderChoice.SelectedItem is ComboBoxItem { Tag: string provider })
                ChangeSetting(Settings with { Speech = Settings.Speech with { OnnxProvider = provider } });
        };
        _settingsView.GpuChoice.Toggled += (_, _) =>
            ChangeSetting(Settings with { Speech = Settings.Speech with { UseGpu = _settingsView.GpuChoice.IsOn } });
        _settingsView.TemperatureChoice.ValueChanged += (_, args) =>
        {
            if (double.IsFinite(args.NewValue))
                ChangeSetting(Settings with { Speech = Settings.Speech with { Temperature = args.NewValue } });
        };
        _settingsView.TemperatureChoice.LostFocus += (_, _) =>
        {
            if (double.IsNaN(_settingsView.TemperatureChoice.Value))
                _settingsView.TemperatureChoice.Value = Settings.Speech.Temperature;
        };
        _settingsView.NormalizationChoice.Toggled += (_, _) =>
            ChangeSetting(Settings with { Speech = Settings.Speech with { InverseTextNormalization = _settingsView.NormalizationChoice.IsOn } });

        _settingsView.DownloadModel.Click += async (_, _) =>
        {
            var model = SelectedModel;
            await TransferModelAsync(SettingsText("Downloading", model.DisplayName),
                (progress, token) => _models.InstallAsync(model.Id, progress, token));
        };
        _settingsView.ImportModel.Click += async (_, _) =>
        {
            var model = SelectedModel;
            await ImportModelAsync(model.DisplayName, (folder, progress, token) =>
                _models.ImportAsync(model.Id, folder, progress, token));
        };
        _settingsView.DownloadDependency.Click += async (_, _) =>
        {
            if (SelectedIsQwen)
                await TransferModelAsync(SettingsText("Downloading", "Qwen3-ForcedAligner"), _models.InstallAlignerAsync);
            else
                await TransferModelAsync(SettingsText("Downloading", "CT-Transformer"), _models.InstallPunctuationAsync);
        };
        _settingsView.ImportDependency.Click += async (_, _) =>
        {
            if (SelectedIsQwen) await ImportModelAsync("Qwen3-ForcedAligner", _models.ImportAlignerAsync);
            else await ImportModelAsync("CT-Transformer", _models.ImportPunctuationAsync);
        };
        _settingsView.OpenModels.Click += (_, _) => OpenFolder(_models.RootPath);
        _settingsView.RefreshModels.Click += (_, _) => RefreshModelStatus();
        _settingsView.CancelTransfer.Click += (_, _) =>
        {
            _settingsView.CancelTransfer.IsEnabled = false;
            _settingsView.TransferLabel.Text = SettingsText("Cancelling");
            _modelOperation?.Cancel();
        };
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
            var model = SelectedModel;
            _settingsView.ThemeChoice.SelectedIndex = Enum.IsDefined(Settings.Theme) ? (int)Settings.Theme : 0;
            _settingsView.MaterialChoice.SelectedIndex = Enum.IsDefined(Settings.Material) ? (int)Settings.Material : 0;
            SelectOption(_settingsView.InterfaceLanguageChoice, Settings.InterfaceLanguage);
            _settingsView.HoldThresholdChoice.Value = Settings.HoldThresholdMilliseconds;
            _settingsView.MaterialState.Text = SettingsText("SolidFallback");
            _settingsView.MaterialState.Visibility = Settings.Material != AppMaterial.Solid && _appliedMaterial == AppMaterial.Solid
                ? Visibility.Visible : Visibility.Collapsed;
            SelectOption(_settingsView.ModelChoice, model.Id);
            _settingsView.ModelChoice.IsEnabled = _modelOperation is null;
            if (_languageEngine != model.Engine)
            {
                var languages = _settingsView.LanguageChoice;
                languages.Items.Clear();
                if (SelectedIsParaformer) AddOption(languages, "auto", SettingsText("LanguageChinese"));
                else
                {
                    AddOption(languages, "auto", SettingsText("RecognitionAuto"));
                    AddOption(languages, "chinese", SettingsText("LanguageChinese"));
                    AddOption(languages, "english", SettingsText("LanguageEnglish"));
                    AddOption(languages, "japanese", SettingsText("LanguageJapanese"));
                    if (model.Engine != "fun_asr_nano")
                    {
                        AddOption(languages, "cantonese", SettingsText("LanguageCantonese"));
                        AddOption(languages, "korean", SettingsText("LanguageKorean"));
                    }
                    if (SelectedIsQwen)
                        foreach (var (value, label) in QwenLanguages) AddOption(languages, value, label);
                }
                _languageEngine = model.Engine;
            }
            SelectOption(_settingsView.LanguageChoice, Settings.Speech.Language);
            _settingsView.LanguageChoice.IsEnabled = _settingsView.LanguageChoice.Items.Count > 1;
            SelectOption(_settingsView.ProviderChoice, SelectedIsParaformer ? "CPU" : Settings.Speech.OnnxProvider);
            _settingsView.ProviderChoice.IsEnabled = !SelectedIsParaformer;
            _settingsView.GpuChoice.Visibility = model.Engine is "qwen_asr" or "fun_asr_nano"
                ? Visibility.Visible : Visibility.Collapsed;
            _settingsView.GpuChoice.IsOn = Settings.Speech.UseGpu;
            _settingsView.RecognitionOptions.Visibility = model.Engine is "qwen_asr" or "sensevoice"
                ? Visibility.Visible : Visibility.Collapsed;
            _settingsView.TemperatureOptions.Visibility = SelectedIsQwen ? Visibility.Visible : Visibility.Collapsed;
            _settingsView.TemperatureChoice.Value = Settings.Speech.Temperature;
            _settingsView.NormalizationChoice.Visibility = model.Engine == "sensevoice" ? Visibility.Visible : Visibility.Collapsed;
            _settingsView.NormalizationChoice.IsOn = Settings.Speech.InverseTextNormalization;
            _settingsView.ModelDescription.Text = SelectedIsQwen
                ? SettingsText("QwenDescription")
                : model.Engine switch
                {
                    "fun_asr_nano" => SettingsText("FunAsrDescription"),
                    "sensevoice" => SettingsText("SenseVoiceDescription"),
                    _ => SettingsText("ParaformerDescription")
                };
            _settingsView.SourceLink.NavigateUri = new Uri(model.DownloadUrl ?? SpeechModelStore.DownloadUrl);
            _settingsView.ManualImportHelp.Visibility = model.CanDownload ? Visibility.Collapsed : Visibility.Visible;
            RefreshSettingsModelState();
        }
        finally { _refreshingSettings = false; }
    }

    private void RefreshSettingsModelState()
    {
        var model = SelectedModel;
        var qwen = SelectedIsQwen;
        var paraformer = SelectedIsParaformer;
        var runtime = _recognizer.RuntimeName;
        _settingsView.RuntimeStatus.Visibility = string.IsNullOrWhiteSpace(runtime) ? Visibility.Collapsed : Visibility.Visible;
        if (!string.IsNullOrWhiteSpace(runtime))
        {
            runtime = runtime.Replace("qwen_asr", "Qwen3-ASR", StringComparison.Ordinal)
                .Replace("fun_asr_nano", "Fun-ASR-Nano", StringComparison.Ordinal)
                .Replace("sensevoice", "SenseVoice-Small", StringComparison.Ordinal)
                .Replace("paraformer", "Paraformer", StringComparison.Ordinal);
            var fallback = _recognizer.LastUsedAccelerationFallback ? SettingsText("RuntimeFallback") : "";
            _settingsView.RuntimeStatus.Text = SettingsText("LastRuntime", runtime, fallback);
        }
        var available = CanInstallModel;
        var modelReady = _models.IsReady(model.Id, SpeechTask.Dictation);
        var modelInstalled = _models.IsModelReady(model.Id);
        var fileReady = _models.IsReady(model.Id, SpeechTask.File);
        var componentReady = qwen ? _models.IsAlignerReady() : paraformer && _models.IsPunctuationReady();
        _settingsView.ModelPath.Text = Path.Combine(_models.RootPath, model.DirectoryName);
        _settingsView.ModelState.Text = fileReady ? SettingsText("ReadyForBoth") :
            modelReady ? SettingsText("MissingAligner") :
            modelInstalled ? SettingsText("MissingPunctuation") : SettingsText("MissingModel");
        if (_active is not null || _fileCancel is not null)
            _settingsView.ModelState.Text += SettingsText("WaitForCurrentTask");
        _settingsView.DownloadModel.Visibility = model.CanDownload ? Visibility.Visible : Visibility.Collapsed;
        _settingsView.DownloadModel.IsEnabled = available;
        _settingsView.DownloadModel.Label = modelInstalled ? SettingsText("DownloadAgain") : SettingsText("DownloadModel");
        _settingsView.ImportModel.IsEnabled = available;
        _settingsView.ImportModel.Label = modelInstalled ? SettingsText("ReplaceFromFolder") : SettingsText("ImportFolder");
        _settingsView.Dependency.Visibility = qwen || paraformer ? Visibility.Visible : Visibility.Collapsed;
        _settingsView.DependencyTitle.Text = qwen ? "Qwen3-ForcedAligner" : "CT-Transformer";
        _settingsView.DependencyPath.Text = qwen ? _models.AlignerPath : _models.PunctuationPath;
        _settingsView.DependencyState.Text = componentReady
            ? SettingsText("Installed")
            : qwen ? SettingsText("AlignerRequired") : SettingsText("PunctuationRequired");
        _settingsView.DownloadDependency.IsEnabled = available;
        _settingsView.DownloadDependency.Content = componentReady ? SettingsText("DownloadAgain") : SettingsText("DownloadComponent");
        _settingsView.ImportDependency.IsEnabled = available;
        _settingsView.ImportDependency.Content = componentReady ? SettingsText("ReplaceFromFolder") : SettingsText("ImportComponent");
        _settingsView.Transfer.Visibility = _modelOperation is null ? Visibility.Collapsed : Visibility.Visible;
        _settingsView.CancelTransfer.IsEnabled = _modelOperation is { IsCancellationRequested: false };
    }

    private void RefreshModelStatus()
    {
        RefreshSettings();
        RefreshHome();
        RefreshSubtitleActions();
    }

    private async Task ImportModelAsync(string name, Func<string, IProgress<double>, CancellationToken, Task> import)
    {
        if (!CanInstallModel) return;
        try
        {
            var folder = NativeDialogs.OpenFolder(_hwnd);
            if (folder is not null)
                await TransferModelAsync(SettingsText("Importing", name), (progress, token) => import(folder, progress, token));
        }
        catch (Exception exception) { Inform(SettingsText("ImportFailed", exception.Message), InfoBarSeverity.Error); }
    }

    private async Task TransferModelAsync(string message, Func<IProgress<double>, CancellationToken, Task> transfer)
    {
        if (!CanInstallModel) return;
        using var operation = _modelOperation = new();
        _settingsView.TransferLabel.Text = message;
        _settingsView.TransferProgress.Value = 0;
        _settingsView.TransferProgress.IsIndeterminate = true;
        RefreshSettings();
        RefreshHome();
        RefreshSubtitleActions();
        try
        {
            var progress = new Progress<double>(value =>
            {
                if (_modelOperation != operation) return;
                _settingsView.TransferProgress.IsIndeterminate = value <= 0;
                _settingsView.TransferProgress.Value = Math.Clamp(value, 0, 1);
            });
            await transfer(progress, operation.Token);
            if (!_quitting) Inform(SettingsText("ModelInstalled"), InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            if (!_quitting) Inform(SettingsText("InstallationCancelled"));
        }
        catch (Exception exception)
        {
            if (!_quitting) Inform(SettingsText("InstallationFailed", exception.Message), InfoBarSeverity.Error);
        }
        finally
        {
            _modelOperation = null;
            if (!_quitting) RefreshModelStatus();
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
        _overlay.SetTheme(theme, Settings.Material != AppMaterial.Solid);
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
        title.Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"];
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
        var licenseTitle = EditorText(SettingsText("ThirdPartyLicenses"));
        licenseTitle.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var licenses = new StackPanel { Spacing = 10, Children =
        {
            licenseTitle,
            EditorText(SettingsText("LicensesDescription"), secondary: true),
            new HyperlinkButton { Content = SettingsText("OpenModelReleases"), NavigateUri = new Uri(SpeechModelStore.DownloadUrl), Padding = new Thickness(0, 5, 0, 5) }
        } };
        if (Directory.Exists(licensesPath))
            licenses.Children.Add(EditorAction(SettingsText("OpenLicenseFolder"), () => { OpenFolder(licensesPath); return Task.CompletedTask; }));
        var diagnosticsTitle = EditorText(SettingsText("Diagnostics"));
        diagnosticsTitle.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var diagnostics = new StackPanel { Spacing = 10, Children =
        {
            diagnosticsTitle,
            EditorText(SettingsText("DiagnosticsDescription"), secondary: true),
            EditorAction(SettingsText("OpenDiagnosticFolder"), () =>
            {
                OpenFolder(Path.Combine(PortableResources.DirectoryPath, "Config"));
                return Task.CompletedTask;
            })
        } };
        return EditorPage(new StackPanel { Spacing = 12, Padding = new Thickness(1, 0, 8, 16),
            Children = { EditorCard(appSummary), EditorCard(licenses), EditorCard(diagnostics) } });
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
