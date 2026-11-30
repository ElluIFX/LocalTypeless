using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using LocalTypeless.Core;

namespace LocalTypeless;

internal sealed class SettingsPageRegistry
{
    private readonly List<(string? HeadingKey, FrameworkElement Element)> _sections = [];

    internal SettingsGroup RegisterGroup(string? headingKey = null)
    {
        var group = new SettingsGroup();
        _sections.Add((headingKey, group.Element));
        return group;
    }

    internal void RegisterContent(FrameworkElement element) => _sections.Add((null, element));

    internal ScrollViewer Render()
    {
        var page = new StackPanel
        {
            Spacing = 20,
            Padding = new Thickness(0, 4, 12, 24)
        };
        foreach (var (headingKey, element) in _sections)
        {
            if (headingKey is null)
            {
                page.Children.Add(element);
                continue;
            }

            var heading = new TextBlock { Text = L10n.Get(headingKey), Style = Style("SectionHeadingText") };
            AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
            var section = new StackPanel { Spacing = 12 };
            section.Children.Add(heading);
            section.Children.Add(element);
            page.Children.Add(section);
        }

        return new ScrollViewer
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = page
        };
    }

    internal static TextBlock Description(string? key = null, bool live = false, bool selectable = false)
    {
        var text = new TextBlock
        {
            Style = Style("SettingsDescriptionText"),
            Text = key is null ? string.Empty : L10n.Get(key),
            IsTextSelectionEnabled = selectable
        };
        if (live) AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        return text;
    }

    internal static Button HelpButton(SettingsHelp help)
    {
        var explanation = L10n.Get(help.TextKey);
        TextBlock HelpText() => new() { Text = explanation, TextWrapping = TextWrapping.Wrap, MaxWidth = 260 };

        var button = new Button
        {
            Style = Style("SubtleButtonStyle"),
            Content = new FontIcon { Glyph = "\uE946", FontSize = 16 },
            Width = 36,
            MinHeight = 32,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Flyout = new Flyout { Content = HelpText() }
        };
        AutomationProperties.SetName(button, help.AutomationName);
        ToolTipService.SetToolTip(button, new ToolTip { Content = HelpText() });
        return button;
    }

    internal static Style Style(string key) => (Style)Application.Current.Resources[key];
}

internal sealed class SettingsGroup
{
    internal const double ChoiceWidth = 236;
    private const double HorizontalInset = 16;
    private readonly StackPanel _items = new();
    private readonly List<(FrameworkElement Element, Rectangle? Divider)> _entries = [];
    private readonly bool _nested;

    internal SettingsGroup(string? expanderKey = null)
    {
        _nested = expanderKey is not null;
        if (_nested) _items.Spacing = 2;
        Element = expanderKey is null
            ? new Border { Style = SettingsPageRegistry.Style("SettingsGroupCard"), Child = _items }
            : new Expander
            {
                Header = L10n.Get(expanderKey),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(8, 6, 8, 8),
                Padding = new Thickness(8, 4, 8, 8),
                Content = _items
            };
    }

    internal FrameworkElement Element { get; }

    internal SettingsGroup RegisterExpander(string titleKey)
    {
        var group = new SettingsGroup(titleKey);
        AddEntry(group.Element);
        return group;
    }

    internal void RegisterContent(FrameworkElement element)
    {
        element.Margin = _nested ? new Thickness(0, 4, 0, 4) : new Thickness(HorizontalInset, 8, HorizontalInset, 8);
        AddEntry(element);
    }

