using System.Globalization;
using System.Net.Http;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using LocalTypeless.Core;

namespace LocalTypeless;

public sealed partial class MainWindow
{
    private UIElement BuildRoles()
    {
        var content = new StackPanel { Spacing = 18 };
        if (Settings.Providers.Count == 0)
        {
            var manage = new Button { Content = L10n.Get("Settings.GoToServicesAction") };
            manage.Click += (_, _) => ShowDestination(Destination.Services);
            content.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Informational,
                Message = L10n.Get("Editor.NoProviders"),
                ActionButton = manage
            });
        }

        var builtIn = Settings.Roles.Where(role => role.Kind == RoleKind.Polish).ToArray();
        var custom = Settings.Roles.Where(role => role.Kind != RoleKind.Polish).ToArray();
        var providers = new Dictionary<Guid, (ProviderSettings Provider, BadgeTone IconTone)>();
        foreach (var provider in ProvidersWithIconTones())
            providers.TryAdd(provider.Provider.Id, provider);

        if (builtIn.Length > 0)
        {
            var section = new StackPanel { Spacing = 10 };
            var heading = EditorText(L10n.Get("Editor.RoleSectionBuiltIn"));
            heading.Style = (Style)Application.Current.Resources["SectionHeadingText"];
            AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
            section.Children.Add(heading);
            foreach (var role in builtIn) section.Children.Add(RoleRow(role, BadgeTone.Accent, providers));
            content.Children.Add(section);
        }

        var customSection = new StackPanel { Spacing = 10 };
        var customHeading = EditorText(L10n.Get("Editor.RoleSectionCustom"));
        customHeading.Style = (Style)Application.Current.Resources["SectionHeadingText"];
        AutomationProperties.SetHeadingLevel(customHeading, AutomationHeadingLevel.Level2);
        customSection.Children.Add(customHeading);
        if (custom.Length == 0)
        {
            customSection.Children.Add(EditorEmptyCard(
                "\uE716",
                L10n.Get("Editor.RoleSectionCustom"),
                L10n.Get("Editor.NoCustomRoles"),
                EditorAction(L10n.Get("Editor.AddRole"), () => EditRoleAsync(null), accent: true)));
        }
        else
        {
            BadgeTone? previousIconTone = null;
            foreach (var role in custom)
            {
                var iconTone = NamedEditorIconTone(role.Name, previousIconTone);
                customSection.Children.Add(RoleRow(role, iconTone, providers));
                previousIconTone = iconTone;
            }
        }
        content.Children.Add(customSection);
        return EditorPage(content);
    }

    private FrameworkElement RoleRow(RoleSettings role, BadgeTone iconTone,
        IReadOnlyDictionary<Guid, (ProviderSettings Provider, BadgeTone IconTone)> providers)
    {
        var (service, providerTone) = role.ProviderId is Guid providerId ? providers.GetValueOrDefault(providerId) : default;
        var provider = string.IsNullOrWhiteSpace(service?.Model) ? null : service;
        var isBuiltIn = role.Kind == RoleKind.Polish;

        var iconTile = EditorIconTile(isBuiltIn ? "\uE734" : "\uE716", iconTone);

        var title = EditorText(role.Name);
        title.Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"];
        title.VerticalAlignment = VerticalAlignment.Center;
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleRow.Children.Add(title);
        titleRow.Children.Add(isBuiltIn
            ? EditorBadge(L10n.Get("Editor.BuiltInRoleTag"), BadgeTone.Accent)
            : EditorBadge(L10n.Get("Editor.CustomRoleTag"), BadgeTone.Info));
        if (provider is null)
            titleRow.Children.Add(EditorBadge(L10n.Get("Editor.NoModel"), BadgeTone.Warning, "\uE7BA"));

        var infoStack = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        infoStack.Children.Add(titleRow);

        var metaRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (role.Kind == RoleKind.Custom)
        {
            if (role.Shortcut is { } shortcut)
            {
                var shortcutTone = provider is not null && providerTone == BadgeTone.Violet ? BadgeTone.Amber : BadgeTone.Violet;
                metaRow.Children.Add(EditorBadge(shortcut.ToString(), shortcutTone, "\uE765"));
                metaRow.Children.Add(EditorBadge(TriggerModeLabel(shortcut.Mode), BadgeTone.Info));
            }
            if (role.TriggerPrefix.Length > 0)
            {
                var prefixBadge = EditorBadge(role.TriggerPrefix, BadgeTone.Teal, "\uE720");
                ToolTipService.SetToolTip(prefixBadge, L10n.Get("Editor.SpokenPrefix"));
                metaRow.Children.Add(prefixBadge);
            }
            if (role.Shortcut is null && role.TriggerPrefix.Length == 0)
                metaRow.Children.Add(EditorBadge(L10n.Get("Editor.TriggerUnset"), BadgeTone.Warning, "\uE7BA"));
        }
        if (provider is not null)
        {
            var providerBadge = EditorBadge(provider.Name, providerTone, "\uE909");
            ToolTipService.SetToolTip(providerBadge, provider.Model);
            metaRow.Children.Add(providerBadge);
        }
        if (metaRow.Children.Count > 0) infoStack.Children.Add(metaRow);

        var enabled = EditorToggle(L10n.Get("Editor.EnableNamed", role.Name), role.Enabled, value =>
        {
            var updated = role with { Enabled = value };
            SaveRole(updated);
            role = updated;
        });
        var edit = EditorAction(L10n.Get("Editor.Edit"), () => EditRoleAsync(role), glyph: "\uE713");
        var actions = new List<Control> { enabled, edit, DuplicateEditorAction(() => DuplicateRole(role)) };
        if (isBuiltIn)
            actions.Add(EditorAction(L10n.Get("Editor.ResetRole"), () => ResetPolishRoleAsync(role), glyph: "\uE72C"));
        else if (role.Kind == RoleKind.Custom)
            actions.Add(EditorAction(L10n.Get("Editor.Delete"), () => DeleteRoleAsync(role), glyph: "\uE74D"));

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        foreach (var action in actions) buttons.Children.Add(action);
        var row = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.RowDefinitions.Add(new() { Height = GridLength.Auto });
        row.RowDefinitions.Add(new() { Height = GridLength.Auto });
        row.Children.Add(iconTile);
        row.Children.Add(infoStack);
        row.Children.Add(buttons);
        Grid.SetColumn(infoStack, 1);
        Grid.SetColumn(buttons, 2);
        row.SizeChanged += (_, _) =>
        {
            metaRow.Orientation = row.ActualWidth < 600 ? Orientation.Vertical : Orientation.Horizontal;
            bool stacked = row.ActualWidth - buttons.ActualWidth < 220;
            int actionRow = stacked ? 1 : 0;
            if (Grid.GetRow(buttons) == actionRow) return;
            Grid.SetColumnSpan(infoStack, stacked ? 2 : 1);
            Grid.SetColumn(buttons, stacked ? 1 : 2);
            Grid.SetColumnSpan(buttons, stacked ? 2 : 1);
            Grid.SetRow(buttons, actionRow);
        };
        return EditorCard(row);
    }

    private static string TriggerModeLabel(TriggerMode mode) => L10n.Get(mode switch
    {
        TriggerMode.Hold => "Editor.Hold",
        TriggerMode.Hybrid => "Editor.Hybrid",
        _ => "Editor.Toggle"
    });

    private async Task EditRoleAsync(RoleSettings? current)
    {
        var source = current ?? new RoleSettings { Enabled = false, Prompt = "" };
        var providers = Settings.Providers.ToArray();
        bool custom = source.Kind == RoleKind.Custom;
        var notice = new InfoBar { IsClosable = true };
        var name = new TextBox { Header = L10n.Get("Editor.RoleName"), Text = source.Name, IsReadOnly = !custom };
        var provider = new ComboBox { Header = L10n.Get("Editor.Providers"), HorizontalAlignment = HorizontalAlignment.Stretch };
        provider.Items.Add(L10n.Get("Editor.NoSelection"));
        foreach (var item in providers)
            provider.Items.Add(string.IsNullOrWhiteSpace(item.Model) ? item.Name : $"{item.Name} · {item.Model}");
        provider.SelectedIndex = Array.FindIndex(providers, item => item.Id == source.ProviderId) + 1;
        var prompt = EditorMultiline("Prompt", source.Prompt);
        prompt.Header = null;
        prompt.PlaceholderText = L10n.Get("Editor.PromptPlaceholder");
        AutomationProperties.SetName(prompt, L10n.Get("Editor.Prompt"));
        prompt.VerticalAlignment = VerticalAlignment.Stretch;
        var variables = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        variables.RowDefinitions.Add(new() { Height = GridLength.Auto });
        variables.RowDefinitions.Add(new() { Height = GridLength.Auto });
        foreach (var (variable, description) in new[]
        {
            ("{{input}}", "Editor.VariableInputHelp"), ("{{selection}}", "Editor.VariableSelectionHelp"),
            ("{{clipboard}}", "Editor.VariableClipboardHelp"), ("{{hotword}}", "Editor.VariableHotwordHelp")
        })
        {
            var insert = new Button { Content = variable };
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
            var perRow = args.NewSize.Width < 400 ? 2 : 4;
            for (int index = 0; index < variables.Children.Count; index++)
            {
                var button = (Button)variables.Children[index];
                Grid.SetColumn(button, index % perRow);
                Grid.SetRow(button, index / perRow);
            }
        };
        var chord = new ShortcutField(source.Shortcut);
        var prefix = new TextBox
        {
            Header = L10n.Get("Editor.SpokenPrefix"),
            Text = source.TriggerPrefix,
            PlaceholderText = L10n.Get("Editor.SpokenPrefixPlaceholder")
        };
        var triggers = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                EditorText(L10n.Get("Editor.Chord")),
                chord,
                prefix
            }
        };

        var identityItems = new List<UIElement> { name };
        if (!custom)
        {
            var builtInHelp = EditorText(L10n.Get("Editor.BuiltInNameReadOnlyHelp"), secondary: true);
            builtInHelp.Style = (Style)Application.Current.Resources["SettingsDescriptionText"];
            identityItems.Add(builtInHelp);
        }
        identityItems.Add(provider);
        var identityCard = EditorDialogSection(
            custom ? "\uE716" : "\uE734",
            custom ? BadgeTone.Info : BadgeTone.Accent,
            L10n.Get("Editor.SectionIdentity"),
            identityItems.ToArray());

        var fields = new StackPanel { Spacing = 12, Children = { identityCard } };
        if (custom)
        {
            fields.Children.Add(EditorDialogSection(
                "\uE765", BadgeTone.Teal, L10n.Get("Editor.Trigger"),
                triggers));
        }

        var variablesHeading = EditorText(L10n.Get("Editor.VariablesLabel"), secondary: true);
        variablesHeading.Style = (Style)Application.Current.Resources["SettingsDescriptionText"];
        var variablesPanel = new StackPanel { Spacing = 6, Children = { variablesHeading, variables } };
        var editorBody = new Grid { RowSpacing = 12 };
        editorBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        editorBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        editorBody.Children.Add(prompt);
        editorBody.Children.Add(variablesPanel);
        Grid.SetRow(variablesPanel, 1);

        var promptCardTitle = EditorText(L10n.Get("Editor.SectionPrompt"));
        promptCardTitle.Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"];
        promptCardTitle.VerticalAlignment = VerticalAlignment.Center;
        var promptCardHeaderLeft = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { EditorIconTile("\uE8BD", BadgeTone.Accent, size: 24), promptCardTitle }
        };
        var modeIcon = new FontIcon { Glyph = "\uE945", FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAccessibilityView(modeIcon, AccessibilityView.Raw);
        var modeLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var promptModeButton = new Button
        {
            Padding = new Thickness(10, 5, 10, 5),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { modeIcon, modeLabel } }
        };
        var promptHeader = new Grid { ColumnSpacing = 8 };
        promptHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        promptHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        promptHeader.Children.Add(promptCardHeaderLeft);
        promptHeader.Children.Add(promptModeButton);
        Grid.SetColumn(promptModeButton, 1);

        var optimizeBadge = EditorBadge(L10n.Get("Editor.PromptOptimizeHint"), BadgeTone.Info, "\uE70F");
        optimizeBadge.HorizontalAlignment = HorizontalAlignment.Left;

        var genProvider = new ComboBox { Header = L10n.Get("Editor.PromptGenService"), HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var item in providers)
            genProvider.Items.Add(string.IsNullOrWhiteSpace(item.Model) ? item.Name : $"{item.Name} ({item.Model})");
        if (providers.Length > 0)
            genProvider.SelectedIndex = Math.Max(0, Array.FindIndex(providers, item => item.Id == source.ProviderId));

        var genLanguage = new ComboBox { Header = L10n.Get("Editor.PromptGenLanguage"), HorizontalAlignment = HorizontalAlignment.Stretch };
        genLanguage.Items.Add(L10n.Get("Editor.PromptGenLangChinese"));
        genLanguage.Items.Add(L10n.Get("Editor.PromptGenLangEnglish"));
        genLanguage.SelectedIndex = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? 0 : 1;

        var genOptionsRow = new Grid { ColumnSpacing = 12 };
        genOptionsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        genOptionsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        genOptionsRow.Children.Add(genProvider);
        genOptionsRow.Children.Add(genLanguage);
        Grid.SetColumn(genLanguage, 1);

        var genGoal = new TextBox
        {
            Header = L10n.Get("Editor.PromptGenGoal"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        ScrollViewer.SetVerticalScrollBarVisibility(genGoal, ScrollBarVisibility.Auto);

        var genSpinner = new ProgressRing { Width = 16, Height = 16, IsActive = false };
        var genWorkingLabel = EditorText(L10n.Get("Editor.PromptGenWorking"), secondary: true);
        genWorkingLabel.Style = (Style)Application.Current.Resources["SettingsDescriptionText"];
        genWorkingLabel.VerticalAlignment = VerticalAlignment.Center;
        var genProgress = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Children = { genSpinner, genWorkingLabel }
        };

        var genCancelButton = new Button { Content = L10n.Get("Editor.Cancel") };
        var genRunButton = new Button { Content = L10n.Get("Editor.PromptGenStart") };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentBtnStyle))
            genRunButton.Style = (Style)accentBtnStyle;
        var genButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { genCancelButton, genRunButton }
        };
        var genFooter = new Grid { ColumnSpacing = 8 };
        genFooter.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        genFooter.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        genFooter.Children.Add(genProgress);
        genFooter.Children.Add(genButtons);
        Grid.SetColumn(genButtons, 1);

        var generatorBody = new Grid { RowSpacing = 12, Visibility = Visibility.Collapsed };
        generatorBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        generatorBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        generatorBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        generatorBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        generatorBody.Children.Add(optimizeBadge);
        generatorBody.Children.Add(genOptionsRow);
        generatorBody.Children.Add(genGoal);
        generatorBody.Children.Add(genFooter);
        Grid.SetRow(genOptionsRow, 1);
        Grid.SetRow(genGoal, 2);
        Grid.SetRow(genFooter, 3);

        var promptStage = new Grid { Height = 388 };
        promptStage.Children.Add(editorBody);
        promptStage.Children.Add(generatorBody);

        var promptCardBody = new StackPanel { Spacing = 12, Children = { promptHeader, promptStage } };
        var promptCard = new Border
        {
            Style = (Style)Application.Current.Resources["SubtleTile"],
            Padding = new Thickness(16, 14, 16, 16),
            Child = promptCardBody
        };

        var columns = new Grid { ColumnSpacing = 16, RowSpacing = 14, Children = { fields, promptCard } };
        columns.ColumnDefinitions.Add(new() { Width = new GridLength(2, GridUnitType.Star) });
        var promptColumn = new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) };
        columns.ColumnDefinitions.Add(promptColumn);
        columns.RowDefinitions.Add(new() { Height = GridLength.Auto });
        columns.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Grid.SetColumn(promptCard, 1);
        columns.SizeChanged += (_, args) =>
        {
            var stacked = args.NewSize.Width < 680;
            columns.ColumnSpacing = stacked ? 0 : 16;
            promptColumn.Width = stacked ? new GridLength(0) : new GridLength(3, GridUnitType.Star);
            Grid.SetColumn(promptCard, stacked ? 0 : 1);
            Grid.SetRow(promptCard, stacked ? 1 : 0);
        };
        var form = new StackPanel { Children = { notice, columns } };
        var dialog = EditorDialog(current is null ? L10n.Get("Editor.AddRole") : L10n.Get("Editor.EditRole"), form, width: 860);

        var inGeneratorMode = false;
        CancellationTokenSource? genCts = null;
        dialog.Closed += (_, _) => genCts?.Cancel();

        void RefreshPromptModeUi()
        {
            var hasExisting = !string.IsNullOrWhiteSpace(prompt.Text);
            if (!inGeneratorMode)
            {
                promptCardTitle.Text = L10n.Get("Editor.SectionPrompt");
                modeIcon.Glyph = "\uE945";
                modeLabel.Text = L10n.Get(hasExisting ? "Editor.OptimizePrompt" : "Editor.GeneratePrompt");
                editorBody.Visibility = Visibility.Visible;
                generatorBody.Visibility = Visibility.Collapsed;
            }
            else
            {
                promptCardTitle.Text = L10n.Get(hasExisting ? "Editor.OptimizePrompt" : "Editor.GeneratePrompt");
                modeIcon.Glyph = "\uE72B";
                modeLabel.Text = L10n.Get("Editor.BackToPromptEditor");
                optimizeBadge.Visibility = hasExisting ? Visibility.Visible : Visibility.Collapsed;
                genGoal.PlaceholderText = L10n.Get(hasExisting ? "Editor.PromptOptGoalPlaceholder" : "Editor.PromptGenGoalPlaceholder");
                genRunButton.Content = L10n.Get(hasExisting ? "Editor.PromptOptStart" : "Editor.PromptGenStart");
                if (providers.Length > 0 && provider.SelectedIndex > 0 && genProvider.SelectedIndex < 0)
                    genProvider.SelectedIndex = provider.SelectedIndex - 1;
                editorBody.Visibility = Visibility.Collapsed;
                generatorBody.Visibility = Visibility.Visible;
            }
        }
        RefreshPromptModeUi();
        prompt.TextChanged += (_, _) => { if (!inGeneratorMode) RefreshPromptModeUi(); };

        promptModeButton.Click += (_, _) =>
        {
            if (genCts is not null) return;
            if (!inGeneratorMode && providers.Length == 0)
            {
                EditorNotice(notice, L10n.Get("Editor.PromptGenNoService"), InfoBarSeverity.Warning);
                return;
            }
            if (!inGeneratorMode && provider.SelectedIndex > 0)
                genProvider.SelectedIndex = provider.SelectedIndex - 1;
            inGeneratorMode = !inGeneratorMode;
            RefreshPromptModeUi();
        };

        genCancelButton.Click += (_, _) =>
        {
            if (genCts is not null)
            {
                genCts.Cancel();
                return;
            }
            inGeneratorMode = false;
            RefreshPromptModeUi();
        };

        genRunButton.Click += async (_, _) =>
        {
            if (genCts is not null) return;
            if (providers.Length == 0 || genProvider.SelectedIndex < 0 || genProvider.SelectedIndex >= providers.Length)
            {
                EditorNotice(notice, L10n.Get("Editor.PromptGenNoService"), InfoBarSeverity.Warning);
                return;
            }
            var description = genGoal.Text.Trim();
            if (description.Length == 0)
            {
                EditorNotice(notice, L10n.Get("Core.PromptDescriptionRequired"), InfoBarSeverity.Warning);
                return;
            }
            var selectedService = providers[genProvider.SelectedIndex];
            var language = genLanguage.SelectedIndex == 1 ? PromptLanguage.English : PromptLanguage.Chinese;
            var existingPrompt = string.IsNullOrWhiteSpace(prompt.Text) ? null : prompt.Text.ReplaceLineEndings("\n");
            var request = new PromptGenerationRequest(
                custom ? name.Text.Trim() : source.Name,
                !custom,
                description,
                language,
                existingPrompt);

            using var localCts = new CancellationTokenSource();
            genCts = localCts;
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(localCts.Token);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(120));

            notice.IsOpen = false;
            genProgress.Visibility = Visibility.Visible;
            genSpinner.IsActive = true;
            genProvider.IsEnabled = genLanguage.IsEnabled = genGoal.IsEnabled = genRunButton.IsEnabled = promptModeButton.IsEnabled = false;
            dialog.IsPrimaryButtonEnabled = false;
            try
            {
                var apiKey = Store.Credentials.Get(selectedService.CredentialKey);
                var generated = await new PromptGenerator(_provider).GenerateAsync(selectedService, request, apiKey, timeoutCts.Token);
                if (!localCts.IsCancellationRequested)
                {
                    prompt.Text = generated.ReplaceLineEndings(Environment.NewLine);
                    genGoal.Text = "";
                    inGeneratorMode = false;
                    RefreshPromptModeUi();
                    EditorNotice(notice, L10n.Get("Editor.PromptGenSuccess"), InfoBarSeverity.Success);
                }
            }
            catch (OperationCanceledException) when (localCts.IsCancellationRequested) { }
            catch (OperationCanceledException) { EditorNotice(notice, L10n.Get("Editor.Timeout")); }
            catch (HttpRequestException) { EditorNotice(notice, L10n.Get("Editor.ConnectionFailed")); }
            catch (ProviderException exception) { EditorNotice(notice, exception.Message); }
            catch (ArgumentException exception) { EditorNotice(notice, exception.Message); }
            catch (Exception) { EditorNotice(notice, L10n.Get("Editor.CredentialsReadFailed")); }
            finally
            {
                genCts = null;
                genSpinner.IsActive = false;
                genProgress.Visibility = Visibility.Collapsed;
                genProvider.IsEnabled = genLanguage.IsEnabled = genGoal.IsEnabled = genRunButton.IsEnabled = promptModeButton.IsEnabled = true;
                dialog.IsPrimaryButtonEnabled = true;
            }
        };
        EditorSave(dialog, notice, () =>
        {
            var service = provider.SelectedIndex > 0 ? providers[provider.SelectedIndex - 1] : null;
            var nextRole = source with
            {
                Name = custom ? name.Text.Trim() : source.Name,
                Prompt = prompt.Text.ReplaceLineEndings("\n"),
                ProviderId = service?.Id,
                Shortcut = custom ? chord.Value : null,
                TriggerPrefix = custom ? prefix.Text.Trim() : ""
            };
            if (nextRole.Name.Length == 0 || string.IsNullOrWhiteSpace(nextRole.Prompt))
                throw new ArgumentException(L10n.Get("Editor.RoleNameAndPrompt"));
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

    private void DuplicateRole(RoleSettings role)
    {
        SaveRole(role with
        {
            Id = Guid.NewGuid(),
            Name = DuplicateEditorName(role.Name, Settings.Roles.Select(item => item.Name)),
            Kind = RoleKind.Custom,
            Enabled = false,
            Shortcut = null,
            TriggerPrefix = ""
        });
        RefreshPage();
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
