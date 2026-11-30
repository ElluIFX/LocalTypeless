using System.Net.Http;
using LocalTypeless.Core;
using LocalTypeless.Speech;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace LocalTypeless;

internal sealed class OnboardingDialog : ContentDialog
{
    private const double PreferredWidth = 660;
    private const double PreferredHeight = 590;
    private const double WindowInset = 12;

    private readonly SpeechModelStore _models;
    private readonly ProviderClient _providerClient;
    private readonly DpapiCredentialStore _credentials;
    private readonly Func<AppSettings> _getSettings;
    private readonly Action<AppSettings> _applySettings;
    private readonly Grid _root = new() { Padding = new Thickness(24), RowSpacing = 12 };
    private readonly Border _stepHost = new() { RenderTransform = new TranslateTransform() };
    private readonly Border[] _dots = new Border[3];
    private readonly TextBlock _stepCaption = new() { Style = (Style)Application.Current.Resources["SettingsDescriptionText"] };

    private int _step;
    private bool _polishEnabled;
    private string? _configuredProviderName;
    private CancellationTokenSource? _downloadCts;
    private CancellationTokenSource? _testCts;

    // Step 1 controls
    private ComboBox? _modelCombo;
    private Border? _modelReadyBadge;
    private ProgressBar? _downloadProgress;
    private TextBlock? _downloadStatus;
    private Button? _downloadButton;
    private Button? _cancelDownloadButton;
    private Button? _step1NextButton;
    private InfoBar? _step1Notice;

    // Step 2 controls
    private TextBox? _providerName;
    private ComboBox? _providerProtocol;
    private TextBox? _providerUrl;
    private TextBox? _providerModel;
    private PasswordBox? _providerKey;
    private InfoBar? _step2Notice;
    private Button? _testAndEnableButton;
    private Button? _skipLlmButton;
    private Button? _backToStep1Button;

    internal OnboardingDialog(
        SpeechModelStore models,
        ProviderClient providerClient,
        DpapiCredentialStore credentials,
        Func<AppSettings> getSettings,
        Action<AppSettings> applySettings)
    {
        _models = models;
        _providerClient = providerClient;
        _credentials = credentials;
        _getSettings = getSettings;
        _applySettings = applySettings;
        AutomationProperties.SetName(this, L10n.Get("Settings.OnboardingWelcomeTitle"));
        Resources["ContentDialogMinWidth"] = 0d;
        Resources["ContentDialogMinHeight"] = 0d;
        Resources["ContentDialogMaxWidth"] = PreferredWidth;
        Resources["ContentDialogMaxHeight"] = PreferredHeight;
        Resources["ContentDialogPadding"] = new Thickness(0);
        BuildLayout();
        Content = _root;

        Opened += (_, _) =>
        {
            if (XamlRoot is not { } host) return;
            UpdateSize(host);
            host.Changed += OnHostChanged;
            Closed += (_, _) => host.Changed -= OnHostChanged;
        };

        Closing += (_, _) =>
        {
            _downloadCts?.Cancel();
            _testCts?.Cancel();
        };

        ShowStep(0, forward: true, animate: false);
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (XamlRoot is { } host) UpdateSize(host);
    }

    private void OnHostChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateSize(sender);

    private void UpdateSize(XamlRoot host)
    {
        var size = host.Size;
        var border = BorderThickness;
        _root.Width = Math.Max(0, Math.Min(PreferredWidth, size.Width - 2 * WindowInset) - border.Left - border.Right);
        _root.Height = Math.Max(0, Math.Min(PreferredHeight, size.Height - 2 * WindowInset) - border.Top - border.Bottom);
    }

    private void BuildLayout()
    {
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var dotsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        for (int i = 0; i < _dots.Length; i++)
        {
            _dots[i] = new Border
            {
                Height = 6,
                Width = 18,
                CornerRadius = new CornerRadius(3),
                Background = (Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"]
            };
            dotsPanel.Children.Add(_dots[i]);
        }
        _stepCaption.VerticalAlignment = VerticalAlignment.Center;
        _stepCaption.Margin = new Thickness(12, 0, 0, 0);
        var headerRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { dotsPanel, _stepCaption }
        };
        Grid.SetRow(_stepHost, 1);

        _root.Children.Add(headerRow);
        _root.Children.Add(_stepHost);
    }

