using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenTypeless.Core;

namespace OpenTypeless;

public sealed partial class MainWindow
{
    private UIElement BuildWords()
    {
        var page = new StackPanel { Spacing = 10 };
        var entries = Settings.Vocabulary.Select(WordRow).ToArray();
        page.Children.Add(EditorSection(L10n.Get("Editor.Terms"), () => EditWordAsync(null), L10n.Get("Editor.AddTerm"), entries));
        if (entries.Length == 0)
            page.Children.Add(EditorCard(EditorText(L10n.Get("Editor.VocabularyIntro"), secondary: true)));
        return EditorPage(page);
    }

    private FrameworkElement WordRow(VocabularyEntry entry) => EditorCard(EditorRow(entry.Replacement,
        entry.Recognition.Length == 0 ? "" : L10n.Get("Editor.ReplaceTerm", entry.Recognition),
        EditorAction(L10n.Get("Editor.Edit"), () => EditWordAsync(entry)),
        EditorAction(L10n.Get("Editor.Delete"), () => DeleteWordAsync(entry))));

    private async Task EditWordAsync(VocabularyEntry? entry)
    {
        var notice = new InfoBar { IsClosable = true };
        var term = new TextBox { Header = L10n.Get("Editor.PreferredSpelling"), Text = entry?.Replacement ?? "" };
        var recognized = new TextBox { Header = L10n.Get("Editor.MisrecognizedAs"), Text = entry?.Recognition ?? "" };
        var form = new StackPanel { Spacing = 12, Children = { notice, term, recognized } };
        var dialog = EditorDialog(entry is null ? L10n.Get("Editor.AddTerm") : L10n.Get("Editor.EditTerm"), form);
        EditorSave(dialog, notice, () =>
        {
            string replacement = term.Text.Trim();
            string recognition = recognized.Text.Trim();
            if (replacement.Length == 0) throw new ArgumentException(L10n.Get("Editor.EnterSpelling"));
            var vocabulary = Settings.Vocabulary.ToList();
            int index = entry is null ? -1 : vocabulary.IndexOf(entry);
            if (vocabulary.Where((_, position) => position != index).Any(item =>
                    recognition.Length > 0 ? item.Recognition.Equals(recognition, StringComparison.OrdinalIgnoreCase) :
                    item.Recognition.Length == 0 && item.Replacement.Equals(replacement, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException(recognition.Length > 0 ? L10n.Get("Editor.DuplicateCorrection") : L10n.Get("Editor.DuplicateTerm"));

            var next = new VocabularyEntry(recognition, replacement);
            if (index < 0) vocabulary.Add(next);
            else vocabulary[index] = next;
            SaveSettings(Settings with { Vocabulary = vocabulary });
        });
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) RefreshPage();
    }

    private async Task DeleteWordAsync(VocabularyEntry entry)
    {
        if (!await ConfirmAsync(L10n.Get("Editor.DeleteTerm"), L10n.Get("Editor.DeleteNamed", entry.Replacement), L10n.Get("Editor.Delete"))) return;
        try
        {
            var terms = Settings.Vocabulary.ToList();
            terms.Remove(entry);
            SaveSettings(Settings with { Vocabulary = terms });
            RefreshPage();
        }
        catch (Exception exception) { Inform(exception.Message, InfoBarSeverity.Error); }
    }
}
