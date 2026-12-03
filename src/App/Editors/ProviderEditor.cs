using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using LocalTypeless.Core;
using LocalTypeless.Desktop;

namespace LocalTypeless;

public sealed partial class MainWindow
{
    private const string OpenAiExample = "https://api.openai.com/v1";
    private const string AnthropicExample = "https://api.anthropic.com/v1";
    private const string GeminiExample = "https://generativelanguage.googleapis.com/v1beta";
    private readonly ProviderUsageStore _providerUsage = new(DataDirectory);
    private readonly Dictionary<(Guid ServiceId, string Model), ProviderUsageFields> _providerUsageFields = [];

    private sealed class ProviderUsageFields
    {
        public TextBlock FirstText { get; } = CreateMetricValue();
        public TextBlock Speed { get; } = CreateMetricValue();
        public TextBlock Total { get; } = CreateMetricValue();
        public DateTimeOffset UpdatedAt { get; set; }

        private static TextBlock CreateMetricValue() => new()
        {
            Text = "—",
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            TextWrapping = TextWrapping.Wrap
        };
    }

    private UIElement BuildProviders()
    {
        _providerUsageFields.Clear();
        var content = new StackPanel { Spacing = 12 };
        if (Settings.Providers.Count == 0)
        {
            content.Children.Add(EditorEmptyCard(
                "\uE909",
                L10n.Get("Editor.Providers"),
                L10n.Get("Editor.NoProviders"),
                EditorAction(L10n.Get("Editor.AddService"), () => EditProviderAsync(null), accent: true)));
            return EditorPage(content);
        }
        foreach (var (provider, iconTone) in ProvidersWithIconTones())
            content.Children.Add(ProviderRow(provider, iconTone));
        try { foreach (var usage in _providerUsage.Load()) UpdateProviderUsage(usage); }
        catch (Exception exception) { DiagnosticLog.Failure("provider.usage.load", exception); }
        return EditorPage(content);
    }

    private IEnumerable<(ProviderSettings Provider, BadgeTone IconTone)> ProvidersWithIconTones()
    {
        BadgeTone? previousIconTone = null;
        foreach (var provider in Settings.Providers)
        {
            var iconTone = NamedEditorIconTone(provider.Name, previousIconTone);
            yield return (provider, iconTone);
            previousIconTone = iconTone;
        }
    }

    private static BadgeTone ProtocolTone(ProviderProtocol protocol) => protocol switch
    {
        ProviderProtocol.Anthropic => BadgeTone.Warm,
        ProviderProtocol.Gemini => BadgeTone.Info,
        _ => BadgeTone.Teal
    };