    private void UpdateStepIndicators()
    {
        var activeBrush = (Brush)Application.Current.Resources["SignalBrush"];
        var inactiveBrush = (Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"];
        for (int i = 0; i < _dots.Length; i++)
        {
            _dots[i].Width = i == _step ? 28 : 12;
            _dots[i].Background = i <= _step ? activeBrush : inactiveBrush;
            _dots[i].Opacity = i == _step ? 1.0 : i < _step ? 0.55 : 0.35;
        }
        _stepCaption.Text = L10n.Get("Settings.OnboardingStepCounter", _step + 1, _dots.Length);
    }

    private void ShowStep(int targetStep, bool forward, bool animate = true)
    {
        _step = targetStep;
        UpdateStepIndicators();
        var step = targetStep switch
        {
            0 => BuildModelStep(),
            1 => BuildLlmStep(),
            _ => BuildDoneStep()
        };
        if (animate)
        {
            step.Loaded += (_, _) =>
            {
                if (FocusManager.FindFirstFocusableElement(step) is Control first)
                    first.Focus(FocusState.Programmatic);
            };
        }
        _stepHost.Child = step;

        if (!animate) return;

        var transform = (TranslateTransform)_stepHost.RenderTransform;
        transform.X = forward ? 28 : -28;
        _stepHost.Opacity = 0;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var slide = new DoubleAnimation
        {
            From = forward ? 28 : -28,
            To = 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(240)),
            EasingFunction = ease
        };
        Storyboard.SetTarget(slide, transform);
        Storyboard.SetTargetProperty(slide, "X");

        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = new Duration(TimeSpan.FromMilliseconds(220)),
            EasingFunction = ease
        };
        Storyboard.SetTarget(fade, _stepHost);
        Storyboard.SetTargetProperty(fade, "Opacity");

