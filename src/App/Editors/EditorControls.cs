using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Text;
using LocalTypeless.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace LocalTypeless;

public sealed partial class MainWindow
{
    private bool _editorPageActionPending;

    private static ScrollViewer EditorPage(StackPanel content)
    {
        content.Padding = new Thickness(0, 4, 12, 24);
        return new()
        {
            Content = content,
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
    }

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

    private enum BadgeTone { Neutral, Accent, Info, Teal, Indigo, Violet, Rose, Warm, Amber, Success, Warning, Error }

    private static readonly BadgeTone[] EditorIconPalette =
    [
        BadgeTone.Info, BadgeTone.Rose, BadgeTone.Teal, BadgeTone.Warm,
        BadgeTone.Indigo, BadgeTone.Amber, BadgeTone.Violet
    ];

    private static BadgeTone NamedEditorIconTone(string name, BadgeTone? previousTone)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(name));
        int index = hash[0] % EditorIconPalette.Length;
        if (EditorIconPalette[index] == previousTone)
            index = (index + 1) % EditorIconPalette.Length;
        return EditorIconPalette[index];
    }

    private static (string Border, string Text, string Icon) BadgeStyleKeys(BadgeTone tone) => tone switch
    {
        BadgeTone.Accent => ("BadgeAccentBorder", "BadgeAccentText", "BadgeAccentIcon"),
        BadgeTone.Info => ("BadgeInfoBorder", "BadgeInfoText", "BadgeInfoIcon"),
        BadgeTone.Teal => ("BadgeTealBorder", "BadgeTealText", "BadgeTealIcon"),
        BadgeTone.Indigo => ("BadgeIndigoBorder", "BadgeIndigoText", "BadgeIndigoIcon"),
        BadgeTone.Violet => ("BadgeVioletBorder", "BadgeVioletText", "BadgeVioletIcon"),
        BadgeTone.Rose => ("BadgeRoseBorder", "BadgeRoseText", "BadgeRoseIcon"),
        BadgeTone.Warm => ("BadgeWarmBorder", "BadgeWarmText", "BadgeWarmIcon"),
        BadgeTone.Amber => ("BadgeAmberBorder", "BadgeAmberText", "BadgeAmberIcon"),
        BadgeTone.Success => ("BadgeSuccessBorder", "BadgeSuccessText", "BadgeSuccessIcon"),
        BadgeTone.Warning => ("BadgeWarningBorder", "BadgeWarningText", "BadgeWarningIcon"),
        BadgeTone.Error => ("BadgeErrorBorder", "BadgeErrorText", "BadgeErrorIcon"),
        _ => ("BadgeNeutralBorder", "BadgeNeutralText", "BadgeNeutralIcon")
    };

    private static Border EditorIconTile(string glyph, BadgeTone tone, double size = 36)
    {
        var keys = BadgeStyleKeys(tone);
        var icon = new FontIcon
        {
            Glyph = glyph,
            Style = (Style)Application.Current.Resources[keys.Icon],
            FontSize = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        return new Border
        {
            Style = (Style)Application.Current.Resources[keys.Border],
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = icon
        };
    }

    private static StackPanel EditorMetaItem(string glyph, string text, bool ellipsis = false, string? tooltip = null)
    {
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["SecondaryIconStyle"]
        };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        var label = new TextBlock
        {
            Text = text,
            Style = (Style)Application.Current.Resources["SettingsDescriptionText"],
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = ellipsis ? TextWrapping.NoWrap : TextWrapping.Wrap,
            TextTrimming = ellipsis ? TextTrimming.CharacterEllipsis : TextTrimming.None
        };
        var item = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { icon, label }
        };
        if (!string.IsNullOrWhiteSpace(tooltip)) ToolTipService.SetToolTip(item, tooltip);
        return item;
    }

    private static Border EditorBadge(string text, BadgeTone tone = BadgeTone.Neutral, string? glyph = null)
    {
        var keys = BadgeStyleKeys(tone);
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (glyph is not null)
        {
            content.Children.Add(new FontIcon
            {
                Glyph = glyph,
                Style = (Style)Application.Current.Resources[keys.Icon],
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        content.Children.Add(new TextBlock
        {
            Text = text,
            Style = (Style)Application.Current.Resources[keys.Text]
        });
        return new Border
        {
            Style = (Style)Application.Current.Resources[keys.Border],
            Child = content
        };
    }

    private static void ApplyBadgeTone(Border badge, BadgeTone tone, string text, string? glyph = null)
    {
        var keys = BadgeStyleKeys(tone);
        badge.Style = (Style)Application.Current.Resources[keys.Border];
        if (badge.Child is not StackPanel content) return;
        foreach (var child in content.Children)
        {
            if (child is FontIcon icon)
            {
                icon.Style = (Style)Application.Current.Resources[keys.Icon];
                if (glyph is not null) icon.Glyph = glyph;
                icon.Visibility = glyph is null && string.IsNullOrEmpty(icon.Glyph) ? Visibility.Collapsed : Visibility.Visible;
            }
            else if (child is TextBlock label)
            {
                label.Style = (Style)Application.Current.Resources[keys.Text];
                label.Text = text;
            }
        }
    }

    private static FrameworkElement EditorEmptyCard(string glyph, string title, string description, Control? action = null)
    {
        var body = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 460,
            Spacing = 8,
            Padding = new Thickness(0, 16, 0, 16),
            Children =
            {
                new FontIcon
                {
                    Glyph = glyph,
                    FontSize = 32,
                    Style = (Style)Application.Current.Resources["SignalIconStyle"],
                    HorizontalAlignment = HorizontalAlignment.Center
                },
                new TextBlock
                {
                    Text = title,
                    Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap
                },
                new TextBlock
                {
                    Text = description,
                    Style = (Style)Application.Current.Resources["SecondaryText"],
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap
                }
            }
        };
        if (action is not null)
        {
            action.HorizontalAlignment = HorizontalAlignment.Center;
            action.Margin = new Thickness(0, 8, 0, 0);
            body.Children.Add(action);
        }
        return EditorCard(body);
    }

    private static Viewbox EditorBrandMark(double size = 48)
    {
        var canvas = new Canvas { Width = 128, Height = 128 };
        canvas.Children.Add(new Border
        {
            Width = 120,
            Height = 120,
            CornerRadius = new CornerRadius(30),
            Style = (Style)Application.Current.Resources["BrandMarkTileStyle"]
        });
        Canvas.SetLeft(canvas.Children[0], 4);
        Canvas.SetTop(canvas.Children[0], 4);
        var barStyle = (Style)Application.Current.Resources["BrandMarkBarStyle"];
        (double x, double top, double bottom)[] bars =
            [(24, 55, 73), (38, 41, 87), (53, 27, 101), (68, 36, 92), (83, 47, 81), (97, 54, 74)];
        foreach (var (x, top, bottom) in bars)
        {
            var bar = new Border
            {
                Width = 8,
                Height = bottom - top,
                CornerRadius = new CornerRadius(4),
                Style = barStyle
            };
            Canvas.SetLeft(bar, x);
            Canvas.SetTop(bar, top);
            canvas.Children.Add(bar);
        }
        return new Viewbox
        {
            Width = size,
            Height = size,
            Child = canvas,
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    private Button EditorAction(string label, Func<Task> action, bool accent = false, bool inDialog = false,
        string? glyph = null, bool enabled = true)
    {
        var button = glyph is null ? new Button { Content = label } : EditorIconButton(label, glyph);
        button.IsEnabled = enabled;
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

    private static Button EditorIconButton(string label, string glyph)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 15 },
            Padding = new Thickness(8, 5, 8, 5),
            MinWidth = 34
        };
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
        return button;
    }

    private Button DuplicateEditorAction(Action duplicate) => EditorAction(L10n.Get("Editor.Duplicate"), () =>
    {
        duplicate();
        return Task.CompletedTask;
    }, glyph: "\uE8C8");

    private static string DuplicateEditorName(string name, IEnumerable<string> existingNames)
    {
        var used = existingNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var copy = L10n.Get("Editor.DuplicateName", name);
        for (var number = 2; used.Contains(copy); number++)
            copy = L10n.Get("Editor.NumberedDuplicateName", name, number);
        return copy;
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

    private FrameworkElement EditorSection(string name, Func<Task> add, string addLabel, IEnumerable<FrameworkElement> rows,
        string? description = null)
    {
        var group = new StackPanel { Spacing = 12 };
        var heading = EditorText(name);
        heading.Style = (Style)Application.Current.Resources["SectionHeadingText"];
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        var header = new StackPanel { Spacing = 4 };
        header.Children.Add(heading);
        if (!string.IsNullOrWhiteSpace(description))
            header.Children.Add(EditorText(description, secondary: true));

        var headerRow = new Grid { ColumnSpacing = 12 };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerRow.Children.Add(header);
        var button = EditorAction(addLabel, add, accent: true);
        button.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(button, 1);
        headerRow.Children.Add(button);
        group.Children.Add(headerRow);
        foreach (FrameworkElement row in rows) group.Children.Add(row);
        return group;
    }

    private static Border EditorDialogSection(string glyph, BadgeTone tone, string title, params UIElement[] children)
    {
        var heading = EditorText(title);
        heading.Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"];
        heading.VerticalAlignment = VerticalAlignment.Center;
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { EditorIconTile(glyph, tone, size: 24), heading }
        };
        var body = new StackPanel { Spacing = 12, Children = { header } };
        foreach (var child in children) body.Children.Add(child);
        return new Border
        {
            Style = (Style)Application.Current.Resources["SubtleTile"],
            Padding = new Thickness(16, 14, 16, 16),
            Child = body
        };
    }

    private ContentDialog EditorDialog(string title, StackPanel fields, double width = 680)
    {
        var content = new StackPanel { Spacing = 10 };
        if (fields.Children.FirstOrDefault() is InfoBar notice)
        {
            fields.Children.RemoveAt(0);
            content.Children.Add(notice);
        }

        fields.Padding = new Thickness(0, 2, 12, 4);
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
