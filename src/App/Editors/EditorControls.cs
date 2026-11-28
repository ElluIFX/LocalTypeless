using Microsoft.UI.Text;
using OpenTypeless.Core;
using Microsoft.UI.Xaml;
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

    private static Grid EditorRow(string title, string description, params Button[] actions)
    {
        var heading = EditorText(title);
        heading.FontWeight = FontWeights.SemiBold;
        return EditorRow(heading, description, actions);
    }

    private static Grid EditorRow(TextBlock heading, string description, params Button[] actions)
    {
        var names = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(heading);
        if (description.Length > 0) names.Children.Add(EditorText(description, secondary: true));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        foreach (Button action in actions) buttons.Children.Add(action);
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(names);
        row.Children.Add(buttons);
        Grid.SetColumn(buttons, 1);
        return row;
    }

    private static Border EditorCard(UIElement content) => new()
    {
        Style = (Style)Application.Current.Resources["PanelCard"],
        Child = content
    };

    private Button EditorAction(string label, Func<Task> action, bool accent = false, bool inDialog = false)
    {
        var button = new Button { Content = label };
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

    private FrameworkElement EditorSection(string name, Func<Task> add, string addLabel, IEnumerable<FrameworkElement> rows)
    {
        var group = new StackPanel { Spacing = 8 };
        var heading = EditorText(name);
        heading.Style = (Style)Application.Current.Resources["SectionHeadingText"];
        group.Children.Add(EditorRow(heading, "", EditorAction(addLabel, add, accent: true)));
        foreach (FrameworkElement row in rows) group.Children.Add(row);
        return group;
    }

    private ContentDialog EditorDialog(string title, StackPanel fields)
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
            MaxHeight = 480,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Disabled
        });
        return new ContentDialog
        {
            Title = title,
            XamlRoot = DialogRoot,
            RequestedTheme = Layout.RequestedTheme,
            PrimaryButtonText = L10n.Get("Editor.Save"),
            CloseButtonText = L10n.Get("Editor.Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            Content = content
        };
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
