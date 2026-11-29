using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenTypeless.Core;

namespace OpenTypeless;

public sealed partial class MainWindow
{
    private UIElement BuildWords()
    {
        var page = new StackPanel { Spacing = 20 };
        var terms = Settings.Vocabulary.Where(entry => entry.Kind == VocabularyEntryKind.Term).ToArray();
        var rules = Settings.Vocabulary.Where(entry => entry.Kind != VocabularyEntryKind.Term).ToArray();
        page.Children.Add(EditorSection(L10n.Get("Editor.Terms"), () => EditWordAsync(null), L10n.Get("Editor.AddTerm"),
            terms.Length != 0 ? terms.Select((entry, index) => WordRow(entry, index, terms.Length)) :
                [EditorCard(EditorText(L10n.Get("Editor.VocabularyIntro"), secondary: true))]));
        page.Children.Add(EditorSection(L10n.Get("Editor.VocabularyRules"), () => EditRuleAsync(null), L10n.Get("Editor.AddVocabularyRule"),
            rules.Length != 0 ? rules.Select((entry, index) => RuleRow(entry, index, rules.Length)) :
                [EditorCard(EditorText(L10n.Get("Editor.VocabularyRulesIntro"), secondary: true))]));
        return EditorPage(page);
    }

    private FrameworkElement WordRow(VocabularyEntry entry, int index, int count)
    {
        var aliases = Vocabulary.NormalizeAliases(entry.Aliases);
        var detail = aliases.Length == 0 ? "" : L10n.Get("Editor.VocabularyAliases", string.Join(L10n.Get("Core.ListSeparator"), aliases));
        return EditorCard(EditorRow(entry.Replacement, detail, VocabularyActions(entry, index, count, EditWordAsync)));
    }

    private FrameworkElement RuleRow(VocabularyEntry entry, int index, int count)
    {
        var kind = L10n.Get(entry.Kind == VocabularyEntryKind.LiteralRule ? "Editor.VocabularyLiteral" : "Editor.VocabularyRegex");
        var detail = string.IsNullOrEmpty(entry.Replacement) ? L10n.Get("Editor.VocabularyDeleteMatch", kind)
            : L10n.Get("Editor.VocabularyRuleSummary", kind, entry.Replacement);
        return EditorCard(EditorRow(entry.Pattern ?? "", detail, VocabularyActions(entry, index, count, EditRuleAsync)));
    }

    private Control[] VocabularyActions(VocabularyEntry entry, int index, int count, Func<VocabularyEntry, Task> edit)
    {
        var name = entry.Kind == VocabularyEntryKind.Term ? entry.Replacement : entry.Pattern;
        var enabled = EditorToggle(L10n.Get("Editor.EnableNamed", name), entry.Enabled, value =>
        {
            var vocabulary = Settings.Vocabulary.ToList();
            var position = vocabulary.FindIndex(item => ReferenceEquals(item, entry));
            if (position < 0) return;
            var updated = entry with { Enabled = value };
            vocabulary[position] = updated;
            SaveSettings(Settings with { Vocabulary = vocabulary });
            entry = updated;
        });
        return
        [
            enabled,
            EditorAction(L10n.Get("Editor.Edit"), () => edit(entry), glyph: "\uE713"),
            EditorAction(L10n.Get("Editor.VocabularyMoveUp"), () => MoveVocabularyEntryAsync(entry, -1),
                glyph: "\uE70E", enabled: index > 0),
            EditorAction(L10n.Get("Editor.VocabularyMoveDown"), () => MoveVocabularyEntryAsync(entry, 1),
                glyph: "\uE70D", enabled: index < count - 1),
            EditorAction(L10n.Get("Editor.Delete"), () => DeleteVocabularyEntryAsync(entry), glyph: "\uE74D")
        ];
    }