        var storyboard = new Storyboard();
        storyboard.Children.Add(slide);
        storyboard.Children.Add(fade);
        storyboard.Begin();
    }

    private Grid BuildModelStep()
    {
        var downloadable = SpeechModelStore.Models.Where(m => m.CanDownload).ToArray();
        var currentModelId = _getSettings().Speech.ModelId;
        var selectedModel = downloadable.FirstOrDefault(m => m.Id == currentModelId) ?? downloadable[0];

        var title = new TextBlock
        {
            Text = L10n.Get("Settings.OnboardingWelcomeTitle"),
            Style = (Style)Application.Current.Resources["SectionHeadingText"],
            FontSize = 24
        };
        var subtitle = new TextBlock
        {
            Text = L10n.Get("Settings.OnboardingModelSubtitle"),
            Style = (Style)Application.Current.Resources["PageSubtitleText"]
        };

        _step1Notice = new InfoBar { IsClosable = true, IsOpen = false };

        _modelCombo = new ComboBox
        {
            Header = L10n.Get("Settings.OnboardingSelectModel"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        foreach (var model in downloadable)
            _modelCombo.Items.Add(new ComboBoxItem { Tag = model.Id, Content = model.DisplayName });
        _modelCombo.SelectedIndex = Array.FindIndex(downloadable, m => m.Id == selectedModel.Id);

        var modelDescription = SettingsPageRegistry.Description();
        modelDescription.Text = GetModelDescription(selectedModel.Id);

        _modelReadyBadge = new Border
        {
            Style = (Style)Application.Current.Resources["BadgeSuccessBorder"],
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new FontIcon { Glyph = "\uE73E", Style = (Style)Application.Current.Resources["BadgeSuccessIcon"] },
                    new TextBlock { Text = L10n.Get("Settings.OnboardingModelReady"), Style = (Style)Application.Current.Resources["BadgeSuccessText"] }
                }
            }
        };

        _downloadProgress = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Visibility = Visibility.Collapsed
        };
        _downloadStatus = new TextBlock
        {
            Style = (Style)Application.Current.Resources["SettingsDescriptionText"],
            Visibility = Visibility.Collapsed
        };

        _downloadButton = new Button
        {
            Content = L10n.Get("Settings.OnboardingDownloadModel"),
            Style = (Style)Application.Current.Resources["AccentButtonStyle"]
        };
        _cancelDownloadButton = new Button
        {
            Content = L10n.Get("Settings.Cancel"),
            Visibility = Visibility.Collapsed
        };

        _downloadButton.Click += async (_, _) => await DownloadSelectedModelAsync();
        _cancelDownloadButton.Click += (_, _) => _downloadCts?.Cancel();
        _modelCombo.SelectionChanged += (_, _) =>
        {
            if (_modelCombo.SelectedItem is not ComboBoxItem { Tag: string id }) return;
            modelDescription.Text = GetModelDescription(id);
            var current = _getSettings();
            if (current.Speech.ModelId != id)
                _applySettings(current with { Speech = current.Speech with { ModelId = id } });
            RefreshModelStepState();
        };

        var actionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { _downloadButton, _cancelDownloadButton }
        };

        var card = new Border
        {
            Style = (Style)Application.Current.Resources["PanelCard"],
            Child = new StackPanel
            {
                Spacing = 12,
                Children = { _modelCombo, modelDescription, _modelReadyBadge, _downloadProgress, _downloadStatus, actionRow }
            }
        };

        var skipBtn = new Button { Content = L10n.Get("Settings.OnboardingSkipForNow") };
        skipBtn.Click += (_, _) =>
        {
            _downloadCts?.Cancel();
            ShowStep(1, forward: true);
        };

        _step1NextButton = new Button
        {
            Content = L10n.Get("Settings.OnboardingNext"),
            Style = (Style)Application.Current.Resources["AccentButtonStyle"]
        };
        _step1NextButton.Click += (_, _) => ShowStep(1, forward: true);

        var footer = BuildFooter(skipBtn, _step1NextButton);
        RefreshModelStepState();

        return BuildStepLayout(
            new StackPanel { Spacing = 14, Children = { title, subtitle, _step1Notice, card } },
            footer);
    }

    private static string GetModelDescription(string modelId) => modelId switch
    {
        LocalSpeechSettings.DefaultModelId => L10n.Get("Settings.OnboardingModelQwenQ5Description"),
        "qwen3-asr-1.7b-q4-k" => L10n.Get("Settings.OnboardingModelQwenQ4Description"),
        "fun-asr-nano" => L10n.Get("Settings.OnboardingModelFunAsrDescription"),
        "sensevoice-small" => L10n.Get("Settings.OnboardingModelSenseVoiceDescription"),
        "paraformer" => L10n.Get("Settings.OnboardingModelParaformerDescription"),
        _ => string.Empty
    };

    private void RefreshModelStepState()
    {
        if (_modelCombo?.SelectedItem is not ComboBoxItem { Tag: string modelId }) return;
        var ready = _models.IsReady(modelId, SpeechTask.Dictation);
        var busy = _downloadCts is not null;

        if (_modelReadyBadge is not null) _modelReadyBadge.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        if (_downloadButton is not null)
        {
            _downloadButton.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
            _downloadButton.IsEnabled = !busy;
        }
        if (_cancelDownloadButton is not null) _cancelDownloadButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (_modelCombo is not null) _modelCombo.IsEnabled = !busy;
        if (_step1NextButton is not null) _step1NextButton.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task DownloadSelectedModelAsync()
    {
        if (_downloadCts is not null || _modelCombo?.SelectedItem is not ComboBoxItem { Tag: string modelId }) return;
        var cts = new CancellationTokenSource();
        _downloadCts = cts;
        if (_step1Notice is not null) _step1Notice.IsOpen = false;
        if (_downloadProgress is not null)
        {
            _downloadProgress.Value = 0;
            _downloadProgress.Visibility = Visibility.Visible;
        }
        if (_downloadStatus is not null)
        {
            _downloadStatus.Text = L10n.Get("Settings.OnboardingDownloading", 0);
            _downloadStatus.Visibility = Visibility.Visible;
        }
        RefreshModelStepState();

        IProgress<double> ProgressFor(double offset, double scale) => new Progress<double>(ratio =>
        {
            var pct = Math.Clamp((int)Math.Round((offset + ratio * scale) * 100), 0, 100);
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_downloadCts != cts || cts.IsCancellationRequested) return;
                if (_downloadProgress is not null) _downloadProgress.Value = pct;
                if (_downloadStatus is not null) _downloadStatus.Text = L10n.Get("Settings.OnboardingDownloading", pct);
            });
        });

        try
        {
            var modelMissing = !_models.IsModelReady(modelId);
            var punctuationMissing = modelId == "paraformer" && !_models.IsPunctuationReady();
            if (modelMissing)
            {
                var progress = ProgressFor(0, punctuationMissing ? 0.5 : 1);
                await Task.Run(() => _models.InstallAsync(modelId, progress, cts.Token), cts.Token);
            }
            if (punctuationMissing)
            {
                var progress = modelMissing ? ProgressFor(0.5, 0.5) : ProgressFor(0, 1);
                await Task.Run(() => _models.InstallPunctuationAsync(progress, cts.Token), cts.Token);
            }
            if (_downloadProgress is not null) _downloadProgress.Visibility = Visibility.Collapsed;
            if (_downloadStatus is not null) _downloadStatus.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException)
        {
            if (_downloadProgress is not null) _downloadProgress.Visibility = Visibility.Collapsed;
            if (_downloadStatus is not null) _downloadStatus.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            if (_downloadProgress is not null) _downloadProgress.Visibility = Visibility.Collapsed;
            if (_downloadStatus is not null) _downloadStatus.Visibility = Visibility.Collapsed;
            if (_step1Notice is not null)
            {
                _step1Notice.Severity = InfoBarSeverity.Error;
                _step1Notice.Message = ex.Message;
                _step1Notice.IsOpen = true;
            }
        }
        finally
        {
            _downloadCts = null;
            cts.Dispose();
            RefreshModelStepState();
        }
    }

    private Grid BuildLlmStep()
    {
        var title = new TextBlock
        {
            Text = L10n.Get("Settings.OnboardingLlmTitle"),
            Style = (Style)Application.Current.Resources["SectionHeadingText"],
            FontSize = 24
        };
        var subtitle = new TextBlock
        {
            Text = L10n.Get("Settings.OnboardingLlmSubtitle"),
            Style = (Style)Application.Current.Resources["PageSubtitleText"]
        };

        _step2Notice = new InfoBar { IsClosable = true, IsOpen = false };

        var firstPreset = ProviderPresets.All[0];
        _providerName = new TextBox
        {
            Header = L10n.Get("Editor.ProviderName"),
            Text = firstPreset.Name
        };
        _providerProtocol = new ComboBox
        {
            Header = L10n.Get("Editor.ApiType"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _providerProtocol.Items.Add(L10n.Get("Editor.OpenAICompatible"));
        _providerProtocol.Items.Add(L10n.Get("Editor.AnthropicCompatible"));
        _providerProtocol.Items.Add(L10n.Get("Editor.GeminiCompatible"));
        _providerProtocol.SelectedIndex = 0;

        _providerUrl = new TextBox
        {
            Header = L10n.Get("Editor.BaseAddress"),
            Text = firstPreset.BaseUrl
        };
        _providerModel = new TextBox
        {
            Header = L10n.Get("Editor.ModelName"),
            Text = firstPreset.DefaultModel
        };
        _providerKey = new PasswordBox
        {
            Header = L10n.Get("Editor.ApiKey"),
            PlaceholderText = L10n.Get("Settings.OnboardingApiKeyPlaceholder"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var presetsWrap = new BadgeWrapPanel { HorizontalSpacing = 6, VerticalSpacing = 6 };
        foreach (var preset in ProviderPresets.All)
        {
            var captured = preset;
            var chip = new Button
            {
                Content = captured.Name,
                Padding = new Thickness(10, 4, 10, 4),
                MinHeight = 28,
                CornerRadius = new CornerRadius(14)
            };
            chip.Click += (_, _) =>
            {
                _providerName.Text = captured.Name;
                _providerProtocol.SelectedIndex = captured.Protocol switch
                {
                    ProviderProtocol.Anthropic => 1,
                    ProviderProtocol.Gemini => 2,
                    _ => 0
                };
                _providerUrl.Text = captured.BaseUrl;
                _providerModel.Text = captured.DefaultModel;
                _providerKey.PlaceholderText = captured.RequiresApiKey
                    ? L10n.Get("Settings.OnboardingApiKeyPlaceholder")
                    : L10n.Get("Editor.Optional");
                if (captured.RequiresApiKey) _providerKey.Focus(FocusState.Programmatic);
            };
            presetsWrap.Children.Add(chip);
        }

        var row1 = new Grid { ColumnSpacing = 10 };
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row1.Children.Add(_providerName);
        row1.Children.Add(_providerProtocol);
        Grid.SetColumn(_providerProtocol, 1);

        var row2 = new Grid { ColumnSpacing = 10 };
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row2.Children.Add(_providerUrl);
        row2.Children.Add(_providerModel);
        Grid.SetColumn(_providerModel, 1);

        var card = new Border
        {
            Style = (Style)Application.Current.Resources["PanelCard"],
            Child = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = L10n.Get("Editor.PresetProviders"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] },
                    presetsWrap,
                    _providerKey,
                    row1,
                    row2
                }
            }
        };

        _backToStep1Button = new Button { Content = L10n.Get("Settings.OnboardingBack") };
        _backToStep1Button.Click += (_, _) => ShowStep(0, forward: false);

        _skipLlmButton = new Button { Content = L10n.Get("Settings.OnboardingSkipLlm") };
        _skipLlmButton.Click += (_, _) =>
        {
            CompleteWithPolishDisabled();
            ShowStep(2, forward: true);
        };

        _testAndEnableButton = new Button
        {
            Content = L10n.Get("Settings.OnboardingTestAndEnable"),
            Style = (Style)Application.Current.Resources["AccentButtonStyle"]
        };
        _testAndEnableButton.Click += async (_, _) => await TestAndSaveLlmAsync();

        var rightActions = new BadgeWrapPanel
        {
            HorizontalSpacing = 8,
            VerticalSpacing = 8,
            Children = { _skipLlmButton, _testAndEnableButton }
        };

        return BuildStepLayout(
            new StackPanel { Spacing = 12, Children = { title, subtitle, _step2Notice, card } },
            BuildFooter(_backToStep1Button, rightActions));
    }

    private async Task TestAndSaveLlmAsync()
    {
        if (_testCts is not null || _providerName is null || _providerProtocol is null ||
            _providerUrl is null || _providerModel is null || _providerKey is null)
            return;

        var protocol = _providerProtocol.SelectedIndex switch
        {
            1 => ProviderProtocol.Anthropic,
            2 => ProviderProtocol.Gemini,
            _ => ProviderProtocol.OpenAI
        };
        var candidate = new ProviderSettings
        {
            Name = _providerName.Text.Trim(),
            Protocol = protocol,
            BaseUrl = _providerUrl.Text.Trim(),
            Model = _providerModel.Text.Trim()
        };
        var apiKey = _providerKey.Password.Trim();

        try
        {
            if (candidate.Name.Length == 0) throw new ArgumentException(L10n.Get("Editor.EnterProviderName"));
            if (candidate.Model.Length == 0) throw new ArgumentException(L10n.Get("Core.ModelNameRequired"));
            ProviderClient.GetEndpoint(candidate);
        }
        catch (Exception ex)
        {
            ShowStep2Notice(ex.Message, InfoBarSeverity.Error);
            return;
        }

        SetStep2Busy(true);
        ShowStep2Notice(L10n.Get("Editor.Testing"), InfoBarSeverity.Informational);
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        _testCts = cts;
        try
        {
            await _providerClient.CompleteAsync(candidate, "Reply with OK.", apiKey.Length > 0 ? apiKey : null, cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            CompleteWithLlmEnabled(candidate, apiKey.Length > 0 ? apiKey : null);
            ShowStep(2, forward: true);
        }
        catch (OperationCanceledException)
        {
            ShowStep2Notice(L10n.Get("Editor.Timeout"), InfoBarSeverity.Error);
        }
        catch (HttpRequestException)
        {
            ShowStep2Notice(L10n.Get("Editor.ConnectionFailed"), InfoBarSeverity.Error);
        }
        catch (ProviderException ex)
        {
            ShowStep2Notice(ex.Message, InfoBarSeverity.Error);
        }
        catch (Exception ex)
        {
            ShowStep2Notice(ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            _testCts = null;
            cts.Dispose();
            SetStep2Busy(false);
        }
    }

    private void SetStep2Busy(bool busy)
    {
        if (_testAndEnableButton is not null) _testAndEnableButton.IsEnabled = !busy;
        if (_skipLlmButton is not null) _skipLlmButton.IsEnabled = !busy;
        if (_backToStep1Button is not null) _backToStep1Button.IsEnabled = !busy;
    }

    private void ShowStep2Notice(string message, InfoBarSeverity severity)
    {
        if (_step2Notice is null) return;
        _step2Notice.Severity = severity;
        _step2Notice.Message = message;
        _step2Notice.IsOpen = true;
    }

    private void CompleteWithLlmEnabled(ProviderSettings provider, string? apiKey)
    {
        var current = _getSettings();
        var providers = current.Providers.ToList();
        providers.Add(provider);
        var roles = current.Roles.Select(role => role.Kind == RoleKind.Polish
            ? role with { ProviderId = provider.Id, Enabled = true }
            : role).ToList();

        var next = current with
        {
            Providers = providers,
            Roles = roles,
            CompletedOnboardingVersion = AppSettings.CurrentOnboardingVersion
        };

        if (apiKey is { Length: > 0 })
            _credentials.Update(provider.CredentialKey, apiKey, () => _applySettings(next));
        else
            _applySettings(next);

        _polishEnabled = true;
        _configuredProviderName = provider.Name;
    }

    private void CompleteWithPolishDisabled()
    {
        var current = _getSettings();
        var roles = current.Roles.Select(role => role.Kind == RoleKind.Polish
            ? role with { Enabled = false }
            : role).ToList();

        _applySettings(current with
        {
            Roles = roles,
            CompletedOnboardingVersion = AppSettings.CurrentOnboardingVersion
        });

        _polishEnabled = false;
    }

    private Grid BuildDoneStep()
    {
        var icon = new Border
        {
            Width = 52,
            Height = 52,
            CornerRadius = new CornerRadius(26),
            Style = (Style)Application.Current.Resources["BadgeSuccessBorder"],
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new FontIcon
            {
                Glyph = "\uE73E",
                FontSize = 24,
                Style = (Style)Application.Current.Resources["BadgeSuccessIcon"],
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        var title = new TextBlock
        {
            Text = L10n.Get("Settings.OnboardingDoneTitle"),
            Style = (Style)Application.Current.Resources["SectionHeadingText"],
            FontSize = 24
        };
        var summaryText = _polishEnabled && !string.IsNullOrWhiteSpace(_configuredProviderName)
            ? L10n.Get("Settings.OnboardingDoneWithPolish", _configuredProviderName)
            : L10n.Get("Settings.OnboardingDoneOfflineOnly");
        var subtitle = new TextBlock
        {
            Text = summaryText,
            Style = (Style)Application.Current.Resources["PageSubtitleText"]
        };

        var shortcut = _getSettings().DefaultShortcut?.ToString() ?? L10n.Get("Editor.ShortcutUnset");
        var tipCard = new Border
        {
            Style = (Style)Application.Current.Resources["PanelCard"],
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = L10n.Get("Settings.OnboardingQuickTipTitle"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] },
                    new TextBlock { Text = L10n.Get("Settings.OnboardingQuickTipBody", shortcut), Style = (Style)Application.Current.Resources["SettingsDescriptionText"] }
                }
            }
        };

        var finishBtn = new Button
        {
            Content = L10n.Get("Settings.OnboardingFinish"),
            Style = (Style)Application.Current.Resources["AccentButtonStyle"]
        };
        finishBtn.Click += (_, _) => Hide();

        return BuildStepLayout(
            new StackPanel { Spacing = 14, Children = { icon, title, subtitle, tipCard } },
            BuildFooter(null, finishBtn));
    }

    private static Grid BuildStepLayout(FrameworkElement body, FrameworkElement footer)
    {
        var grid = new Grid { RowSpacing = 16 };
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        });
        grid.Children.Add(footer);
        Grid.SetRow(footer, 1);
        return grid;
    }

    private static Grid BuildFooter(FrameworkElement? left, FrameworkElement right)
    {
        var grid = new Grid { ColumnSpacing = left is null ? 0 : 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (left is not null) grid.Children.Add(left);
        right.HorizontalAlignment = HorizontalAlignment.Right;
        grid.Children.Add(right);
        Grid.SetColumn(right, 1);
        return grid;
    }
}
