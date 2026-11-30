using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using LocalTypeless.Core;
using Windows.System;

namespace LocalTypeless;

public sealed partial class MainWindow
{
    private sealed class VocabularyRowState(VocabularyEntry entry)
    {
        public VocabularyEntry Entry { get; set; } = entry;
        public TranslateTransform Transform { get; } = new();
        public Storyboard? SlideAnimation { get; set; }
        public double TargetY { get; set; }
    }

    private UIElement BuildWords()
    {
        var page = new StackPanel { Spacing = 24 };
        var terms = Settings.Vocabulary.Where(entry => entry.Kind == VocabularyEntryKind.Term).ToList();
        var rules = Settings.Vocabulary.Where(entry => entry.Kind != VocabularyEntryKind.Term).ToList();

        page.Children.Add(BuildVocabularySection(
            L10n.Get("Editor.Terms"),
            L10n.Get("Editor.VocabularyIntro"),
            BuildTermQuickAddBar(),
            terms,
            isRules: false));

        page.Children.Add(BuildVocabularySection(
            L10n.Get("Editor.VocabularyRules"),
            L10n.Get("Editor.VocabularyRulesIntro"),
            BuildRuleQuickAddBar(),
            rules,
            isRules: true));

        return EditorPage(page);
    }

    private FrameworkElement BuildVocabularySection(string headingText, string description, FrameworkElement quickAddBar,
        List<VocabularyEntry> entries, bool isRules)
    {
        var heading = EditorText(headingText);
        heading.Style = (Style)Application.Current.Resources["SectionHeadingText"];
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);

        var header = new StackPanel { Spacing = 4, Children = { heading, EditorText(description, secondary: true) } };

        var cardContent = new StackPanel();
        cardContent.Children.Add(new Border
        {
            Padding = new Thickness(14, 12, 14, 12),
            Child = quickAddBar
        });

        cardContent.Children.Add(new Rectangle { Style = (Style)Application.Current.Resources["SettingsGroupDivider"] });

        if (entries.Count == 0)
        {
            var emptyText = EditorText(L10n.Get(isRules ? "Editor.VocabularyRulesEmpty" : "Editor.VocabularyTermsEmpty"), secondary: true);
            cardContent.Children.Add(new Border
            {
                Padding = new Thickness(16, 16, 16, 16),
                Child = emptyText
            });
        }
        else
        {
            var rowsPanel = new StackPanel { Spacing = 4, Padding = new Thickness(8, 8, 8, 8) };
            foreach (var entry in entries)
            {
                var state = new VocabularyRowState(entry);
                var rowCard = isRules
                    ? CreateInlineRuleRow(state, rowsPanel)
                    : CreateInlineTermRow(state, rowsPanel);
                rowCard.Tag = state;
                rowCard.RenderTransform = state.Transform;
                rowsPanel.Children.Add(rowCard);
            }
            cardContent.Children.Add(rowsPanel);
        }

