using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenTypeless.Core;

namespace OpenTypeless;

public sealed partial class MainWindow
{
    private const string OpenAiExample = "https://api.openai.com/v1";
    private const string AnthropicExample = "https://api.anthropic.com/v1";

    private UIElement BuildProviders()
    {
        var content = new StackPanel { Spacing = 8 };
        var add = EditorAction(L10n.Get("Editor.AddService"), () => EditProviderAsync(null), accent: true);
        add.HorizontalAlignment = HorizontalAlignment.Right;
        content.Children.Add(add);
        if (Settings.Providers.Count == 0)
            content.Children.Add(EditorCard(EditorText(L10n.Get("Editor.NoProviders"), secondary: true)));
        foreach (var provider in Settings.Providers) content.Children.Add(ProviderRow(provider));
        return EditorPage(content);
    }

    private FrameworkElement ProviderRow(ProviderSettings provider) => EditorCard(EditorRow(provider.Name,
        $"{ProtocolLabel(provider.Protocol)} · {provider.BaseUrl}",
        EditorAction(L10n.Get("Editor.Edit"), () => EditProviderAsync(provider)),
        EditorAction(L10n.Get("Editor.Delete"), () => DeleteProviderAsync(provider))));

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
        bool hasKey = false;
        if (existing is not null)
        {
            try { hasKey = Store.Credentials.Get(current.Id) is not null; }
            catch (Exception) { EditorNotice(notice, L10n.Get("Editor.UnreadableKey")); }
        }

        var password = new PasswordBox { Header = L10n.Get("Editor.ApiKey"), PlaceholderText = hasKey ? L10n.Get("Editor.ReplaceKey") : L10n.Get("Editor.Optional") };
        var removeKey = new CheckBox { Content = L10n.Get("Editor.ClearKey"), Visibility = hasKey ? Visibility.Visible : Visibility.Collapsed };
        removeKey.Checked += (_, _) => password.IsEnabled = false;
        removeKey.Unchecked += (_, _) => password.IsEnabled = true;
        protocol.SelectionChanged += (_, _) =>
        {
            if (baseUrl.Text.Trim() is "" or OpenAiExample or AnthropicExample)
                baseUrl.Text = protocol.SelectedIndex == 1 ? AnthropicExample : OpenAiExample;
        };

        var form = new StackPanel { Spacing = 12, Children = { notice, name, protocol, baseUrl, password, removeKey } };
        var dialog = EditorDialog(existing is null ? L10n.Get("Editor.AddProvider") : L10n.Get("Editor.EditProvider"), form);
        EditorSave(dialog, notice, () =>
        {
            var candidate = current with
            {
                Name = name.Text.Trim(), Protocol = protocol.SelectedIndex == 1 ? ProviderProtocol.Anthropic : ProviderProtocol.OpenAI,
                BaseUrl = baseUrl.Text.Trim().TrimEnd('/')
            };
            if (candidate.Name.Length == 0) throw new ArgumentException(L10n.Get("Editor.EnterProviderName"));
            ProviderClient.GetEndpoint(candidate);

            var services = Settings.Providers.ToList();
            int index = services.FindIndex(provider => provider.Id == candidate.Id);
            if (index < 0) services.Add(candidate);
            else services[index] = candidate;

            string? updatedKey = password.Password.Trim();
            if (removeKey.IsChecked == true) updatedKey = null;
            else if (updatedKey.Length == 0)
            {
                SaveSettings(Settings with { Providers = services });
                return;
            }

            string? previousKey = hasKey ? Store.Credentials.Get(candidate.Id) : null;
            WriteProviderSecret(candidate.Id, updatedKey);
            try { SaveSettings(Settings with { Providers = services }); }
            catch
            {
                WriteProviderSecret(candidate.Id, previousKey);
                throw;
            }
        });
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) RefreshPage();
    }

    private void WriteProviderSecret(Guid providerId, string? secret)
    {
        if (secret is null) Store.Credentials.Delete(providerId);
        else Store.Credentials.Set(providerId, secret);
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
            string? previousKey = Store.Credentials.Get(provider.Id);
            WriteProviderSecret(provider.Id, null);
            try { SaveSettings(Settings with { Providers = Settings.Providers.Where(item => item.Id != provider.Id).ToList() }); }
            catch
            {
                if (previousKey is not null) WriteProviderSecret(provider.Id, previousKey);
                throw;
            }

            RefreshPage();
        }
        catch (Exception exception) { Inform(exception.Message, InfoBarSeverity.Error); }
    }
}
