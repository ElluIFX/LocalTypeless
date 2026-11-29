using Microsoft.UI.Text;
using OpenTypeless.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OpenTypeless;

public sealed partial class MainWindow
{
    private bool _editorPageActionPending;

    private static ScrollViewer EditorPage(StackPanel content) => new()
    {
        Content = content,
        HorizontalScrollMode = ScrollMode.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    private static TextBlock EditorText(string value, bool secondary = false)
    {
        var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
        if (secondary)
            text.Style = (Style)Application.Current.Resources["SecondaryText"];
        return text;
    }

    private static TextBox EditorMultiline(string label, string text)
    {
        var field = new TextBox
        {
            Header = L10n.Get("Editor." + label),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap
        };
        // WinUI filters line breaks when Text is assigned in single-line mode.
        field.Text = text.ReplaceLineEndings(Environment.NewLine);
        ScrollViewer.SetVerticalScrollBarVisibility(field, ScrollBarVisibility.Auto);
        return field;
    }

    private static Grid EditorRow(string title, string description, params Control[] actions)
    {
        var heading = EditorText(title);
        heading.FontWeight = FontWeights.SemiBold;
        return EditorRow(heading, description, actions);
    }

    private static Grid EditorRow(TextBlock heading, string description, params Control[] actions)
    {
        var names = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(heading);
        if (description.Length > 0) names.Children.Add(EditorText(description, secondary: true));

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right
        };
        foreach (Control action in actions) buttons.Children.Add(action);
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(names);
        row.Children.Add(buttons);
        Grid.SetColumn(buttons, 1);
        if (actions is [ToggleSwitch, ..])
        {
            row.RowDefinitions.Add(new() { Height = GridLength.Auto });
            row.RowDefinitions.Add(new() { Height = GridLength.Auto });
            row.SizeChanged += (_, _) => ArrangeActions();
            buttons.SizeChanged += (_, _) => ArrangeActions();
        }
        return row;

        void ArrangeActions()
        {
            bool stacked = row.ActualWidth - buttons.ActualWidth < 120;
            int actionRow = stacked ? 1 : 0;
            if (Grid.GetRow(buttons) == actionRow) return;
            row.RowSpacing = stacked ? 8 : 0;
            Grid.SetColumnSpan(names, stacked ? 2 : 1);
            Grid.SetColumn(buttons, stacked ? 0 : 1);
            Grid.SetColumnSpan(buttons, stacked ? 2 : 1);
            Grid.SetRow(buttons, actionRow);
        }
    }

    private static Border EditorCard(UIElement content) => new()
    {
        Style = (Style)Application.Current.Resources["PanelCard"],
        Child = content
    };

    private Button EditorAction(string label, Func<Task> action, bool accent = false, bool inDialog = false,
        string? glyph = null, bool enabled = true)
    {
        var button = new Button { Content = label, IsEnabled = enabled };
        if (glyph is not null)
        {
            button.Content = new FontIcon { Glyph = glyph, FontSize = 15 };
            button.Padding = new Thickness(8, 5, 8, 5);
            button.MinWidth = 34;
            AutomationProperties.SetName(button, label);
            ToolTipService.SetToolTip(button, label);
        }
        if (accent && Application.Current.Resources.TryGetValue("AccentButtonStyle", out var style))
            button.Style = (Style)style;
        button.Click += async (_, _) =>
        {
            if (!inDialog && _editorPageActionPending) return;
            if (!inDialog) _editorPageActionPending = true;
            try { await action(); }
            catch (Exception exception) { Inform(exception.Message, InfoBarSeverity.Error); }
            finally { if (!inDialog) _editorPageActionPending = false; }
        };
        return button;
    }

    private ToggleSwitch EditorToggle(string label, bool saved, Action<bool> save)
    {
        var toggle = new ToggleSwitch
        {
            Style = (Style)Application.Current.Resources["SettingsToggleStyle"],
            IsOn = saved
        };
        AutomationProperties.SetName(toggle, label);
        ToolTipService.SetToolTip(toggle, label);
        toggle.Toggled += (_, _) =>
        {
            bool enabled = toggle.IsOn;
            if (enabled == saved) return;
            if (_editorPageActionPending)
            {
                toggle.IsOn = saved;
                return;
            }
            try
            {
                save(enabled);
                saved = enabled;
                Inform("");
            }
            catch (Exception exception)
            {
                toggle.IsOn = saved;
                Inform(exception.Message, InfoBarSeverity.Error);
            }
        };
        return toggle;
    }

    private FrameworkElement EditorSection(string name, Func<Task> add, string addLabel, IEnumerable<FrameworkElement> rows)
    {
        var group = new StackPanel { Spacing = 8 };
        var heading = EditorText(name);
        heading.Style = (Style)Application.Current.Resources["SectionHeadingText"];
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        group.Children.Add(EditorRow(heading, "", EditorAction(addLabel, add, accent: true)));
        foreach (FrameworkElement row in rows) group.Children.Add(row);
        return group;
    }

    private ContentDialog EditorDialog(string title, StackPanel fields, double width = 680)
    {
        var content = new StackPanel { Spacing = 8 };
        if (fields.Children.FirstOrDefault() is InfoBar notice)
        {
            fields.Children.RemoveAt(0);
            content.Children.Add(notice);
        }

        content.Children.Add(new ScrollViewer
        {
            Content = fields,
            MaxHeight = Math.Clamp(DialogRoot.Size.Height - 226, 160, 600),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        });
        var dialog = new ContentDialog
        {
            Title = title,
            XamlRoot = DialogRoot,
            RequestedTheme = Layout.RequestedTheme,
            PrimaryButtonText = L10n.Get("Editor.Save"),
            CloseButtonText = L10n.Get("Editor.Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            Content = content
        };
        double available = Math.Max(320, DialogRoot.Size.Width - 48);
        double fixedWidth = Math.Min(width, available);
        dialog.Resources["ContentDialogMinWidth"] = fixedWidth;
        dialog.Resources["ContentDialogMaxWidth"] = fixedWidth;
        return dialog;
    }

    private static void EditorNotice(InfoBar notice, string message, InfoBarSeverity severity = InfoBarSeverity.Error)
    {
        notice.Message = message;
        notice.Severity = severity;
        notice.IsOpen = true;
    }

    private static void EditorSave(ContentDialog dialog, InfoBar notice, Action save)
    {
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try { save(); }
            catch (Exception exception)
            {
                args.Cancel = true;
                EditorNotice(notice, exception.Message);
            }
        };
    }
}