        var card = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsGroupCard"],
            Child = cardContent
        };
        return new StackPanel { Spacing = 12, Children = { header, card } };
    }

    private FrameworkElement BuildTermQuickAddBar()
    {
        var termBox = new TextBox
        {
            PlaceholderText = L10n.Get("Editor.PreferredSpellingPlaceholder"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(termBox, L10n.Get("Editor.PreferredSpelling"));

        var aliasesBox = new TextBox
        {
            PlaceholderText = L10n.Get("Editor.VocabularyAliasesPlaceholder"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(aliasesBox, L10n.Get("Editor.VocabularyAliasInput"));

        void CommitAdd()
        {
            var term = termBox.Text.Trim();
            if (term.Length == 0) return;
            var aliases = ParseInlineAliases(aliasesBox.Text);
            try
            {
                SaveVocabularyEntry(null, new VocabularyEntry { Replacement = term, Aliases = aliases });
                Inform("");
                RefreshPage();
            }
            catch (Exception exception) { Inform(exception.Message, InfoBarSeverity.Error); }
        }

        termBox.KeyDown += (_, args) => { if (args.Key == VirtualKey.Enter) { args.Handled = true; CommitAdd(); } };
        aliasesBox.KeyDown += (_, args) => { if (args.Key == VirtualKey.Enter) { args.Handled = true; CommitAdd(); } };

        var addButton = new Button { Content = L10n.Get("Editor.AddTerm") };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentStyle))
            addButton.Style = (Style)accentStyle;
        addButton.Click += (_, _) => CommitAdd();

        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(termBox);
        grid.Children.Add(aliasesBox);
        grid.Children.Add(addButton);
        Grid.SetColumn(aliasesBox, 1);
        Grid.SetColumn(addButton, 2);
        return grid;
    }

    private FrameworkElement BuildRuleQuickAddBar()
    {
        var kind = new ComboBox { MinWidth = 104 };
        kind.Items.Add(L10n.Get("Editor.VocabularyLiteral"));
        kind.Items.Add(L10n.Get("Editor.VocabularyRegex"));
        kind.SelectedIndex = 0;
        AutomationProperties.SetName(kind, L10n.Get("Editor.VocabularyMatchType"));

        var patternBox = new TextBox
        {
            PlaceholderText = L10n.Get("Editor.VocabularyPatternPlaceholder"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(patternBox, L10n.Get("Editor.VocabularyPattern"));

        var arrow = new FontIcon
        {
            Glyph = "\uE72A",
            FontSize = 12,
            Style = (Style)Application.Current.Resources["SecondaryIconStyle"],
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAccessibilityView(arrow, AccessibilityView.Raw);

        var replaceBox = new TextBox
        {
            PlaceholderText = L10n.Get("Editor.VocabularyReplacementPlaceholder"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(replaceBox, L10n.Get("Editor.VocabularyReplacement"));

        void CommitAdd()
        {
            if (patternBox.Text.Length == 0) return;
            try
            {
                SaveVocabularyEntry(null, new VocabularyEntry
                {
                    Kind = kind.SelectedIndex == 1 ? VocabularyEntryKind.RegexRule : VocabularyEntryKind.LiteralRule,
                    Pattern = patternBox.Text,
                    Replacement = replaceBox.Text
                });
                Inform("");
                RefreshPage();
            }
            catch (Exception exception) { Inform(exception.Message, InfoBarSeverity.Error); }
        }

        patternBox.KeyDown += (_, args) => { if (args.Key == VirtualKey.Enter) { args.Handled = true; CommitAdd(); } };
        replaceBox.KeyDown += (_, args) => { if (args.Key == VirtualKey.Enter) { args.Handled = true; CommitAdd(); } };

        var addButton = new Button { Content = L10n.Get("Editor.AddVocabularyRule") };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentStyle))
            addButton.Style = (Style)accentStyle;
        addButton.Click += (_, _) => CommitAdd();

        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(kind);
        grid.Children.Add(patternBox);
        grid.Children.Add(arrow);
        grid.Children.Add(replaceBox);
        grid.Children.Add(addButton);
        Grid.SetColumn(patternBox, 1);
        Grid.SetColumn(arrow, 2);
        Grid.SetColumn(replaceBox, 3);
        Grid.SetColumn(addButton, 4);
        return grid;
    }

    private Border CreateInlineTermRow(VocabularyRowState state, StackPanel container)
    {
        var rowBorder = CreateVocabularyItemShell();
        var handle = CreateDragGripHandle();
        AttachSmoothDragReorder(handle, rowBorder, state, container, isRules: false);

        var termBox = new TextBox
        {
            Style = (Style)Application.Current.Resources["InlineBoldTextBoxStyle"],
            Text = state.Entry.Replacement,
            PlaceholderText = L10n.Get("Editor.PreferredSpelling"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(termBox, L10n.Get("Editor.PreferredSpelling"));

        var aliasesBox = new TextBox
        {
            Style = (Style)Application.Current.Resources["InlineSecondaryTextBoxStyle"],
            Text = string.Join(", ", Vocabulary.NormalizeAliases(state.Entry.Aliases)),
            PlaceholderText = L10n.Get("Editor.VocabularyAliasesPlaceholder"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(aliasesBox, L10n.Get("Editor.VocabularyAliasInput"));

        void CommitEdit()
        {
            var nextTerm = termBox.Text.Trim();
            var nextAliases = ParseInlineAliases(aliasesBox.Text);
            var existingAliases = Vocabulary.NormalizeAliases(state.Entry.Aliases);
            if (nextTerm == state.Entry.Replacement && nextAliases.SequenceEqual(existingAliases)) return;
            try
            {
                var updated = state.Entry with { Replacement = nextTerm, Aliases = nextAliases };
                state.Entry = SaveVocabularyEntry(state.Entry, updated);
                aliasesBox.Text = string.Join(", ", nextAliases);
                Inform("");
            }
            catch (Exception exception)
            {
                termBox.Text = state.Entry.Replacement;
                aliasesBox.Text = string.Join(", ", existingAliases);
                Inform(exception.Message, InfoBarSeverity.Error);
            }
        }

        termBox.LostFocus += (_, _) => CommitEdit();
        aliasesBox.LostFocus += (_, _) => CommitEdit();
        termBox.KeyDown += (_, args) => { if (args.Key == VirtualKey.Enter) { args.Handled = true; CommitEdit(); } };
        aliasesBox.KeyDown += (_, args) => { if (args.Key == VirtualKey.Enter) { args.Handled = true; CommitEdit(); } };

        var toggle = EditorToggle(L10n.Get("Editor.EnableNamed", state.Entry.Replacement), state.Entry.Enabled, value =>
        {
            var updated = state.Entry with { Enabled = value };
            state.Entry = SaveVocabularyEntry(state.Entry, updated, preserveEnabled: false);
        });
        var delete = EditorAction(L10n.Get("Editor.Delete"), () => DeleteVocabularyEntryAsync(state.Entry), glyph: "\uE74D");

        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(handle);
        grid.Children.Add(termBox);
        grid.Children.Add(aliasesBox);
        grid.Children.Add(toggle);
        grid.Children.Add(delete);
        Grid.SetColumn(termBox, 1);
        Grid.SetColumn(aliasesBox, 2);
        Grid.SetColumn(toggle, 3);
        Grid.SetColumn(delete, 4);
        rowBorder.Child = grid;
        return rowBorder;
    }

    private Border CreateInlineRuleRow(VocabularyRowState state, StackPanel container)
    {
        var rowBorder = CreateVocabularyItemShell();
        var handle = CreateDragGripHandle();
        AttachSmoothDragReorder(handle, rowBorder, state, container, isRules: true);

        var patternBox = new TextBox
        {
            Style = (Style)Application.Current.Resources["InlineBoldTextBoxStyle"],
            Text = state.Entry.Pattern ?? "",
            PlaceholderText = L10n.Get("Editor.VocabularyPattern"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(patternBox, L10n.Get("Editor.VocabularyPattern"));

        var arrow = new FontIcon
        {
            Glyph = "\uE72A",
            FontSize = 12,
            Style = (Style)Application.Current.Resources["SecondaryIconStyle"],
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAccessibilityView(arrow, AccessibilityView.Raw);

        var replaceBox = new TextBox
        {
            Style = (Style)Application.Current.Resources["InlineSecondaryTextBoxStyle"],
            Text = state.Entry.Replacement,
            PlaceholderText = L10n.Get("Editor.VocabularyDeleteMatchLabel"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(replaceBox, L10n.Get("Editor.VocabularyReplacement"));

        bool TrySave(VocabularyEntryKind nextKind, string nextPattern, string nextReplacement)
        {
            if (nextKind == state.Entry.Kind && nextPattern == (state.Entry.Pattern ?? "") && nextReplacement == state.Entry.Replacement)
                return true;
            try
            {
                var updated = state.Entry with { Kind = nextKind, Pattern = nextPattern, Replacement = nextReplacement };
                state.Entry = SaveVocabularyEntry(state.Entry, updated);
                Inform("");
                return true;
            }
            catch (Exception exception)
            {
                patternBox.Text = state.Entry.Pattern ?? "";
                replaceBox.Text = state.Entry.Replacement;
                Inform(exception.Message, InfoBarSeverity.Error);
                return false;
            }
        }

        var modeButton = CreateModeToggleButton(state.Entry.Kind == VocabularyEntryKind.RegexRule, () =>
        {
            var nextKind = state.Entry.Kind == VocabularyEntryKind.RegexRule
                ? VocabularyEntryKind.LiteralRule : VocabularyEntryKind.RegexRule;
            TrySave(nextKind, patternBox.Text, replaceBox.Text);
            return state.Entry.Kind == VocabularyEntryKind.RegexRule;
        });

        patternBox.LostFocus += (_, _) => TrySave(state.Entry.Kind, patternBox.Text, replaceBox.Text);
        replaceBox.LostFocus += (_, _) => TrySave(state.Entry.Kind, patternBox.Text, replaceBox.Text);
        patternBox.KeyDown += (_, args) => { if (args.Key == VirtualKey.Enter) { args.Handled = true; TrySave(state.Entry.Kind, patternBox.Text, replaceBox.Text); } };
        replaceBox.KeyDown += (_, args) => { if (args.Key == VirtualKey.Enter) { args.Handled = true; TrySave(state.Entry.Kind, patternBox.Text, replaceBox.Text); } };

        var toggle = EditorToggle(L10n.Get("Editor.EnableNamed", state.Entry.Pattern ?? ""), state.Entry.Enabled, value =>
        {
            var updated = state.Entry with { Enabled = value };
            state.Entry = SaveVocabularyEntry(state.Entry, updated, preserveEnabled: false);
        });
        var delete = EditorAction(L10n.Get("Editor.Delete"), () => DeleteVocabularyEntryAsync(state.Entry), glyph: "\uE74D");

        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(handle);
        grid.Children.Add(modeButton);
        grid.Children.Add(patternBox);
        grid.Children.Add(arrow);
        grid.Children.Add(replaceBox);
        grid.Children.Add(toggle);
        grid.Children.Add(delete);
        Grid.SetColumn(modeButton, 1);
        Grid.SetColumn(patternBox, 2);
        Grid.SetColumn(arrow, 3);
        Grid.SetColumn(replaceBox, 4);
        Grid.SetColumn(toggle, 5);
        Grid.SetColumn(delete, 6);
        rowBorder.Child = grid;
        return rowBorder;
    }

    private static Button CreateModeToggleButton(bool initialRegex, Func<bool> toggle)
    {
        var badge = EditorBadge(
            L10n.Get(initialRegex ? "Editor.VocabularyRegex" : "Editor.VocabularyLiteral"),
            initialRegex ? BadgeTone.Accent : BadgeTone.Info);
        var button = new Button
        {
            Content = badge,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(button, L10n.Get("Editor.VocabularyMatchType"));
        ToolTipService.SetToolTip(button, L10n.Get("Editor.VocabularyMatchType"));
        button.Click += (_, _) =>
        {
            var regex = toggle();
            ApplyBadgeTone(badge, regex ? BadgeTone.Accent : BadgeTone.Info,
                L10n.Get(regex ? "Editor.VocabularyRegex" : "Editor.VocabularyLiteral"));
        };
        return button;
    }

    private static Border CreateVocabularyItemShell()
    {
        var border = new Border
        {
            Style = (Style)Application.Current.Resources["VocabularyRowBase"]
        };
        border.PointerEntered += (_, _) =>
        {
            if (Canvas.GetZIndex(border) == 0)
                border.Style = (Style)Application.Current.Resources["VocabularyRowHover"];
        };
        border.PointerExited += (_, _) =>
        {
            if (Canvas.GetZIndex(border) == 0)
                border.Style = (Style)Application.Current.Resources["VocabularyRowBase"];
        };
        return border;
    }

    private static Border CreateDragGripHandle()
    {
        var grid = new Grid
        {
            ColumnSpacing = 3,
            RowSpacing = 3,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var dotStyle = (Style)Application.Current.Resources["GripDotStyle"];
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 2; c++)
            {
                var dot = new Border { Style = dotStyle };
                Grid.SetRow(dot, r);
                Grid.SetColumn(dot, c);
                grid.Children.Add(dot);
            }
        }
        return new Border
        {
            Width = 22,
            Height = 30,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            VerticalAlignment = VerticalAlignment.Center,
            Child = grid
        };
    }

    private void AttachSmoothDragReorder(FrameworkElement handle, Border rowCard, VocabularyRowState state, StackPanel container, bool isRules)
    {
        var dragging = false;
        var startIndex = -1;
        var targetIndex = -1;
        double startPointerY = 0;
        double step = 0;

        handle.PointerPressed += (_, args) =>
        {
            if (!args.GetCurrentPoint(handle).Properties.IsLeftButtonPressed || container.Children.Count < 2) return;
            startIndex = container.Children.IndexOf(rowCard);
            if (startIndex < 0) return;
            targetIndex = startIndex;
            step = rowCard.ActualHeight + container.Spacing;
            if (step <= 1) return;
            dragging = true;
            startPointerY = args.GetCurrentPoint(container).Position.Y;
            handle.CapturePointer(args.Pointer);
            Canvas.SetZIndex(rowCard, 100);
            rowCard.Style = (Style)Application.Current.Resources["VocabularyRowDragging"];
            args.Handled = true;
        };

        handle.PointerMoved += (_, args) =>
        {
            if (!dragging) return;
            var count = container.Children.Count;
            var rawDelta = args.GetCurrentPoint(container).Position.Y - startPointerY;
            var minDelta = -startIndex * step;
            var maxDelta = (count - 1 - startIndex) * step;
            var clampedDelta = Math.Clamp(rawDelta, minDelta, maxDelta);
            state.Transform.Y = clampedDelta;

            var nextTarget = Math.Clamp(startIndex + (int)Math.Round(clampedDelta / step), 0, count - 1);
            if (nextTarget == targetIndex) return;
            targetIndex = nextTarget;

            for (var index = 0; index < count; index++)
            {
                if (index == startIndex) continue;
                var sibling = (Border)container.Children[index];
                double offset = 0;
                if (startIndex < targetIndex && index > startIndex && index <= targetIndex)
                    offset = -step;
                else if (startIndex > targetIndex && index >= targetIndex && index < startIndex)
                    offset = step;
                AnimateRowTo(sibling, offset);
            }
            args.Handled = true;
        };

        void FinishDrag(Pointer pointer)
        {
            if (!dragging) return;
            dragging = false;
            handle.ReleasePointerCapture(pointer);
            Canvas.SetZIndex(rowCard, 0);
            rowCard.Style = (Style)Application.Current.Resources["VocabularyRowBase"];

            foreach (var child in container.Children.OfType<Border>())
            {
                if (child.Tag is VocabularyRowState childState)
                {
                    childState.SlideAnimation?.Stop();
                    childState.SlideAnimation = null;
                    childState.TargetY = 0;
                    childState.Transform.Y = 0;
                }
            }

            if (targetIndex >= 0 && targetIndex != startIndex && startIndex >= 0 && startIndex < container.Children.Count)
            {
                container.Children.RemoveAt(startIndex);
                container.Children.Insert(targetIndex, rowCard);
                PersistStackOrder(container, isRules);
            }
        }

        handle.PointerReleased += (_, args) => { FinishDrag(args.Pointer); args.Handled = true; };
        handle.PointerCanceled += (_, args) => FinishDrag(args.Pointer);
        handle.PointerCaptureLost += (_, args) => FinishDrag(args.Pointer);
    }

    private static void AnimateRowTo(Border row, double toY)
    {
        if (row.Tag is not VocabularyRowState rowState || Math.Abs(rowState.TargetY - toY) < 0.5) return;
        var fromY = rowState.Transform.Y;
        rowState.SlideAnimation?.Stop();
        rowState.TargetY = toY;
        var animation = new DoubleAnimation
        {
            From = fromY,
            To = toY,
            Duration = new Duration(TimeSpan.FromMilliseconds(160)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, rowState.Transform);
        Storyboard.SetTargetProperty(animation, "Y");
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        rowState.SlideAnimation = storyboard;
        storyboard.Begin();
    }

    private void PersistStackOrder(StackPanel container, bool isRules)
    {
        var reordered = container.Children
            .OfType<FrameworkElement>()
            .Select(element => (element.Tag as VocabularyRowState)?.Entry)
            .Where(entry => entry is not null)
            .Cast<VocabularyEntry>()
            .ToList();

        var other = Settings.Vocabulary
            .Where(entry => isRules ? entry.Kind == VocabularyEntryKind.Term : entry.Kind != VocabularyEntryKind.Term)
            .ToList();

        var merged = isRules ? [.. other, .. reordered] : (List<VocabularyEntry>)[.. reordered, .. other];
        SaveSettings(Settings with { Vocabulary = merged });
        Inform("");
    }

    private static string[] ParseInlineAliases(string raw) => Vocabulary.NormalizeAliases(
        raw.Split([',', '，', ';', '；', '\n', '\r'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

    private VocabularyEntry SaveVocabularyEntry(VocabularyEntry? original, VocabularyEntry updated, bool preserveEnabled = true)
    {
        var vocabulary = Settings.Vocabulary.ToList();
        var index = original is null ? -1 : FindVocabularyIndex(vocabulary, original);
        Vocabulary.ValidateEntry(updated, vocabulary.Where((_, position) => position != index));
        var stored = index >= 0 && preserveEnabled ? updated with { Enabled = vocabulary[index].Enabled } : updated;
        if (index < 0) vocabulary.Add(stored);
        else vocabulary[index] = stored;
        SaveSettings(Settings with { Vocabulary = vocabulary });
        return stored;
    }

    private static int FindVocabularyIndex(List<VocabularyEntry> vocabulary, VocabularyEntry target)
    {
        var index = vocabulary.FindIndex(item => ReferenceEquals(item, target));
        return index >= 0 ? index : vocabulary.FindIndex(item => item == target);
    }

    private async Task DeleteVocabularyEntryAsync(VocabularyEntry entry)
    {
        var term = entry.Kind == VocabularyEntryKind.Term;
        var name = term ? entry.Replacement : entry.Pattern;
        var title = L10n.Get(term ? "Editor.DeleteTerm" : "Editor.DeleteVocabularyRule");
        if (!await ConfirmAsync(title, L10n.Get("Editor.DeleteNamed", name), L10n.Get("Editor.Delete"))) return;
        var vocabulary = Settings.Vocabulary.ToList();
        var index = FindVocabularyIndex(vocabulary, entry);
        if (index < 0) return;
        vocabulary.RemoveAt(index);
        SaveSettings(Settings with { Vocabulary = vocabulary });
        RefreshPage();
    }
}
