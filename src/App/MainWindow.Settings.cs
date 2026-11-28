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
    private readonly SpeechSettingsView _speechView = new();
    private CancellationTokenSource? _modelOperation;
    private bool _refreshingSettings;
    private bool _preparingAtStartup;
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
            _speechView.ModelChoice.Items.Add(new ComboBoxItem { Tag = model.Id, Content = model.DisplayName });
        AddOption(_speechView.ProviderChoice, "CPU", "CPU");
        AddOption(_speechView.ProviderChoice, "DML", "DirectML");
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
        _speechView.ReleaseModelChoice.Toggled += async (_, _) =>
        {
            if (_refreshingSettings) return;
            ChangeSetting(Settings with { Speech = Settings.Speech with { ReleaseAfterUse = _speechView.ReleaseModelChoice.IsOn } });
            await ReleaseIdleSpeechAsync();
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

        _speechView.DownloadModel.Click += async (_, _) =>
        {
            var model = SelectedModel;
            await TransferModelAsync(SettingsText("Downloading", model.DisplayName),
                (progress, token) => _models.InstallAsync(model.Id, progress, token));
        };
        _speechView.ImportModel.Click += async (_, _) =>
        {
            var model = SelectedModel;
            await ImportModelAsync(model.DisplayName, (folder, progress, token) =>
                _models.ImportAsync(model.Id, folder, progress, token));
        };
        _speechView.DownloadDependency.Click += async (_, _) =>
        {
            if (SelectedIsQwen)
                await TransferModelAsync(SettingsText("Downloading", "Qwen3-ForcedAligner"), _models.InstallAlignerAsync);
            else
                await TransferModelAsync(SettingsText("Downloading", "CT-Transformer"), _models.InstallPunctuationAsync);
        };
        _speechView.ImportDependency.Click += async (_, _) =>
        {
            if (SelectedIsQwen) await ImportModelAsync("Qwen3-ForcedAligner", _models.ImportAlignerAsync);
            else await ImportModelAsync("CT-Transformer", _models.ImportPunctuationAsync);
        };
        _speechView.OpenModels.Click += (_, _) => OpenFolder(_models.RootPath);
        _speechView.RefreshModels.Click += (_, _) => RefreshModelStatus();
        _speechView.CancelTransfer.Click += (_, _) =>
        {
            _speechView.CancelTransfer.IsEnabled = false;
            _speechView.TransferLabel.Text = SettingsText("Cancelling");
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
            if (_page == "speech")
            {
                RefreshSpeechSettings();
                return;
            }

            _settingsView.ThemeChoice.SelectedIndex = Enum.IsDefined(Settings.Theme) ? (int)Settings.Theme : 0;
            _settingsView.MaterialChoice.SelectedIndex = Enum.IsDefined(Settings.Material) ? (int)Settings.Material : 0;
            SelectOption(_settingsView.InterfaceLanguageChoice, Settings.InterfaceLanguage);
            RefreshInputSettings();
            SelectInputOption(_settingsView.CloseBehaviorChoice, Settings.CloseBehavior);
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
        _speechView.ModelChoice.IsEnabled = _modelOperation is null;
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
        _speechView.GpuChoice.Visibility = model.Engine is "qwen_asr" or "fun_asr_nano"
            ? Visibility.Visible : Visibility.Collapsed;
        _speechView.GpuChoice.IsOn = Settings.Speech.UseGpu;
        _speechView.PreloadModelChoice.IsOn = Settings.Speech.PreloadOnLaunch;
        _speechView.ReleaseModelChoice.IsOn = Settings.Speech.ReleaseAfterUse;
        _speechView.TemperatureOptions.Visibility = SelectedIsQwen ? Visibility.Visible : Visibility.Collapsed;
        _speechView.TemperatureChoice.Value = Settings.Speech.Temperature;
        _speechView.NormalizationChoice.Visibility = model.Engine == "sensevoice" ? Visibility.Visible : Visibility.Collapsed;
        _speechView.NormalizationChoice.IsOn = Settings.Speech.InverseTextNormalization;
        RefreshEngineOptions(model.Engine);
        _speechView.ModelDescription.Text = SelectedIsQwen
            ? SettingsText("QwenDescription")
            : model.Engine switch
            {
                "fun_asr_nano" => SettingsText("FunAsrDescription"),
                "sensevoice" => SettingsText("SenseVoiceDescription"),
                _ => SettingsText("ParaformerDescription")
            };
        _speechView.SourceLink.NavigateUri = new Uri(model.DownloadUrl ?? SpeechModelStore.DownloadUrl);
        _speechView.ManualImportHelp.Visibility = model.CanDownload ? Visibility.Collapsed : Visibility.Visible;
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
        var model = SelectedModel;
        var qwen = SelectedIsQwen;
        var paraformer = SelectedIsParaformer;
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
        var available = CanInstallModel;
        var modelReady = _models.IsReady(model.Id, SpeechTask.Dictation);
        var modelInstalled = _models.IsModelReady(model.Id);
        var fileReady = _models.IsReady(model.Id, SpeechTask.File);
        var componentReady = qwen ? _models.IsAlignerReady() : paraformer && _models.IsPunctuationReady();
        _speechView.ModelPath.Text = Path.GetFullPath(Path.Combine(_models.RootPath, model.DirectoryName));
        _speechView.ModelState.Text = fileReady ? SettingsText("ReadyForBoth") :
            modelReady ? SettingsText("MissingAligner") :
            modelInstalled ? SettingsText("MissingPunctuation") : SettingsText("MissingModel");
        if (_active is not null || _fileCancel is not null)
            _speechView.ModelState.Text += SettingsText("WaitForCurrentTask");
        _speechView.DownloadModel.Visibility = model.CanDownload ? Visibility.Visible : Visibility.Collapsed;
        _speechView.DownloadModel.IsEnabled = available;
        _speechView.DownloadModel.Label = modelInstalled ? SettingsText("DownloadAgain") : SettingsText("DownloadModel");
        _speechView.ImportModel.IsEnabled = available;
        _speechView.ImportModel.Label = modelInstalled ? SettingsText("ReplaceFromFolder") : SettingsText("ImportFolder");
        _speechView.Dependency.Visibility = qwen || paraformer ? Visibility.Visible : Visibility.Collapsed;
        _speechView.DependencyTitle.Text = qwen ? "Qwen3-ForcedAligner" : "CT-Transformer";
        _speechView.DependencyPath.Text = Path.GetFullPath(qwen ? _models.AlignerPath : _models.PunctuationPath);
        _speechView.DependencyState.Text = componentReady
            ? SettingsText("Installed")
            : qwen ? SettingsText("AlignerRequired") : SettingsText("PunctuationRequired");
        _speechView.DownloadDependency.IsEnabled = available;
        _speechView.DownloadDependency.Label = componentReady ? SettingsText("DownloadAgain") : SettingsText("DownloadComponent");
        _speechView.ImportDependency.IsEnabled = available;
        _speechView.ImportDependency.Label = componentReady ? SettingsText("ReplaceFromFolder") : SettingsText("ImportFolder");
        _speechView.Transfer.Visibility = _modelOperation is null ? Visibility.Collapsed : Visibility.Visible;
        _speechView.CancelTransfer.IsEnabled = _modelOperation is { IsCancellationRequested: false };
    }

    private void RefreshModelStatus()
    {
        RefreshSettings();
        RefreshHome();
        RefreshSubtitleActions();
    }

    private async Task ReleaseIdleSpeechAsync()
    {
        if (_quitting || _active is not null || _fileCancel is not null || _modelOperation is not null ||
            !Settings.Speech.ReleaseAfterUse || _recognizer.LastRuntime is null) return;
        try { await _recognizer.ReleaseAsync(_closing.Token); }
        catch (OperationCanceledException) when (_quitting) { return; }
        catch (Exception exception) { DiagnosticLog.Failure("speech.release", exception); }
        if (!_quitting && _page == "speech") RefreshSettingsModelState();
    }

    private async Task PrepareSpeechAtStartupAsync()
    {
        var speech = Settings.Speech;
        if (!speech.PreloadOnLaunch || !SpeechRuntimeFilesPresent() || !_models.IsReady(speech.ModelId, SpeechTask.Dictation))
            return;
        _preparingAtStartup = true;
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
            _preparingAtStartup = false;
            if (!_quitting) RefreshHome();
        }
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
        _speechView.TransferLabel.Text = message;
        _speechView.TransferProgress.Value = 0;
        _speechView.TransferProgress.IsIndeterminate = true;
        RefreshSettings();
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_page == "speech" && _modelOperation == operation)
                _speechView.Transfer.StartBringIntoView();
        });
        RefreshHome();
        RefreshSubtitleActions();
        try
        {
            var progress = new Progress<double>(value =>
            {
                if (_modelOperation != operation) return;
                _speechView.TransferProgress.IsIndeterminate = value <= 0;
                _speechView.TransferProgress.Value = Math.Clamp(value, 0, 1);
            });
            await _recognizer.ReleaseAsync(operation.Token);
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
        var licenseTitle = EditorText(SettingsText("ThirdPartyLicenses"));
        licenseTitle.Style = (Style)Application.Current.Resources["SectionHeadingText"];
        var licenses = new StackPanel { Spacing = 10, Children =
        {
            licenseTitle,
            EditorText(SettingsText("LicensesDescription"), secondary: true),
            new HyperlinkButton { Content = SettingsText("OpenModelReleases"), NavigateUri = new Uri(SpeechModelStore.DownloadUrl), Padding = new Thickness(0, 5, 0, 5) }
        } };
        if (Directory.Exists(licensesPath))
            licenses.Children.Add(EditorAction(SettingsText("OpenLicenseFolder"), () => { OpenFolder(licensesPath); return Task.CompletedTask; }));
        var diagnosticsTitle = EditorText(SettingsText("Diagnostics"));
        diagnosticsTitle.Style = (Style)Application.Current.Resources["SectionHeadingText"];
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