    private async Task EditWordAsync(VocabularyEntry? entry)
    {
        var notice = new InfoBar { IsClosable = true };
        var term = new TextBox { Header = L10n.Get("Editor.PreferredSpelling"), Text = entry?.Replacement ?? "" };
        var aliases = EditorMultiline("VocabularyAliasInput", string.Join('\n', Vocabulary.NormalizeAliases(entry?.Aliases)));
        aliases.MinHeight = 80;
        aliases.MaxHeight = 230;
        var form = new StackPanel { Spacing = 12, Children = { notice, term, aliases } };
        var dialog = EditorDialog(L10n.Get(entry is null ? "Editor.AddTerm" : "Editor.EditTerm"), form);
        EditorSave(dialog, notice, () => SaveVocabularyEntry(entry, new VocabularyEntry
        {
            Replacement = term.Text.Trim(),
            Aliases = Vocabulary.NormalizeAliases(aliases.Text.ReplaceLineEndings("\n").Split('\n'))
        }));
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) RefreshPage();
    }

    private async Task EditRuleAsync(VocabularyEntry? entry)
    {
        var notice = new InfoBar { IsClosable = true };
        var kind = new RadioButtons { Header = L10n.Get("Editor.VocabularyMatchType") };
        kind.Items.Add(L10n.Get("Editor.VocabularyLiteral"));
        kind.Items.Add(L10n.Get("Editor.VocabularyRegex"));
        kind.SelectedIndex = entry?.Kind == VocabularyEntryKind.RegexRule ? 1 : 0;
        var pattern = new TextBox { Header = L10n.Get("Editor.VocabularyPattern"), Text = entry?.Pattern ?? "" };
        var replacement = new TextBox { Header = L10n.Get("Editor.VocabularyReplacement"), Text = entry?.Replacement ?? "" };
        var formatHelp = EditorText(L10n.Get("Editor.VocabularyRegexHelp"), secondary: true);
        kind.SelectionChanged += (_, _) => UpdateHelp();
        UpdateHelp();
        var form = new StackPanel { Spacing = 12, Children = { notice, kind, pattern, replacement, formatHelp } };
        var dialog = EditorDialog(L10n.Get(entry is null ? "Editor.AddVocabularyRule" : "Editor.EditVocabularyRule"), form);
        EditorSave(dialog, notice, () => SaveVocabularyEntry(entry, new VocabularyEntry
        {
            Kind = kind.SelectedIndex == 1 ? VocabularyEntryKind.RegexRule : VocabularyEntryKind.LiteralRule,
            Pattern = pattern.Text,
            Replacement = replacement.Text
        }));
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) RefreshPage();

        void UpdateHelp() => formatHelp.Visibility = kind.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SaveVocabularyEntry(VocabularyEntry? original, VocabularyEntry updated)
    {
        var vocabulary = Settings.Vocabulary.ToList();
        var index = original is null ? -1 : vocabulary.FindIndex(item => ReferenceEquals(item, original));
        Vocabulary.ValidateEntry(updated, vocabulary.Where((_, position) => position != index));
        if (index < 0) vocabulary.Add(updated);
        else vocabulary[index] = updated with { Enabled = vocabulary[index].Enabled };
        SaveSettings(Settings with { Vocabulary = vocabulary });
    }

    private Task MoveVocabularyEntryAsync(VocabularyEntry entry, int step)
    {
        var vocabulary = Settings.Vocabulary.ToList();
        var term = entry.Kind == VocabularyEntryKind.Term;
        var positions = vocabulary.Select((item, index) => (item, index))
            .Where(pair => (pair.item.Kind == VocabularyEntryKind.Term) == term).Select(pair => pair.index).ToArray();
        var first = vocabulary.FindIndex(item => ReferenceEquals(item, entry));
        var destination = Array.IndexOf(positions, first) + step;
        if (first < 0 || destination < 0 || destination >= positions.Length) return Task.CompletedTask;
        var second = positions[destination];
        (vocabulary[first], vocabulary[second]) = (vocabulary[second], vocabulary[first]);
        SaveSettings(Settings with { Vocabulary = vocabulary });
        RefreshPage();
        return Task.CompletedTask;
    }

    private async Task DeleteVocabularyEntryAsync(VocabularyEntry entry)
    {
        var term = entry.Kind == VocabularyEntryKind.Term;
        var name = term ? entry.Replacement : entry.Pattern;
        var title = L10n.Get(term ? "Editor.DeleteTerm" : "Editor.DeleteVocabularyRule");
        if (!await ConfirmAsync(title, L10n.Get("Editor.DeleteNamed", name), L10n.Get("Editor.Delete"))) return;
        var vocabulary = Settings.Vocabulary.ToList();
        var index = vocabulary.FindIndex(item => ReferenceEquals(item, entry));
        if (index < 0) return;
        vocabulary.RemoveAt(index);
        SaveSettings(Settings with { Vocabulary = vocabulary });
        RefreshPage();
    }
}
