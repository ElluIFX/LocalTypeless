using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using LocalTypeless.Core;
using LocalTypeless.Desktop;
using Windows.System;

namespace LocalTypeless;

public sealed partial class MainWindow
{
    private static readonly int[] VocabularyPageSizes = [10, 20, 50, 100, 0];
    private readonly VocabularyPaging _termPaging = new();
    private readonly VocabularyPaging _rulePaging = new();

    private sealed class VocabularyPaging
    {
        public int Page { get; set; }
        public int Size { get; set; } = 20;
    }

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
        page.Children.Add(BuildVocabularySection(
            L10n.Get("Editor.Terms"),
            L10n.Get("Editor.VocabularyIntro"),
            _termPaging,
            isRules: false));

        page.Children.Add(BuildVocabularySection(
            L10n.Get("Editor.VocabularyRules"),
            L10n.Get("Editor.VocabularyRulesIntro"),
            _rulePaging,
            isRules: true));

        return EditorPage(page);
    }

    private FrameworkElement BuildVocabularySection(string headingText, string description, VocabularyPaging paging, bool isRules)
    {
        var heading = EditorText(headingText);
        heading.Style = (Style)Application.Current.Resources["SectionHeadingText"];
        heading.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);

        var rows = new Border();
        var pageSize = new ComboBox
        {
            ItemsSource = VocabularyPageSizes.Select(size => size == 0 ? L10n.Get("Editor.VocabularyUnlimited") : size.ToString()).ToArray(),
            SelectedIndex = Array.IndexOf(VocabularyPageSizes, paging.Size),
            MinWidth = 82
        };
        var pageSizeLabel = EditorText(L10n.Get("Editor.VocabularyPageSize"), secondary: true);
        pageSizeLabel.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLabeledBy(pageSize, pageSizeLabel);
        var sizeControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { pageSizeLabel, pageSize } };
        var pageNumber = EditorText("", secondary: true);
        pageNumber.VerticalAlignment = VerticalAlignment.Center;
        var previous = EditorIconButton(L10n.Get("Editor.PreviousPage"), "\uE76B");
        var next = EditorIconButton(L10n.Get("Editor.NextPage"), "\uE76C");
        var pageControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { previous, pageNumber, next } };
        var pager = new Grid
        {
            Padding = new Thickness(14, 8, 14, 0),
            ColumnSpacing = 12,
            Children = { sizeControls, pageControls }
        };
        pager.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        pager.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(pageControls, 1);

        var csvActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                EditorAction(L10n.Get("Editor.VocabularyCsvImport"), () => ImportVocabularyCsvAsync(isRules, OnImported), glyph: "\uE8B5"),
                EditorAction(L10n.Get("Editor.VocabularyCsvExport"), () => ExportVocabularyCsvAsync(isRules, headingText), glyph: "\uEDE1")
            }
        };
        var title = new Grid { ColumnSpacing = 12, Children = { heading, csvActions } };
        title.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        title.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(csvActions, 1);
        var header = new StackPanel { Spacing = 4, Children = { title, EditorText(description, secondary: true) } };

        var quickAddBar = isRules ? BuildRuleQuickAddBar(ShowLastPage) : BuildTermQuickAddBar(ShowLastPage);
        var quickAdd = new Border
        {
            Padding = new Thickness(14, 12, 14, 12),
            Child = quickAddBar
        };
        var cardContent = new StackPanel
        {
            Children =
            {
                quickAdd, new Rectangle { Style = (Style)Application.Current.Resources["SettingsGroupDivider"] }, pager, rows
            }
        };
        var card = new Border { Style = (Style)Application.Current.Resources["SettingsGroupCard"], Child = cardContent };
        RefreshRows();
        pageSize.SelectionChanged += (_, _) =>
        {
            if (pageSize.SelectedIndex < 0) return;
            paging.Size = VocabularyPageSizes[pageSize.SelectedIndex];
            paging.Page = 0;
            RefreshRows();
        };
        previous.Click += (_, _) => { paging.Page--; RefreshRows(); };
        next.Click += (_, _) => { paging.Page++; RefreshRows(); };
        return new StackPanel { Spacing = 12, Children = { header, card } };

        void ShowLastPage() => RefreshRows(lastPage: true);

        void OnImported()
        {
            if (rows.IsLoaded) ShowLastPage();
            else if (CurrentDestination == Destination.Vocabulary) RefreshPage();
        }

        void RefreshRows(bool lastPage = false)
        {
            var entries = VocabularyEntries(isRules).ToList();
            var count = entries.Count;
            var pages = paging.Size == 0 || count == 0 ? 1 : (count - 1) / paging.Size + 1;
            paging.Page = lastPage ? pages - 1 : Math.Clamp(paging.Page, 0, pages - 1);
            pageNumber.Text = L10n.Get("Editor.VocabularyPageNumber", paging.Page + 1, pages);
            pageControls.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
            previous.IsEnabled = paging.Page > 0;
            next.IsEnabled = paging.Page < pages - 1;
            if (count == 0)
            {
                rows.Child = new Border
                {
                    Padding = new Thickness(16),
                    Child = EditorText(L10n.Get(isRules ? "Editor.VocabularyRulesEmpty" : "Editor.VocabularyTermsEmpty"), secondary: true)
                };
                return;
            }

            var rowsPanel = new StackPanel { Spacing = 4, Padding = new Thickness(8) };
            foreach (var entry in entries.Skip(paging.Page * paging.Size).Take(paging.Size == 0 ? count : paging.Size))
            {
                var state = new VocabularyRowState(entry);
                var rowCard = isRules
                    ? CreateInlineRuleRow(state, rowsPanel, () => RefreshRows())
                    : CreateInlineTermRow(state, rowsPanel, () => RefreshRows());
                rowCard.Tag = state;
                rowCard.RenderTransform = state.Transform;
                rowsPanel.Children.Add(rowCard);
            }
            rows.Child = rowsPanel;
        }
    }

    private IEnumerable<VocabularyEntry> VocabularyEntries(bool isRules) =>
        Settings.Vocabulary.Where(entry => (entry.Kind != VocabularyEntryKind.Term) == isRules);

    private async Task ImportVocabularyCsvAsync(bool isRules, Action imported)
    {
        if (NativeDialogs.OpenVocabularyCsv(_hwnd) is not { } path) return;
        var token = _closing.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var current = Settings.Vocabulary;
                var updated = await Task.Run(() => VocabularyCsv.Import(path, isRules, current, token), token);
                if (token.IsCancellationRequested) return;
                if (!ReferenceEquals(Settings.Vocabulary, current)) continue;

                var count = updated.Count - current.Count;
                if (count > 0)
                {
                    SaveSettings(Settings with { Vocabulary = updated });
                    imported();
                }
                if (CurrentDestination == Destination.Vocabulary)
                    Inform(L10n.Get("Editor.VocabularyCsvImported", count), InfoBarSeverity.Success);
                return;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task ExportVocabularyCsvAsync(bool isRules, string headingText)
    {
        if (NativeDialogs.SaveVocabularyCsv(_hwnd, headingText + ".csv") is not { } path) return;
        var entries = VocabularyEntries(isRules).ToArray();
        var token = _closing.Token;
        try
        {
            await Task.Run(() => VocabularyCsv.Export(path, isRules, entries, token), token);
            if (!token.IsCancellationRequested && CurrentDestination == Destination.Vocabulary)
                Inform(L10n.Get("Editor.VocabularyCsvExported"), InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private FrameworkElement BuildTermQuickAddBar(Action added)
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
                termBox.Text = aliasesBox.Text = "";
                Inform("");
                added();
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

    private FrameworkElement BuildRuleQuickAddBar(Action added)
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
                patternBox.Text = replaceBox.Text = "";
                Inform("");
                added();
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

    private Border CreateInlineTermRow(VocabularyRowState state, StackPanel container, Action removed)
    {
        var rowBorder = CreateVocabularyItemShell();
        var handle = CreateDragGripHandle();
        AttachSmoothDragReorder(handle, rowBorder, state, container);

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
        var delete = EditorAction(L10n.Get("Editor.Delete"), () => DeleteVocabularyEntryAsync(state.Entry, removed), glyph: "\uE74D");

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

    private Border CreateInlineRuleRow(VocabularyRowState state, StackPanel container, Action removed)
    {
        var rowBorder = CreateVocabularyItemShell();
        var handle = CreateDragGripHandle();
        AttachSmoothDragReorder(handle, rowBorder, state, container);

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
        var delete = EditorAction(L10n.Get("Editor.Delete"), () => DeleteVocabularyEntryAsync(state.Entry, removed), glyph: "\uE74D");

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

    private void AttachSmoothDragReorder(FrameworkElement handle, Border rowCard, VocabularyRowState state, StackPanel container)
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
                PersistStackOrder(container);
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

    private void PersistStackOrder(StackPanel container)
    {
        var reordered = container.Children
            .OfType<FrameworkElement>()
            .Select(element => (element.Tag as VocabularyRowState)?.Entry)
            .Where(entry => entry is not null)
            .Cast<VocabularyEntry>()
            .ToList();

        var visible = new HashSet<VocabularyEntry>(reordered, ReferenceEqualityComparer.Instance);
        var vocabulary = Settings.Vocabulary;
        if (vocabulary.Count(visible.Contains) != reordered.Count) return;
        var index = 0;
        var merged = vocabulary.Select(entry => visible.Contains(entry) ? reordered[index++] : entry).ToList();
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

    private async Task DeleteVocabularyEntryAsync(VocabularyEntry entry, Action removed)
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
        removed();
    }
}
