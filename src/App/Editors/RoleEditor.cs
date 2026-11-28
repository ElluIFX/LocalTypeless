using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenTypeless.Core;

namespace OpenTypeless;

public sealed partial class MainWindow
{
    private UIElement BuildRoles()
    {
        var content = new StackPanel { Spacing = 8 };
        var add = EditorAction(L10n.Get("Editor.AddRole"), () => EditRoleAsync(null), accent: true);
        add.HorizontalAlignment = HorizontalAlignment.Right;
        content.Children.Add(add);
        if (Settings.Providers.Count == 0)
        {
            var manage = new HyperlinkButton { Content = L10n.Get("Settings.NavProviders") };
            manage.Click += (_, _) => Nav.SelectedItem = ProvidersEntry;
            content.Children.Add(new InfoBar
            {
                IsOpen = true, IsClosable = false, Message = L10n.Get("Editor.NoProviders"), ActionButton = manage
            });
        }
        foreach (var role in Settings.Roles) content.Children.Add(RoleRow(role));
        return EditorPage(content);
    }

    private FrameworkElement RoleRow(RoleSettings role)
    {
        var provider = Settings.Providers.Find(item => item.Id == role.ProviderId);
        bool enabled = RoleIsEnabled(role);
        string mode = role.Kind switch
        {
            RoleKind.Default => L10n.Get("Editor.NormalDictation"),
            RoleKind.Polish => L10n.Get("Editor.PolishPriority"),
            _ when role.Shortcut is not null => $"{role.Shortcut} · {ShortcutModeLabel(role.Shortcut.Mode)}",
            _ when role.TriggerPrefix.Length > 0 => L10n.Get("Editor.SpokenTrigger", role.TriggerPrefix),
            _ => L10n.Get("Editor.TriggerUnset")
        };
        string model = provider is null || role.Model.Length == 0 ? L10n.Get("Editor.NoModel") : $"{provider.Name} · {role.Model}";
        var actions = new List<Button> { EditorAction(L10n.Get("Editor.Edit"), () => EditRoleAsync(role)) };
        if (role.Kind == RoleKind.Custom) actions.Add(EditorAction(L10n.Get("Editor.Delete"), () => DeleteRoleAsync(role)));
        return EditorCard(EditorRow(role.Name, $"{(enabled ? L10n.Get("Editor.Enabled") : L10n.Get("Editor.Disabled"))} · {mode}\n{model}", actions.ToArray()));
    }

    private static string ShortcutModeLabel(TriggerMode mode) => mode switch
    {
        TriggerMode.Hold => L10n.Get("Editor.Hold"),
        TriggerMode.Hybrid => L10n.Get("Editor.Hybrid"),
        _ => L10n.Get("Editor.Toggle")
    };

    private bool RoleIsEnabled(RoleSettings role) => role.Kind switch
    {
        RoleKind.Default => Settings.DefaultRoleEnabled && role.Enabled,
        RoleKind.Polish => Settings.PolishEnabled && role.Enabled,
        _ => role.Enabled
    };

