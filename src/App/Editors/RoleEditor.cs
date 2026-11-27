using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenTypeless.Core;

namespace OpenTypeless;

public sealed partial class MainWindow
{
    private UIElement BuildRoles()
    {
        var content = new StackPanel { Spacing = 22 };
        var roleRows = Settings.Roles.Select(RoleRow).ToArray();
        content.Children.Add(EditorSection("角色", () => EditRoleAsync(null), "添加角色", roleRows));

        var providerRows = Settings.Providers.Select(ProviderRow).ToArray();
        content.Children.Add(EditorSection("模型服务", () => EditProviderAsync(null), "添加服务", providerRows));
        if (providerRows.Length == 0)
            content.Children.Add(EditorText("添加服务后，可以为角色选择模型", secondary: true));
        return EditorPage(content);
    }

    private FrameworkElement RoleRow(RoleSettings role)
    {
        var provider = Settings.Providers.Find(item => item.Id == role.ProviderId);
        bool enabled = RoleIsEnabled(role);
        string mode = role.Kind switch
        {
            RoleKind.Default => "普通听写",
            RoleKind.Polish => "普通听写，优先于默认角色",
            _ when role.Shortcut is not null => $"{role.Shortcut} · {ShortcutModeLabel(role.Shortcut.Mode)}",
            _ when role.TriggerPrefix.Length > 0 => $"触发词 · {role.TriggerPrefix}",
            _ => "未设置触发方式"
        };
        string model = provider is null || role.Model.Length == 0 ? "未配置模型" : $"{provider.Name} · {role.Model}";
        var actions = new List<Button> { EditorAction("编辑", () => EditRoleAsync(role)) };
        if (role.Kind == RoleKind.Custom) actions.Add(EditorAction("删除", () => DeleteRoleAsync(role)));
        return EditorCard(EditorRow(role.Name, $"{(enabled ? "已启用" : "已关闭")} · {mode}\n{model}", actions.ToArray()));
    }

    private static string ShortcutModeLabel(TriggerMode mode) => mode switch
    {
        TriggerMode.Hold => "长按说话",
        TriggerMode.Hybrid => "两者均可",
        _ => "点击切换"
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
        var name = new TextBox { Header = "角色名称", Text = source.Name };
        var enabled = new ToggleSwitch { Header = "启用角色", OnContent = "开启", OffContent = "关闭", IsOn = current is not null && RoleIsEnabled(source) };
        var provider = new ComboBox { Header = "模型服务", HorizontalAlignment = HorizontalAlignment.Stretch };
        provider.Items.Add("未选择");
        foreach (var item in providers) provider.Items.Add(item.Name);
        provider.SelectedIndex = Array.FindIndex(providers, item => item.Id == source.ProviderId) + 1;
        var model = new TextBox { Header = "模型名称", Text = source.Model };
        var temperature = new NumberBox { Header = "温度", Minimum = 0, Maximum = 2, Value = source.Temperature ?? double.NaN, PlaceholderText = "服务默认值" };
        var tokens = new NumberBox { Header = "最大输出令牌数", Minimum = 1, Maximum = int.MaxValue, Value = source.MaxOutputTokens is int count ? count : double.NaN, PlaceholderText = "服务默认值" };
        var prompt = new TextBox { Header = "提示词", Text = source.Prompt, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 116 };
        var variables = EditorText("可用变量  {{input}} 语音转写   {{selection}} 选中文本   {{clipboard}} 剪贴板", secondary: true);
        var trigger = new ComboBox { Header = "触发方式", HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(trigger, "触发方式");
        trigger.Items.Add("快捷键");
        trigger.Items.Add("句首触发词");
        trigger.SelectedIndex = source.TriggerPrefix.Length > 0 ? 1 : 0;
        var chord = new ShortcutField(source.Shortcut);
        var prefix = new TextBox { Header = "句首触发词", Text = source.TriggerPrefix };

        void ShowTrigger()
        {
            chord.Visibility = trigger.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            prefix.Visibility = trigger.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        trigger.SelectionChanged += (_, _) => ShowTrigger();
        ShowTrigger();

        var parameters = new Expander { Header = "模型参数", HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel { Spacing = 10, Children = { temperature, tokens } } };
        var form = new StackPanel { Spacing = 12, Children = { notice, name, enabled, provider, model, prompt, variables, parameters } };
        if (source.Kind == RoleKind.Custom)
        {
            form.Children.Insert(3, trigger);
            form.Children.Insert(4, chord);
            form.Children.Insert(5, prefix);
        }

        if (source.Kind == RoleKind.Polish)
            form.Children.Insert(3, EditorText("开启后，普通听写优先使用润色角色", secondary: true));

        var dialog = EditorDialog(current is null ? "添加角色" : "编辑角色", form);
        using var testing = new CancellationTokenSource();
        var test = EditorAction("测试此模型", async () =>
        {
            var selected = SelectedProvider();
            if (selected is null || string.IsNullOrWhiteSpace(model.Text))
            {
                EditorNotice(notice, "请选择服务并填写模型名称");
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
                throw new ArgumentException("请填写角色名称和提示词");
            if (SelectedProvider()?.Protocol == ProviderProtocol.Anthropic && nextRole.Temperature is > 1)
                throw new ArgumentException("Anthropic 温度范围为 0 至 1");
            if (enabled.IsOn && (nextRole.ProviderId is null || nextRole.Model.Length == 0))
                throw new ArgumentException("请为启用的角色选择模型服务并填写模型名称");
            if (enabled.IsOn && nextRole.Kind == RoleKind.Custom && nextRole.Shortcut is null && nextRole.TriggerPrefix.Length == 0)
                throw new ArgumentException("请设置快捷键或句首触发词");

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
                throw new ArgumentException("最大输出令牌数必须是正整数");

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
        EditorNotice(notice, "正在测试模型", InfoBarSeverity.Informational);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var client = new ProviderClient(_http);
            await client.CompleteAsync(provider, role,
                "Reply with OK.", Store.Credentials.Get(provider.Id), timeout.Token);
            if (!cancellationToken.IsCancellationRequested) EditorNotice(notice, "模型连接成功", InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (OperationCanceledException) { EditorNotice(notice, "模型服务请求超时"); }
        catch (HttpRequestException) { EditorNotice(notice, "无法连接模型服务"); }
        catch (ProviderException exception) { EditorNotice(notice, exception.Message); }
        catch (ArgumentException exception) { EditorNotice(notice, exception.Message); }
        catch (Exception) { EditorNotice(notice, "无法读取模型服务凭据"); }
        finally
        {
            if (!cancellationToken.IsCancellationRequested) dialog.IsPrimaryButtonEnabled = true;
        }
    }

    private async Task DeleteRoleAsync(RoleSettings role)
    {
        if (!await ConfirmAsync("删除角色", $"删除「{role.Name}」？", "删除")) return;
        try
        {
            SaveSettings(Settings with { Roles = Settings.Roles.Where(item => item.Id != role.Id).ToList() });
            RefreshPage();
        }
        catch (Exception exception) { Inform(exception.Message, InfoBarSeverity.Error); }
    }
}