    internal RegisteredSettingsRow RegisterRow(SettingsRowDefinition definition)
    {
        var label = new TextBlock
        {
            Style = SettingsPageRegistry.Style("SettingsLabelText"),
            Text = definition.LabelKey is null ? string.Empty : L10n.Get(definition.LabelKey)
        };
        var labels = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(label);
        if (definition.Description is { } description) labels.Children.Add(description);
        else if (definition.DescriptionKey is { } key) labels.Children.Add(SettingsPageRegistry.Description(key));
        foreach (var detail in definition.Details) labels.Children.Add(detail);

        var operation = definition.Control;
        ApplyOperationLayout(operation);
        if (definition.LabelKey is not null) AutomationProperties.SetName(operation, label.Text);
        if (definition.AutomationId is not null) AutomationProperties.SetAutomationId(operation, definition.AutomationId);

        var actions = new Grid { ColumnSpacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var helpWidth = 0d;
        if (definition.Help is { } help)
        {
            var button = SettingsPageRegistry.HelpButton(help);
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            actions.Children.Add(button);
            Grid.SetColumn(operation, 1);
            helpWidth = button.Width + actions.ColumnSpacing;
        }
        actions.Children.Add(operation);

        var row = new Grid
        {
            ColumnSpacing = 14,
            MinHeight = _nested ? 44 : 60,
            Padding = _nested ? new Thickness(0, 6, 0, 6) : new Thickness(HorizontalInset, 12, HorizontalInset, 12)
        };
        var labelColumn = 0;
        if (definition.Icon is { } icon)
        {
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            row.Children.Add(icon);
            labelColumn = 1;
        }
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var actionColumn = new ColumnDefinition { Width = GridLength.Auto };
        row.ColumnDefinitions.Add(actionColumn);
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(labels, labelColumn);
        Grid.SetColumn(actions, labelColumn + 1);
        row.Children.Add(labels);
        row.Children.Add(actions);

        var availableWidth = operation.MaxWidth;
        row.SizeChanged += (_, args) =>
        {
            var width = args.NewSize.Width - row.Padding.Left - row.Padding.Right;
            var preferredWidth = double.IsNaN(operation.Width) ? operation.DesiredSize.Width : operation.Width;
            var stacked = width < Math.Max(288, preferredWidth + helpWidth + 216);
            var controlWidth = Math.Max(operation.MinWidth, width - helpWidth - (labelColumn == 0 ? 0 : 32));
            operation.MaxWidth = Math.Min(availableWidth, controlWidth);
            actionColumn.Width = stacked ? new GridLength(0) : GridLength.Auto;
            Grid.SetColumnSpan(labels, stacked ? 2 : 1);
            Grid.SetColumn(actions, stacked ? labelColumn : labelColumn + 1);
            Grid.SetColumnSpan(actions, stacked ? 2 : 1);
            Grid.SetRow(actions, stacked ? 1 : 0);
            actions.Margin = new Thickness(0, stacked ? 8 : 0, 0, 0);
        };

        AddEntry(row);
        return new RegisteredSettingsRow(row, label);
    }

    private static void ApplyOperationLayout(FrameworkElement operation)
    {
        operation.VerticalAlignment = VerticalAlignment.Center;
        operation.HorizontalAlignment = HorizontalAlignment.Right;
        switch (operation)
        {
            case ToggleSwitch toggle:
                toggle.Style = SettingsPageRegistry.Style("SettingsToggleStyle");
                break;
            case ComboBox choice:
                choice.MinWidth = 0;
                choice.MinHeight = 32;
                choice.Width = ChoiceWidth;
                break;
            case NumberBox number:
                number.MinWidth = 0;
                number.MinHeight = 32;
                number.Width = ChoiceWidth;
                break;
            case ShortcutField shortcut:
                shortcut.MinWidth = 0;
                shortcut.Width = ChoiceWidth;
                break;
            case TextBox textBox:
                textBox.MinWidth = 0;
                textBox.MinHeight = 32;
                textBox.Width = ChoiceWidth;
                break;
        }
    }

    private void AddEntry(FrameworkElement element)
    {
        Rectangle? divider = null;
        if (!_nested && _entries.Count > 0)
        {
            divider = new Rectangle { Style = SettingsPageRegistry.Style("SettingsGroupDivider") };
            _items.Children.Add(divider);
        }
        _items.Children.Add(element);
        _entries.Add((element, divider));
        if (_nested) return;

        element.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => UpdateDividers());
        UpdateDividers();
    }

    private void UpdateDividers()
    {
        var previousVisible = false;
        foreach (var (element, divider) in _entries)
        {
            var visible = element.Visibility == Visibility.Visible;
            if (divider is not null) divider.Visibility = previousVisible && visible ? Visibility.Visible : Visibility.Collapsed;
            previousVisible |= visible;
        }
    }
}

internal sealed record SettingsRowDefinition(string? LabelKey, FrameworkElement Control)
{
    internal string? DescriptionKey { get; init; }
    internal TextBlock? Description { get; init; }
    internal IconElement? Icon { get; init; }
    internal SettingsHelp? Help { get; init; }
    internal string? AutomationId { get; init; }
    internal IReadOnlyList<FrameworkElement> Details { get; init; } = [];
}

internal sealed record SettingsHelp(string TextKey, string AutomationName);

internal sealed record RegisteredSettingsRow(Grid Element, TextBlock Label);
