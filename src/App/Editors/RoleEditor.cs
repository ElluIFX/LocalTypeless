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
        if (Settings.Providers.Count == 0)
        {
            var manage = new HyperlinkButton { Content = L10n.Get("Settings.NavProviders") };
            manage.Click += (_, _) => ShowDestination(Destination.Services);
            content.Children.Add(new InfoBar
            {
                IsOpen = true, IsClosable = false, Message = L10n.Get("Editor.NoProviders"), ActionButton = manage
            });
        }
        foreach (var role in Settings.Roles.OrderBy(role => role.Kind == RoleKind.Polish ? 0 : 1))
            content.Children.Add(RoleRow(role));
        return EditorPage(content);
    }

    private FrameworkElement RoleRow(RoleSettings role)
    {
        var provider = Settings.Providers.Find(item => item.Id == role.ProviderId);
        var detail = new List<string>();
        if (role.Kind == RoleKind.Custom)
        {
            if (role.Shortcut is { } shortcut) detail.Add(ShortcutSummary(shortcut));
            if (role.TriggerPrefix.Length > 0) detail.Add(L10n.Get("Editor.SpokenTrigger", role.TriggerPrefix));
            if (detail.Count == 0) detail.Add(L10n.Get("Editor.TriggerUnset"));
        }
        detail.Add(provider is null || string.IsNullOrWhiteSpace(provider.Model)
            ? L10n.Get("Editor.NoModel") : $"{provider.Name} · {provider.Model}");

        var enabled = EditorToggle(L10n.Get("Editor.EnableNamed", role.Name), role.Enabled, value =>
        {
            var updated = role with { Enabled = value };
            SaveRole(updated);
            role = updated;
        });
        var edit = EditorAction(L10n.Get("Editor.Edit"), () => EditRoleAsync(role), glyph: "\uE713");
        var actions = new List<Control> { enabled, edit };
        if (role.Kind == RoleKind.Polish)
            actions.Add(EditorAction(L10n.Get("Editor.ResetRole"), () => ResetPolishRoleAsync(role), glyph: "\uE72C"));
        else if (role.Kind == RoleKind.Custom)
            actions.Add(EditorAction(L10n.Get("Editor.Delete"), () => DeleteRoleAsync(role), glyph: "\uE74D"));
        return EditorCard(EditorRow(role.Name, string.Join(" · ", detail), actions.ToArray()));
    }

    private static string ShortcutSummary(Hotkey shortcut) => $"{shortcut} · {L10n.Get(shortcut.Mode switch
    {
        TriggerMode.Hold => "Editor.Hold",
        TriggerMode.Hybrid => "Editor.Hybrid",
        _ => "Editor.Toggle"
    })}";

    private async Task EditRoleAsync(RoleSettings? current)
    {
        var source = current ?? new RoleSettings { Enabled = false };
        var providers = Settings.Providers.ToArray();
        bool custom = source.Kind == RoleKind.Custom;
        var notice = new InfoBar { IsClosable = true };
        var name = new TextBox { Header = L10n.Get("Editor.RoleName"), Text = source.Name, IsReadOnly = !custom };
        var provider = new ComboBox { Header = L10n.Get("Editor.Providers"), HorizontalAlignment = HorizontalAlignment.Stretch };
        provider.Items.Add(L10n.Get("Editor.NoSelection"));
        foreach (var item in providers) provider.Items.Add(item.Name);
        provider.SelectedIndex = Array.FindIndex(providers, item => item.Id == source.ProviderId) + 1;
        var prompt = EditorMultiline("Prompt", source.Prompt);
        prompt.Height = 310;
        var variables = new Grid { ColumnSpacing = 4, RowSpacing = 4 };
        variables.RowDefinitions.Add(new() { Height = GridLength.Auto });
        variables.RowDefinitions.Add(new() { Height = GridLength.Auto });
        foreach (var (variable, description) in new[]
        {
            ("{{input}}", "Editor.VariableInputHelp"), ("{{selection}}", "Editor.VariableSelectionHelp"),
            ("{{clipboard}}", "Editor.VariableClipboardHelp"), ("{{hotword}}", "Editor.VariableHotwordHelp")
        })
        {
            var insert = new Button { Content = variable, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
            var help = L10n.Get(description);
            ToolTipService.SetToolTip(insert, EditorText(help));
            AutomationProperties.SetHelpText(insert, help);
            insert.Click += (_, _) =>
            {
                var position = prompt.SelectionStart;
                prompt.SelectedText = variable;
                prompt.Focus(FocusState.Programmatic);
                prompt.Select(position + variable.Length, 0);
            };
            variables.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Grid.SetColumn(insert, variables.Children.Count);
            variables.Children.Add(insert);
        }
        variables.SizeChanged += (_, args) =>
        {
            var perRow = args.NewSize.Width < 360 ? 2 : 4;
            for (int index = 0; index < variables.Children.Count; index++)
            {
                var button = (Button)variables.Children[index];
                Grid.SetColumn(button, index % perRow);
                Grid.SetRow(button, index / perRow);
            }
        };
        var usePrefix = new CheckBox { Content = L10n.Get("Editor.UseSpokenPrefix"), IsChecked = source.TriggerPrefix.Length > 0 };
        var chord = new ShortcutField(source.Shortcut);
        var prefix = new TextBox { Header = L10n.Get("Editor.SpokenPrefix"), Text = source.TriggerPrefix };
        var triggers = new StackPanel { Spacing = 6, Children = { EditorText(L10n.Get("Editor.Chord")), chord, usePrefix, prefix } };
        usePrefix.Checked += (_, _) => prefix.Visibility = Visibility.Visible;
        usePrefix.Unchecked += (_, _) => prefix.Visibility = Visibility.Collapsed;
        prefix.Visibility = usePrefix.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        var fields = new StackPanel { Spacing = 12, Children = { name, provider } };
        if (custom)
        {
            var triggerHeading = EditorText(L10n.Get("Editor.Trigger"));
            triggerHeading.Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"];
            fields.Children.Add(triggerHeading);
            fields.Children.Add(triggers);
        }
        else fields.Children.Add(EditorText(L10n.Get("Editor.AutomaticPolishHelp"), secondary: true));
        var promptFields = new StackPanel { Spacing = 8, Children = { prompt, variables } };
        var columns = new Grid { ColumnSpacing = 20, RowSpacing = 16, Children = { fields, promptFields } };
        columns.ColumnDefinitions.Add(new() { Width = new GridLength(2, GridUnitType.Star) });
        var promptColumn = new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) };
        columns.ColumnDefinitions.Add(promptColumn);
        columns.RowDefinitions.Add(new() { Height = GridLength.Auto });
        columns.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Grid.SetColumn(promptFields, 1);
        columns.SizeChanged += (_, args) =>
        {
            var stacked = args.NewSize.Width < 680;
            columns.ColumnSpacing = stacked ? 0 : 20;
            promptColumn.Width = stacked ? new GridLength(0) : new GridLength(3, GridUnitType.Star);
            Grid.SetColumn(promptFields, stacked ? 0 : 1);
            Grid.SetRow(promptFields, stacked ? 1 : 0);
        };
        var form = new StackPanel { Children = { notice, columns } };
        var dialog = EditorDialog(current is null ? L10n.Get("Editor.AddRole") : L10n.Get("Editor.EditRole"), form, width: 850);
        EditorSave(dialog, notice, () =>
        {
            var service = provider.SelectedIndex > 0 ? providers[provider.SelectedIndex - 1] : null;
            var nextRole = source with
            {
                Name = custom ? name.Text.Trim() : source.Name,
                Prompt = prompt.Text.ReplaceLineEndings("\n"),
                ProviderId = service?.Id,
                Shortcut = custom ? chord.Value : null,
                TriggerPrefix = custom && usePrefix.IsChecked == true ? prefix.Text.Trim() : ""
            };
            if (nextRole.Name.Length == 0 || string.IsNullOrWhiteSpace(nextRole.Prompt))
                throw new ArgumentException(L10n.Get("Editor.RoleNameAndPrompt"));
            if (custom && usePrefix.IsChecked == true && nextRole.TriggerPrefix.Length == 0)
                throw new ArgumentException(L10n.Get("Editor.EnterSpokenPrefix"));
            SaveRole(nextRole);
        });
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) RefreshPage();
    }

    private void SaveRole(RoleSettings role)
    {
        if (role.Enabled)
        {
            if (string.IsNullOrWhiteSpace(role.Name) || string.IsNullOrWhiteSpace(role.Prompt))
                throw new ArgumentException(L10n.Get("Editor.RoleNameAndPrompt"));
            if (!Settings.Providers.Exists(service => service.Id == role.ProviderId && !string.IsNullOrWhiteSpace(service.Model)))
                throw new ArgumentException(L10n.Get("Editor.EnabledRoleModel"));
            if (role.Kind == RoleKind.Custom && role.Shortcut is null && string.IsNullOrWhiteSpace(role.TriggerPrefix))
                throw new ArgumentException(L10n.Get("Editor.ChooseTrigger"));
        }

        var roles = Settings.Roles.ToList();
        var index = roles.FindIndex(item => item.Id == role.Id);
        if (index < 0) roles.Add(role);
        else roles[index] = role;
        SaveSettings(Settings with { Roles = roles });
    }

    private async Task ResetPolishRoleAsync(RoleSettings role)
    {
        if (!await ConfirmAsync(L10n.Get("Editor.ResetRole"), L10n.Get("Editor.ResetPolishContent", role.Name), L10n.Get("Editor.Reset"))) return;
        SaveRole(role with { Prompt = L10n.Get("Core.PolishRolePrompt") });
        RefreshPage();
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
