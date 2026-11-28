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
    private static readonly (string Value, string Label)[] QwenLanguages =
    [
        ("arabic", "阿拉伯语"), ("german", "德语"), ("french", "法语"), ("spanish", "西班牙语"),
        ("portuguese", "葡萄牙语"), ("indonesian", "印度尼西亚语"), ("italian", "意大利语"), ("russian", "俄语"),
        ("thai", "泰语"), ("vietnamese", "越南语"), ("turkish", "土耳其语"), ("hindi", "印地语"),
        ("malay", "马来语"), ("dutch", "荷兰语"), ("swedish", "瑞典语"), ("danish", "丹麦语"),
        ("finnish", "芬兰语"), ("polish", "波兰语"), ("czech", "捷克语"), ("filipino", "菲律宾语"),
        ("persian", "波斯语"), ("greek", "希腊语"), ("romanian", "罗马尼亚语"),
        ("hungarian", "匈牙利语"), ("macedonian", "马其顿语")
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
            await TransferModelAsync($"正在下载 {model.DisplayName}",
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
                await TransferModelAsync("正在下载 Qwen3-ForcedAligner", _models.InstallAlignerAsync);
            else
                await TransferModelAsync("正在下载 CT-Transformer", _models.InstallPunctuationAsync);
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
            _settingsView.TransferLabel.Text = "正在取消";
            _modelOperation?.Cancel();
        };
    }

    private void ChangeSetting(AppSettings next)
    {
        if (_refreshingSettings || _quitting || next == Settings) return;
        try { SaveSettings(next); }
        catch (Exception exception) { Inform($"无法保存设置。{exception.Message}", InfoBarSeverity.Error); }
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
            _settingsView.HoldThresholdChoice.Value = Settings.HoldThresholdMilliseconds;
            _settingsView.MaterialState.Text = "当前环境使用纯色背景";
            _settingsView.MaterialState.Visibility = Settings.Material != AppMaterial.Solid && _appliedMaterial == AppMaterial.Solid
                ? Visibility.Visible : Visibility.Collapsed;
            SelectOption(_settingsView.ModelChoice, model.Id);
            _settingsView.ModelChoice.IsEnabled = _modelOperation is null;
            if (_languageEngine != model.Engine)
            {
                var languages = _settingsView.LanguageChoice;
                languages.Items.Clear();
                if (SelectedIsParaformer) AddOption(languages, "auto", "中文");
                else
                {
                    AddOption(languages, "auto", "自动识别");
                    AddOption(languages, "chinese", "中文");
                    AddOption(languages, "english", "英语");
                    AddOption(languages, "japanese", "日语");
                    if (model.Engine != "fun_asr_nano")
                    {
                        AddOption(languages, "cantonese", "粤语");
                        AddOption(languages, "korean", "韩语");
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
                ? "多语言识别。文件字幕使用 Qwen3-ForcedAligner 生成时间戳"
                : model.Engine switch
                {
                    "fun_asr_nano" => "多语言识别，采用 ONNX 编码器与 GGUF 解码器",
                    "sensevoice" => "多语言识别，支持指定识别语言",
                    _ => "采用 CPU 推理，使用 CT-Transformer 生成标点"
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
            var fallback = _recognizer.LastUsedAccelerationFallback ? " · 已回退到可用后端" : "";
            _settingsView.RuntimeStatus.Text = $"上次实际推理 · {runtime}{fallback}";
        }
        var available = CanInstallModel;
        var modelReady = _models.IsReady(model.Id, SpeechTask.Dictation);
        var modelInstalled = _models.IsModelReady(model.Id);
        var fileReady = _models.IsReady(model.Id, SpeechTask.File);
        var componentReady = qwen ? _models.IsAlignerReady() : paraformer && _models.IsPunctuationReady();
        _settingsView.ModelPath.Text = Path.Combine(_models.RootPath, model.DirectoryName);
        _settingsView.ModelState.Text = fileReady ? "听写与文件字幕已就绪" :
            modelReady ? "听写已就绪 · 文件字幕缺少时间对齐组件" :
            modelInstalled ? "缺少标点组件" : "缺少模型文件";
        if (_active is not null || _fileCancel is not null)
            _settingsView.ModelState.Text += " · 当前任务结束后可安装模型";
        _settingsView.DownloadModel.Visibility = model.CanDownload ? Visibility.Visible : Visibility.Collapsed;
        _settingsView.DownloadModel.IsEnabled = available;
        _settingsView.DownloadModel.Label = modelInstalled ? "重新下载" : "下载模型";
        _settingsView.ImportModel.IsEnabled = available;
        _settingsView.ImportModel.Label = modelInstalled ? "从文件夹替换" : "导入文件夹";
        _settingsView.Dependency.Visibility = qwen || paraformer ? Visibility.Visible : Visibility.Collapsed;
        _settingsView.DependencyTitle.Text = qwen ? "Qwen3-ForcedAligner" : "CT-Transformer";
        _settingsView.DependencyPath.Text = qwen ? _models.AlignerPath : _models.PunctuationPath;
        _settingsView.DependencyState.Text = componentReady
            ? "已安装"
            : qwen ? "文件字幕需要安装此组件" : "Paraformer 需要安装此标点组件";
        _settingsView.DownloadDependency.IsEnabled = available;
        _settingsView.DownloadDependency.Content = componentReady ? "重新下载" : "下载组件";
        _settingsView.ImportDependency.IsEnabled = available;
        _settingsView.ImportDependency.Content = componentReady ? "从文件夹替换" : "导入组件";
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
                await TransferModelAsync($"正在导入 {name}", (progress, token) => import(folder, progress, token));
        }
        catch (Exception exception) { Inform($"无法导入模型文件。{exception.Message}", InfoBarSeverity.Error); }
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
            if (!_quitting) Inform("模型文件已安装", InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            if (!_quitting) Inform("已取消安装");
        }
        catch (Exception exception)
        {
            if (!_quitting) Inform($"无法安装模型文件。{exception.Message}", InfoBarSeverity.Error);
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
            EditorText($"版本 {version}", secondary: true),
            EditorText("在此设备上识别语音，用快捷键听写，或将文件转写为 SRT 字幕")
        } };
        var appSummary = new Grid { ColumnSpacing = 18 };
        appSummary.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        appSummary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        appSummary.Children.Add(new FontIcon { Glyph = "\uE720", FontSize = 30, VerticalAlignment = VerticalAlignment.Center });
        appSummary.Children.Add(hero);
        Grid.SetColumn(hero, 1);
        var licensesPath = Path.Combine(PortableResources.DirectoryPath, "Licenses");
        var licenseTitle = EditorText("第三方许可证");
        licenseTitle.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var licenses = new StackPanel { Spacing = 10, Children =
        {
            licenseTitle,
            EditorText("发行包随附语音组件、FFmpeg 和其他依赖的许可证。模型权重的使用条款由模型发布方提供", secondary: true),
            new HyperlinkButton { Content = "查看模型发布页", NavigateUri = new Uri(SpeechModelStore.DownloadUrl), Padding = new Thickness(0, 5, 0, 5) }
        } };
        if (Directory.Exists(licensesPath))
            licenses.Children.Add(EditorAction("打开许可证目录", () => { OpenFolder(licensesPath); return Task.CompletedTask; }));
        var diagnosticsTitle = EditorText("诊断");
        diagnosticsTitle.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var diagnostics = new StackPanel { Spacing = 10, Children =
        {
            diagnosticsTitle,
            EditorText("诊断日志记录操作结果和系统错误代码", secondary: true),
            EditorAction("打开诊断日志目录", () =>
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
        catch (Exception exception) { Inform($"无法打开目录。{exception.Message}", InfoBarSeverity.Error); }
    }
}