    private FrameworkElement ProviderRow(ProviderSettings provider, BadgeTone iconTone)
    {
        var protocolTone = ProtocolTone(provider.Protocol);
        var iconTile = EditorIconTile("\uE909", iconTone);

        var name = EditorText(provider.Name);
        name.Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"];
        name.VerticalAlignment = VerticalAlignment.Center;
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleRow.Children.Add(name);
        titleRow.Children.Add(EditorBadge(ProtocolLabel(provider.Protocol), protocolTone));

        var infoStack = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { titleRow } };
        if (!string.IsNullOrWhiteSpace(provider.BaseUrl))
            infoStack.Children.Add(EditorMetaItem("\uE774", provider.BaseUrl, ellipsis: true, tooltip: provider.BaseUrl));

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children =
            {
                EditorAction(L10n.Get("Editor.Edit"), () => EditProviderAsync(provider), glyph: "\uE713"),
                DuplicateEditorAction(() => DuplicateProvider(provider)),
                EditorAction(L10n.Get("Editor.Delete"), () => DeleteProviderAsync(provider), glyph: "\uE74D")
            }
        };
        var heading = new Grid { ColumnSpacing = 12, VerticalAlignment = VerticalAlignment.Center };
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.Children.Add(iconTile);
        heading.Children.Add(infoStack);
        heading.Children.Add(buttons);
        Grid.SetColumn(infoStack, 1);
        Grid.SetColumn(buttons, 2);

        var infoCard = EditorCard(heading);
        infoCard.Padding = new Thickness(14, 12, 14, 12);

        var fields = new ProviderUsageFields();
        _providerUsageFields[(provider.Id, provider.Model.Trim())] = fields;
        var metrics = new Grid { ColumnSpacing = 8 };
        var metricCards = new[]
        {
            ProviderUsageField("Editor.ProviderFirstText", "\uE916", fields.FirstText),
            ProviderUsageField("Editor.ProviderOutputSpeed", "\uEC4A", fields.Speed),
            ProviderUsageField("Editor.ProviderTokenTotal", "\uE9D2", fields.Total)
        };
        for (int index = 0; index < metricCards.Length; index++)
        {
            metrics.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(metricCards[index], index);
            metrics.Children.Add(metricCards[index]);
        }

        var row = new Grid { ColumnSpacing = 8, RowSpacing = 0 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.Children.Add(infoCard);
        row.Children.Add(metrics);
        Grid.SetColumn(metrics, 1);

        row.SizeChanged += (_, args) =>
        {
            var stacked = args.NewSize.Width < 740;
            row.RowSpacing = stacked ? 8 : 0;
            Grid.SetColumnSpan(infoCard, stacked ? 2 : 1);
            Grid.SetColumn(metrics, stacked ? 0 : 1);
            Grid.SetColumnSpan(metrics, stacked ? 2 : 1);
            Grid.SetRow(metrics, stacked ? 1 : 0);
            foreach (var col in metrics.ColumnDefinitions)
                col.Width = stacked ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        };
        return row;
    }

    private static Border ProviderUsageField(string label, string glyph, TextBlock value)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 13,
            Style = (Style)Application.Current.Resources["SignalIconStyle"],
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAccessibilityView(icon, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var caption = EditorText(L10n.Get(label), secondary: true);
        caption.Style = (Style)Application.Current.Resources["SettingsDescriptionText"];
        caption.TextWrapping = TextWrapping.NoWrap;
        caption.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(icon);
        header.Children.Add(caption);
        value.TextWrapping = TextWrapping.NoWrap;
        var card = EditorCard(new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { header, value } });
        card.Padding = new Thickness(12, 10, 14, 10);
        card.MinWidth = 112;
        return card;
    }

    private void RecordProviderUsage(ProviderSettings provider, ProviderMeasurements measurements)
    {
        try
        {
            var usage = _providerUsage.Record(provider, measurements);
            DispatcherQueue.TryEnqueue(() => UpdateProviderUsage(usage));
        }
        catch (Exception exception) { DiagnosticLog.Failure("provider.usage.save", exception); }
    }

    private void UpdateProviderUsage(ProviderUsage usage)
    {
        if (!_providerUsageFields.TryGetValue((usage.ServiceId, usage.Model), out var fields) ||
            usage.UpdatedAt < fields.UpdatedAt) return;
        fields.UpdatedAt = usage.UpdatedAt;
        fields.FirstText.Text = usage.Latest.FirstTextMilliseconds is double first
            ? L10n.Get("Editor.ProviderMilliseconds", first) : "—";
        fields.Speed.Text = usage.Latest.OutputTokensPerSecond is double speed
            ? L10n.Get("Editor.ProviderTokensPerSecond", speed) : "—";
        fields.Total.Text = usage.TotalTokens is long total ? L10n.Get("Editor.ProviderTokens", total) : "—";
    }

    private static string ProtocolLabel(ProviderProtocol protocol) => protocol switch
    {
        ProviderProtocol.Anthropic => L10n.Get("Editor.AnthropicCompatible"),
        ProviderProtocol.Gemini => L10n.Get("Editor.GeminiCompatible"),
        _ => L10n.Get("Editor.OpenAICompatible")
    };

    private async Task EditProviderAsync(ProviderSettings? existing)
    {
        var current = existing ?? new ProviderSettings();
        var notice = new InfoBar { IsClosable = true };
        var name = new TextBox { Header = L10n.Get("Editor.ProviderName"), Text = current.Name };
        var protocol = new ComboBox { Header = L10n.Get("Editor.ApiType"), HorizontalAlignment = HorizontalAlignment.Stretch };
        protocol.Items.Add(ProtocolLabel(ProviderProtocol.OpenAI));
        protocol.Items.Add(ProtocolLabel(ProviderProtocol.Anthropic));
        protocol.Items.Add(ProtocolLabel(ProviderProtocol.Gemini));
        protocol.SelectedIndex = current.Protocol switch
        {
            ProviderProtocol.Anthropic => 1,
            ProviderProtocol.Gemini => 2,
            _ => 0
        };
        var baseUrl = new TextBox
        {
            Header = L10n.Get("Editor.BaseAddress"),
            Text = current.BaseUrl,
            InputScope = new Microsoft.UI.Xaml.Input.InputScope { Names = { new Microsoft.UI.Xaml.Input.InputScopeName(Microsoft.UI.Xaml.Input.InputScopeNameValue.Url) } }
        };
        var baseUrlHint = EditorText("", secondary: true);
        baseUrlHint.Style = (Style)Application.Current.Resources["SettingsDescriptionText"];
        var baseUrlGroup = new StackPanel { Spacing = 4, Children = { baseUrl, baseUrlHint } };
        var model = new TextBox
        {
            Header = L10n.Get("Editor.ModelName"),
            Text = current.Model
        };
        var temperature = ProviderNumber("Editor.Temperature", current.Temperature, 0, current.Protocol == ProviderProtocol.Anthropic ? 1 : 2, 0.1);
        var topP = ProviderNumber("Editor.TopP", current.TopP, 0, 1, 0.05);
        var tokens = ProviderNumber("Editor.MaxTokens", current.MaxOutputTokens, 1, int.MaxValue, 128);
        var reasoning = new ComboBox
        {
            Header = L10n.Get("Editor.ReasoningEffort"),
            MinWidth = 140,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        foreach (var effort in Enum.GetValues<ReasoningEffort>())
            reasoning.Items.Add(new ComboBoxItem { Content = L10n.Get($"Editor.ReasoningEffort{effort}"), Tag = effort });
        SelectInputOption(reasoning, current.ReasoningEffort);
        ToolTipService.SetToolTip(reasoning, L10n.Get("Editor.ReasoningEffortHelp"));
        bool hasKey = existing is not null && Store.Credentials.Exists(current.CredentialKey);

        var keyLabel = L10n.Get("Editor.ApiKey");
        var password = new PasswordBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(password, keyLabel);
        var clear = new Button { Content = L10n.Get("Editor.Clear"), VerticalAlignment = VerticalAlignment.Center };
        var removeKey = false;
        var keyRow = new Grid { ColumnSpacing = 8, Children = { password, clear } };
        keyRow.ColumnDefinitions.Add(new());
        keyRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(clear, 1);
        var keyField = new StackPanel { Spacing = 6, Children = { EditorText(keyLabel), keyRow } };
        void RefreshKeyField()
        {
            var saved = hasKey && !removeKey;
            password.PlaceholderText = saved ? "************" : L10n.Get("Editor.Optional");
            AutomationProperties.SetHelpText(password, saved ? L10n.Get("Editor.ReplaceKey") : "");
            clear.IsEnabled = saved || password.Password.Length != 0;
        }
        clear.Click += (_, _) =>
        {
            removeKey = hasKey;
            password.Password = "";
            RefreshKeyField();
        };
        password.PasswordChanged += (_, _) =>
        {
            if (password.Password.Length != 0) removeKey = false;
            RefreshKeyField();
        };
        RefreshKeyField();

        var identity = ProviderFieldRow(name, protocol);
        var paramsHint = EditorText("", secondary: true);
        paramsHint.Style = (Style)Application.Current.Resources["SettingsDescriptionText"];
        var paramsGroup = new StackPanel
        {
            Spacing = 8,
            Children = { ProviderFieldRow(temperature, topP), ProviderFieldRow(tokens, reasoning), paramsHint }
        };

        ProviderProtocol SelectedProtocol() => protocol.SelectedIndex switch
        {
            1 => ProviderProtocol.Anthropic,
            2 => ProviderProtocol.Gemini,
            _ => ProviderProtocol.OpenAI
        };

        ReasoningEffort SelectedEffort() => reasoning.SelectedItem is ComboBoxItem { Tag: ReasoningEffort effort }
            ? effort : ReasoningEffort.Default;

        void RefreshGenerationControls(ProviderProtocol selected)
        {
            var usesSampling = ProviderClient.UsesSamplingParameters(selected, SelectedEffort());
            temperature.IsEnabled = topP.IsEnabled = usesSampling;
            var anthropicDefault = usesSampling && selected == ProviderProtocol.Anthropic;
            tokens.PlaceholderText = anthropicDefault ? "2048" : L10n.Get("Editor.ProviderDefault");
            paramsHint.Text = L10n.Get(!usesSampling ? "Editor.ReasoningSamplingHelp" :
                anthropicDefault ? "Editor.ProviderParamsHintAnthropic" : "Editor.ProviderParamsHint");
        }

        void ApplyProtocolDefaults(ProviderProtocol selected, bool updateBaseUrl)
        {
            var example = selected switch
            {
                ProviderProtocol.Anthropic => AnthropicExample,
                ProviderProtocol.Gemini => GeminiExample,
                _ => OpenAiExample
            };
            baseUrl.PlaceholderText = example;
            if (updateBaseUrl && baseUrl.Text.Trim() is "" or OpenAiExample or AnthropicExample or GeminiExample)
                baseUrl.Text = example;
            baseUrlHint.Text = L10n.Get(selected switch
            {
                ProviderProtocol.Anthropic => "Editor.BaseAddressHintAnthropic",
                ProviderProtocol.Gemini => "Editor.BaseAddressHintGemini",
                _ => "Editor.BaseAddressHintOpenAI"
            });
            model.PlaceholderText = L10n.Get(selected switch
            {
                ProviderProtocol.Anthropic => "Editor.ModelNamePlaceholderAnthropic",
                ProviderProtocol.Gemini => "Editor.ModelNamePlaceholderGemini",
                _ => "Editor.ModelNamePlaceholderOpenAI"
            });
            temperature.Maximum = selected == ProviderProtocol.Anthropic ? 1 : 2;
            RefreshGenerationControls(selected);
        }
        ApplyProtocolDefaults(current.Protocol, updateBaseUrl: false);
        protocol.SelectionChanged += (_, _) => ApplyProtocolDefaults(SelectedProtocol(), updateBaseUrl: true);
        reasoning.SelectionChanged += (_, _) => RefreshGenerationControls(SelectedProtocol());

        var presetButtons = new BadgeWrapPanel { HorizontalSpacing = 6, VerticalSpacing = 6 };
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
                name.Text = captured.Name;
                protocol.SelectedIndex = captured.Protocol switch
                {
                    ProviderProtocol.Anthropic => 1,
                    ProviderProtocol.Gemini => 2,
                    _ => 0
                };
                baseUrl.Text = captured.BaseUrl;
                model.Text = captured.DefaultModel;
                if (captured.RequiresApiKey) password.Focus(FocusState.Programmatic);
            };
            presetButtons.Children.Add(chip);
        }
        var presetHint = EditorText(L10n.Get("Editor.PresetProvidersHelp"), secondary: true);
        presetHint.Style = (Style)Application.Current.Resources["SettingsDescriptionText"];
        var presetBlock = new StackPanel
        {
            Spacing = 6,
            Children = { EditorText(L10n.Get("Editor.PresetProviders")), presetHint, presetButtons }
        };

        var connectionSection = EditorDialogSection(
            "\uE909", BadgeTone.Teal, L10n.Get("Editor.SectionConnection"),
            presetBlock, identity, baseUrlGroup, model, keyField);
        var generationSection = EditorDialogSection(
            "\uE9E9", BadgeTone.Info, L10n.Get("Editor.SectionGeneration"),
            paramsGroup);
        var form = new StackPanel { Spacing = 14, Children = { notice, connectionSection, generationSection } };
        var dialog = EditorDialog(L10n.Get(existing is null ? "Editor.AddProvider" : "Editor.EditProvider"), form, width: 700);
        using var lifetime = new CancellationTokenSource();
        dialog.Closed += (_, _) => lifetime.Cancel();
        dialog.SecondaryButtonText = L10n.Get("Editor.TestApi");
        dialog.SecondaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            dialog.IsSecondaryButtonEnabled = false;
            dialog.IsPrimaryButtonEnabled = false;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                var candidate = ReadProvider();
                string key = password.Password.Trim();
                string? testKey = removeKey ? null : key.Length != 0 ? key : Store.Credentials.Get(current.CredentialKey);
                EditorNotice(notice, L10n.Get("Editor.Testing"), InfoBarSeverity.Informational);
                await _provider.CompleteAsync(candidate, "Reply with OK.", testKey, timeout.Token);
                if (!lifetime.IsCancellationRequested) EditorNotice(notice, L10n.Get("Editor.Connected"), InfoBarSeverity.Success);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (OperationCanceledException) { EditorNotice(notice, L10n.Get("Editor.Timeout")); }
            catch (HttpRequestException) { EditorNotice(notice, L10n.Get("Editor.ConnectionFailed")); }
            catch (ProviderException exception) { EditorNotice(notice, exception.Message); }
            catch (ArgumentException exception) { EditorNotice(notice, exception.Message); }
            catch (Exception) { EditorNotice(notice, L10n.Get("Editor.CredentialsReadFailed")); }
            finally
            {
                if (!lifetime.IsCancellationRequested)
                    dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = true;
            }
        };
        EditorSave(dialog, notice, () =>
        {
            var candidate = ReadProvider();
            if (candidate.Name.Length == 0) throw new ArgumentException(L10n.Get("Editor.EnterProviderName"));
            var services = Settings.Providers.ToList();
            string enteredKey = password.Password.Trim();
            bool changeKey = enteredKey.Length != 0 || removeKey;
            bool sharedKey = changeKey && services.Any(service => service.Id != candidate.Id && service.CredentialKey == current.CredentialKey);
            if (sharedKey) candidate = candidate with { CredentialId = Guid.NewGuid() };
            int index = services.FindIndex(provider => provider.Id == candidate.Id);
            if (index < 0) services.Add(candidate);
            else services[index] = candidate;
            if (!changeKey)
            {
                SaveSettings(Settings with { Providers = services });
                return;
            }

            Store.Credentials.Update(candidate.CredentialKey, removeKey ? null : enteredKey,
                () => SaveSettings(Settings with { Providers = services }));
        });
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) RefreshPage();

        ProviderSettings ReadProvider()
        {
            if (!double.IsNaN(tokens.Value) && (tokens.Value < 1 || tokens.Value > int.MaxValue || tokens.Value != Math.Truncate(tokens.Value)))
                throw new ArgumentException(L10n.Get("Editor.PositiveTokens"));
            var candidate = current with
            {
                Name = name.Text.Trim(), Protocol = SelectedProtocol(),
                BaseUrl = baseUrl.Text.Trim().TrimEnd('/'), Model = model.Text.Trim(),
                Temperature = double.IsNaN(temperature.Value) ? null : temperature.Value,
                TopP = double.IsNaN(topP.Value) ? null : topP.Value,
                MaxOutputTokens = double.IsNaN(tokens.Value) ? null : (int)tokens.Value,
                ReasoningEffort = SelectedEffort()
            };
            if (candidate.Model.Length == 0) throw new ArgumentException(L10n.Get("Core.ModelNameRequired"));
            ProviderClient.GetEndpoint(candidate);
            return candidate;
        }
    }

    private static NumberBox ProviderNumber(string label, double? value, double min, double max, double step) => new()
    {
        Header = L10n.Get(label), Value = value ?? double.NaN, Minimum = min, Maximum = max,
        SmallChange = step, PlaceholderText = L10n.Get("Editor.ProviderDefault"), MinWidth = 140,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };

    private static Grid ProviderFieldRow(params FrameworkElement[] fields)
    {
        var row = new Grid { ColumnSpacing = 12 };
        var minimumWidth = fields.Length * 140 + (fields.Length - 1) * row.ColumnSpacing;
        for (int index = 0; index < fields.Length; index++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(fields[index], index);
            row.Children.Add(fields[index]);
        }
        row.SizeChanged += (_, args) =>
        {
            var stacked = args.NewSize.Width < minimumWidth;
            row.RowSpacing = stacked ? 12 : 0;
            for (int index = 0; index < fields.Length; index++)
            {
                Grid.SetColumn(fields[index], stacked ? 0 : index);
                Grid.SetColumnSpan(fields[index], stacked ? fields.Length : 1);
                Grid.SetRow(fields[index], stacked ? index : 0);
            }
        };
        return row;
    }

    private void DuplicateProvider(ProviderSettings provider)
    {
        var copy = provider with
        {
            Id = Guid.NewGuid(),
            Name = DuplicateEditorName(provider.Name, Settings.Providers.Select(item => item.Name)),
            CredentialId = provider.CredentialKey
        };
        SaveSettings(Settings with { Providers = [.. Settings.Providers, copy] });
        RefreshPage();
    }

    private async Task DeleteProviderAsync(ProviderSettings provider)
    {
        var roles = Settings.Roles.Where(role => role.ProviderId == provider.Id).Select(role => role.Name).ToArray();
        if (roles.Length > 0)
        {
            Inform(L10n.Get("Editor.ProviderInUse", string.Join(L10n.Get("Editor.ListSeparator"), roles)), InfoBarSeverity.Warning);
            return;
        }

        var sharedKey = Settings.Providers.Any(item => item.Id != provider.Id && item.CredentialKey == provider.CredentialKey);
        var message = L10n.Get(sharedKey ? "Editor.DeleteNamed" : "Editor.DeleteProviderAndKey", provider.Name);
        if (!await ConfirmAsync(L10n.Get("Editor.DeleteProvider"), message, L10n.Get("Editor.Delete"))) return;
        try
        {
            var services = Settings.Providers.Where(item => item.Id != provider.Id).ToList();
            bool keepKey = services.Any(item => item.CredentialKey == provider.CredentialKey);
            if (keepKey) SaveSettings(Settings with { Providers = services });
            else Store.Credentials.Update(provider.CredentialKey, null, () => SaveSettings(Settings with { Providers = services }));

            RefreshPage();
        }
        catch (Exception exception) { Inform(exception.Message, InfoBarSeverity.Error); }
    }
}