    private async Task EditRoleAsync(RoleSettings? current)
    {
        var source = current ?? new RoleSettings { Enabled = false };
        var providers = Settings.Providers.ToArray();
        var notice = new InfoBar { IsClosable = true };
        var name = new TextBox { Header = L10n.Get("Editor.RoleName"), Text = source.Name };
        var enabled = new ToggleSwitch { Header = L10n.Get("Editor.EnableRole"), OnContent = L10n.Get("Editor.On"), OffContent = L10n.Get("Editor.Off"), IsOn = current is not null && RoleIsEnabled(source) };
        var provider = new ComboBox { Header = L10n.Get("Editor.Providers"), HorizontalAlignment = HorizontalAlignment.Stretch };
        provider.Items.Add(L10n.Get("Editor.NoSelection"));
        foreach (var item in providers) provider.Items.Add(item.Name);
        provider.SelectedIndex = Array.FindIndex(providers, item => item.Id == source.ProviderId) + 1;
        var model = new TextBox { Header = L10n.Get("Editor.ModelName"), Text = source.Model };
        var temperature = new NumberBox { Header = L10n.Get("Editor.Temperature"), Minimum = 0, Maximum = 2,
            Value = source.Temperature ?? double.NaN, SmallChange = 0.1, LargeChange = 0.5,
            PlaceholderText = L10n.Get("Editor.ProviderDefault") };
        var tokens = new NumberBox { Header = L10n.Get("Editor.MaxTokens"), Minimum = 1, Maximum = int.MaxValue, Value = source.MaxOutputTokens is int count ? count : double.NaN, PlaceholderText = L10n.Get("Editor.ProviderDefault") };
        var prompt = new TextBox { Header = L10n.Get("Editor.Prompt"), Text = source.Prompt, TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true, Height = 156 };
        ScrollViewer.SetVerticalScrollBarVisibility(prompt, ScrollBarVisibility.Auto);
        var variableHelp = new Button
        {
            Content = new FontIcon { Glyph = "\uE946" },
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            Flyout = new Flyout { Content = EditorText(L10n.Get("Editor.Variables")) }
        };
        AutomationProperties.SetName(variableHelp, L10n.Get("Editor.VariablesLabel"));
        ToolTipService.SetToolTip(variableHelp, new TextBlock
        {
            Text = L10n.Get("Editor.Variables"), MaxWidth = 280, TextWrapping = TextWrapping.Wrap
        });
        var variables = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var variableLabel = EditorText(L10n.Get("Editor.VariablesLabel"), secondary: true);
        variableLabel.VerticalAlignment = VerticalAlignment.Center;
        variables.Children.Add(variableLabel);
        foreach (var variable in new[] { "{{input}}", "{{selection}}", "{{clipboard}}" })
        {
            var insert = new Button { Content = variable, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
            insert.Click += (_, _) =>
            {
                var position = prompt.SelectionStart;
                prompt.SelectedText = variable;
                prompt.Focus(FocusState.Programmatic);
                prompt.Select(position + variable.Length, 0);
            };
            variables.Children.Add(insert);
        }
        variables.Children.Add(variableHelp);
        var trigger = new ComboBox { Header = L10n.Get("Editor.Trigger"), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(trigger, L10n.Get("Editor.Trigger"));
        trigger.Items.Add(L10n.Get("Editor.Shortcut"));
        trigger.Items.Add(L10n.Get("Editor.SpokenPrefix"));
        trigger.SelectedIndex = source.TriggerPrefix.Length > 0 ? 1 : 0;
        var chord = new ShortcutField(source.Shortcut);
        var prefix = new TextBox { Header = L10n.Get("Editor.SpokenPrefix"), Text = source.TriggerPrefix };

        void ShowTrigger()
        {
            chord.Visibility = trigger.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            prefix.Visibility = trigger.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        trigger.SelectionChanged += (_, _) => ShowTrigger();
        ShowTrigger();

        var parameterFields = new Grid { ColumnSpacing = 10 };
        parameterFields.ColumnDefinitions.Add(new ColumnDefinition());
        parameterFields.ColumnDefinitions.Add(new ColumnDefinition());
        temperature.HorizontalAlignment = tokens.HorizontalAlignment = HorizontalAlignment.Stretch;
        parameterFields.Children.Add(temperature);
        parameterFields.Children.Add(tokens);
        Grid.SetColumn(tokens, 1);
        var parameters = new Expander { Header = L10n.Get("Editor.ModelParameters"),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = parameterFields };
        var form = new StackPanel { Spacing = 12, Children = { notice, name, enabled } };
        if (source.Kind == RoleKind.Custom)
        {
            form.Children.Add(trigger);
            form.Children.Add(chord);
            form.Children.Add(prefix);
        }
        if (source.Kind == RoleKind.Polish)
            form.Children.Add(EditorText(L10n.Get("Editor.PolishHint"), secondary: true));
        form.Children.Add(prompt);
        form.Children.Add(variables);
        form.Children.Add(provider);
        form.Children.Add(model);
        form.Children.Add(parameters);

        var dialog = EditorDialog(current is null ? L10n.Get("Editor.AddRole") : L10n.Get("Editor.EditRole"), form);
        using var testing = new CancellationTokenSource();
        var test = EditorAction(L10n.Get("Editor.TestModel"), async () =>
        {
            var selected = SelectedProvider();
            if (selected is null || string.IsNullOrWhiteSpace(model.Text))
            {
                EditorNotice(notice, L10n.Get("Editor.ChooseModel"));
                return;
            }

            try { await TestModelAsync(notice, dialog, selected, ReadRole(), testing.Token); }
            catch (ArgumentException exception) { EditorNotice(notice, exception.Message); }
        }, inDialog: true);
        form.Children.Add(test);
        dialog.Closed += (_, _) => testing.Cancel();
        EditorSave(dialog, notice, () =>
        {
            var nextRole = ReadRole();
            if (nextRole.Name.Length == 0 || nextRole.Prompt.Length == 0)
                throw new ArgumentException(L10n.Get("Editor.RoleNameAndPrompt"));
            if (SelectedProvider()?.Protocol == ProviderProtocol.Anthropic && nextRole.Temperature is > 1)
                throw new ArgumentException(L10n.Get("Editor.AnthropicRange"));
            if (enabled.IsOn && (nextRole.ProviderId is null || nextRole.Model.Length == 0))
                throw new ArgumentException(L10n.Get("Editor.EnabledRoleModel"));
            if (enabled.IsOn && nextRole.Kind == RoleKind.Custom && nextRole.Shortcut is null && nextRole.TriggerPrefix.Length == 0)
                throw new ArgumentException(L10n.Get("Editor.ChooseTrigger"));

            var roles = Settings.Roles.ToList();
            var index = roles.FindIndex(item => item.Id == source.Id);
            if (index < 0) roles.Add(nextRole);
            else roles[index] = nextRole;
            SaveSettings(Settings with
            {
                Roles = roles,
                DefaultRoleEnabled = source.Kind == RoleKind.Default ? enabled.IsOn : Settings.DefaultRoleEnabled,
                PolishEnabled = source.Kind == RoleKind.Polish ? enabled.IsOn : Settings.PolishEnabled
            });
        });
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) RefreshPage();

        ProviderSettings? SelectedProvider() => provider.SelectedIndex > 0 ? providers[provider.SelectedIndex - 1] : null;

        RoleSettings ReadRole()
        {
            if (!double.IsNaN(tokens.Value) && (tokens.Value < 1 || tokens.Value > int.MaxValue || tokens.Value != Math.Truncate(tokens.Value)))
                throw new ArgumentException(L10n.Get("Editor.PositiveTokens"));

            return source with
            {
                Name = name.Text.Trim(), Prompt = prompt.Text.Trim(), Enabled = source.Kind != RoleKind.Custom || enabled.IsOn,
                ProviderId = SelectedProvider()?.Id, Model = model.Text.Trim(),
                Temperature = double.IsNaN(temperature.Value) ? null : temperature.Value,
                MaxOutputTokens = double.IsNaN(tokens.Value) ? null : (int)tokens.Value,
                Shortcut = source.Kind == RoleKind.Custom && trigger.SelectedIndex == 0 ? chord.Value : null,
                TriggerPrefix = source.Kind == RoleKind.Custom && trigger.SelectedIndex == 1 ? prefix.Text.Trim() : ""
            };
        }
    }

    private async Task TestModelAsync(InfoBar notice, ContentDialog dialog, ProviderSettings provider, RoleSettings role, CancellationToken cancellationToken)
    {
        if (!dialog.IsPrimaryButtonEnabled) return;
        dialog.IsPrimaryButtonEnabled = false;
        EditorNotice(notice, L10n.Get("Editor.Testing"), InfoBarSeverity.Informational);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var client = new ProviderClient(_http);
            await client.CompleteAsync(provider, role,
                "Reply with OK.", Store.Credentials.Get(provider.Id), timeout.Token);
            if (!cancellationToken.IsCancellationRequested) EditorNotice(notice, L10n.Get("Editor.Connected"), InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (OperationCanceledException) { EditorNotice(notice, L10n.Get("Editor.Timeout")); }
        catch (HttpRequestException) { EditorNotice(notice, L10n.Get("Editor.ConnectionFailed")); }
        catch (ProviderException exception) { EditorNotice(notice, exception.Message); }
        catch (ArgumentException exception) { EditorNotice(notice, exception.Message); }
        catch (Exception) { EditorNotice(notice, L10n.Get("Editor.CredentialsReadFailed")); }
        finally
        {
            if (!cancellationToken.IsCancellationRequested) dialog.IsPrimaryButtonEnabled = true;
        }
    }

    private async Task DeleteRoleAsync(RoleSettings role)
    {
        if (!await ConfirmAsync(L10n.Get("Editor.DeleteRole"), L10n.Get("Editor.DeleteNamed", role.Name), L10n.Get("Editor.Delete"))) return;
        try
        {
            SaveSettings(Settings with { Roles = Settings.Roles.Where(item => item.Id != role.Id).ToList() });
            RefreshPage();
        }
        catch (Exception exception) { Inform(exception.Message, InfoBarSeverity.Error); }
    }
}
