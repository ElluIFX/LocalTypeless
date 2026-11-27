using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenTypeless.Core;

namespace OpenTypeless;

public sealed partial class MainWindow
{
    private const string OpenAiExample = "https://api.openai.com/v1";
    private const string AnthropicExample = "https://api.anthropic.com/v1";

    private FrameworkElement ProviderRow(ProviderSettings provider) => EditorCard(EditorRow(provider.Name,
        $"{ProtocolLabel(provider.Protocol)} · {provider.BaseUrl}",
        EditorAction("编辑", () => EditProviderAsync(provider)),
        EditorAction("删除", () => DeleteProviderAsync(provider))));

    private static string ProtocolLabel(ProviderProtocol protocol) => protocol == ProviderProtocol.Anthropic ? "Anthropic 兼容" : "OpenAI 兼容";

    private async Task EditProviderAsync(ProviderSettings? existing)
    {
        var current = existing ?? new ProviderSettings();
        var notice = new InfoBar { IsClosable = true };
        var name = new TextBox { Header = "服务名称", Text = current.Name };
        var protocol = new ComboBox { Header = "API 类型", HorizontalAlignment = HorizontalAlignment.Stretch };
        protocol.Items.Add(ProtocolLabel(ProviderProtocol.OpenAI));
        protocol.Items.Add(ProtocolLabel(ProviderProtocol.Anthropic));
        protocol.SelectedIndex = current.Protocol == ProviderProtocol.Anthropic ? 1 : 0;
        var baseUrl = new TextBox { Header = "API 基础地址", Text = current.BaseUrl, InputScope = new Microsoft.UI.Xaml.Input.InputScope { Names = { new Microsoft.UI.Xaml.Input.InputScopeName(Microsoft.UI.Xaml.Input.InputScopeNameValue.Url) } } };
        bool hasKey = false;
        if (existing is not null)
        {
            try { hasKey = Store.Credentials.Get(current.Id) is not null; }
            catch (Exception) { EditorNotice(notice, "无法读取已保存的 API 密钥，请重新输入"); }
        }

        var password = new PasswordBox { Header = "API 密钥", PlaceholderText = hasKey ? "已保存，输入以替换" : "可选" };
        var removeKey = new CheckBox { Content = "清除已保存的密钥", Visibility = hasKey ? Visibility.Visible : Visibility.Collapsed };
        removeKey.Checked += (_, _) => password.IsEnabled = false;
        removeKey.Unchecked += (_, _) => password.IsEnabled = true;
        protocol.SelectionChanged += (_, _) =>
        {
            if (baseUrl.Text.Trim() is "" or OpenAiExample or AnthropicExample)
                baseUrl.Text = protocol.SelectedIndex == 1 ? AnthropicExample : OpenAiExample;
        };

        var form = new StackPanel { Spacing = 12, Children = { notice, name, protocol, baseUrl, password, removeKey } };
        var dialog = EditorDialog(existing is null ? "添加模型服务" : "编辑模型服务", form);
        EditorSave(dialog, notice, () =>
        {
            var candidate = current with
            {
                Name = name.Text.Trim(), Protocol = protocol.SelectedIndex == 1 ? ProviderProtocol.Anthropic : ProviderProtocol.OpenAI,
                BaseUrl = baseUrl.Text.Trim().TrimEnd('/')
            };
            if (candidate.Name.Length == 0) throw new ArgumentException("请填写服务名称");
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
            Inform($"请先为这些角色更换或清除服务：{string.Join("、", roles)}", InfoBarSeverity.Warning);
            return;
        }

        if (!await ConfirmAsync("删除模型服务", $"删除「{provider.Name}」及其 API 密钥？", "删除")) return;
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
