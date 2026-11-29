using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenTypeless.Core;
using OpenTypeless.Desktop;

namespace OpenTypeless;

public sealed partial class MainWindow
{
    private const string OpenAiExample = "https://api.openai.com/v1";
    private const string AnthropicExample = "https://api.anthropic.com/v1";
    private readonly ProviderUsageStore _providerUsage = new(DataDirectory);
    private readonly Dictionary<(Guid ServiceId, string Model), ProviderUsageFields> _providerUsageFields = [];

    private sealed class ProviderUsageFields
    {
        public TextBlock FirstText { get; } = EditorText("—");
        public TextBlock Speed { get; } = EditorText("—");
        public TextBlock Total { get; } = EditorText("—");
        public DateTimeOffset UpdatedAt { get; set; }
    }

    private UIElement BuildProviders()
    {
        _providerUsageFields.Clear();
        var content = new StackPanel { Spacing = 8 };
        if (Settings.Providers.Count == 0)
        {
            content.Children.Add(EditorCard(EditorText(L10n.Get("Editor.NoProviders"), secondary: true)));
            return EditorPage(content);
        }
        foreach (var provider in Settings.Providers) content.Children.Add(ProviderRow(provider));
        try { foreach (var usage in _providerUsage.Load()) UpdateProviderUsage(usage); }
        catch (Exception exception) { DiagnosticLog.Failure("provider.usage.load", exception); }
        return EditorPage(content);
    }

    private FrameworkElement ProviderRow(ProviderSettings provider)
    {
        var heading = EditorRow(provider.Name,
            string.Join(" · ", new[] { ProtocolLabel(provider.Protocol), provider.Model, provider.BaseUrl }.Where(value => !string.IsNullOrWhiteSpace(value))),
            EditorAction(L10n.Get("Editor.Edit"), () => EditProviderAsync(provider), glyph: "\uE713"),
            EditorAction(L10n.Get("Editor.Delete"), () => DeleteProviderAsync(provider), glyph: "\uE74D"));
        var fields = new ProviderUsageFields();
        _providerUsageFields[(provider.Id, provider.Model.Trim())] = fields;
        var metrics = ProviderFieldRow(
            ProviderUsageField("Editor.ProviderFirstText", fields.FirstText),
            ProviderUsageField("Editor.ProviderOutputSpeed", fields.Speed),
            ProviderUsageField("Editor.ProviderTokenTotal", fields.Total));
        ToolTipService.SetToolTip(metrics, EditorText(L10n.Get("Editor.ProviderUsageHelp")));
        return EditorCard(new StackPanel { Spacing = 12, Children = { heading, metrics } });
    }

    private static StackPanel ProviderUsageField(string label, TextBlock value) => new()
    {
        Spacing = 3,
        Children = { EditorText(L10n.Get(label), secondary: true), value }
    };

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

    private static string ProtocolLabel(ProviderProtocol protocol) => protocol == ProviderProtocol.Anthropic ? L10n.Get("Editor.AnthropicCompatible") : L10n.Get("Editor.OpenAICompatible");

    private async Task EditProviderAsync(ProviderSettings? existing)
    {
        var current = existing ?? new ProviderSettings();
        var notice = new InfoBar { IsClosable = true };
        var name = new TextBox { Header = L10n.Get("Editor.ProviderName"), Text = current.Name };
        var protocol = new ComboBox { Header = L10n.Get("Editor.ApiType"), HorizontalAlignment = HorizontalAlignment.Stretch };
        protocol.Items.Add(ProtocolLabel(ProviderProtocol.OpenAI));
        protocol.Items.Add(ProtocolLabel(ProviderProtocol.Anthropic));
        protocol.SelectedIndex = current.Protocol == ProviderProtocol.Anthropic ? 1 : 0;
        var baseUrl = new TextBox { Header = L10n.Get("Editor.BaseAddress"), Text = current.BaseUrl, InputScope = new Microsoft.UI.Xaml.Input.InputScope { Names = { new Microsoft.UI.Xaml.Input.InputScopeName(Microsoft.UI.Xaml.Input.InputScopeNameValue.Url) } } };
        var model = new TextBox { Header = L10n.Get("Editor.ModelName"), Text = current.Model };
        var temperature = ProviderNumber("Editor.Temperature", current.Temperature, 0, current.Protocol == ProviderProtocol.Anthropic ? 1 : 2, 0.1);
        var topP = ProviderNumber("Editor.TopP", current.TopP, 0, 1, 0.05);
        var tokens = ProviderNumber("Editor.MaxTokens", current.MaxOutputTokens, 1, int.MaxValue, 128);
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
        protocol.SelectionChanged += (_, _) =>
        {
            if (baseUrl.Text.Trim() is "" or OpenAiExample or AnthropicExample)
                baseUrl.Text = protocol.SelectedIndex == 1 ? AnthropicExample : OpenAiExample;
            temperature.Maximum = protocol.SelectedIndex == 1 ? 1 : 2;
        };

        var identity = ProviderFieldRow(name, protocol);
        var parameters = ProviderFieldRow(temperature, topP, tokens);
        var form = new StackPanel { Spacing = 12, Children = { notice, identity, baseUrl, keyField, model, parameters } };
        var dialog = EditorDialog(L10n.Get(existing is null ? "Editor.AddProvider" : "Editor.EditProvider"), form, width: 680);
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
                Name = name.Text.Trim(), Protocol = protocol.SelectedIndex == 1 ? ProviderProtocol.Anthropic : ProviderProtocol.OpenAI,
                BaseUrl = baseUrl.Text.Trim().TrimEnd('/'), Model = model.Text.Trim(),
                Temperature = double.IsNaN(temperature.Value) ? null : temperature.Value,
                TopP = double.IsNaN(topP.Value) ? null : topP.Value,
                MaxOutputTokens = double.IsNaN(tokens.Value) ? null : (int)tokens.Value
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

    private async Task DeleteProviderAsync(ProviderSettings provider)
    {
        var roles = Settings.Roles.Where(role => role.ProviderId == provider.Id).Select(role => role.Name).ToArray();
        if (roles.Length > 0)
        {
            Inform(L10n.Get("Editor.ProviderInUse", string.Join(L10n.Get("Editor.ListSeparator"), roles)), InfoBarSeverity.Warning);
            return;
        }

        if (!await ConfirmAsync(L10n.Get("Editor.DeleteProvider"), L10n.Get("Editor.DeleteProviderAndKey", provider.Name), L10n.Get("Editor.Delete"))) return;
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
