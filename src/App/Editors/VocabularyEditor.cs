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
        page.Children.Add(EditorSection("热词", () => EditWordAsync(null), "添加热词", entries));
        if (entries.Length == 0)
            page.Children.Add(EditorCard(EditorText("添加常用姓名、缩写或专有名词，也可以纠正常见的识别结果", secondary: true)));
        return EditorPage(page);
    }

    private FrameworkElement WordRow(VocabularyEntry entry) => EditorCard(EditorRow(entry.Replacement,
        entry.Recognition.Length == 0 ? "" : $"将「{entry.Recognition}」替换为此词",
        EditorAction("编辑", () => EditWordAsync(entry)),
        EditorAction("删除", () => DeleteWordAsync(entry))));

    private async Task EditWordAsync(VocabularyEntry? entry)
    {
        var notice = new InfoBar { IsClosable = true };
        var term = new TextBox { Header = "正确写法", Text = entry?.Replacement ?? "" };
        var recognized = new TextBox { Header = "常见误识别（可选）", Text = entry?.Recognition ?? "" };
        var form = new StackPanel { Spacing = 12, Children = { notice, term, recognized } };
        var dialog = EditorDialog(entry is null ? "添加热词" : "编辑热词", form);
        EditorSave(dialog, notice, () =>
        {
            string replacement = term.Text.Trim();
            string recognition = recognized.Text.Trim();
            if (replacement.Length == 0) throw new ArgumentException("请填写正确写法");
            var vocabulary = Settings.Vocabulary.ToList();
            int index = entry is null ? -1 : vocabulary.IndexOf(entry);
            if (vocabulary.Where((_, position) => position != index).Any(item =>
                    recognition.Length > 0 ? item.Recognition.Equals(recognition, StringComparison.OrdinalIgnoreCase) :
                    item.Recognition.Length == 0 && item.Replacement.Equals(replacement, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException(recognition.Length > 0 ? "这条误识别已有纠正规则" : "此热词已存在");

            var next = new VocabularyEntry(recognition, replacement);
            if (index < 0) vocabulary.Add(next);
            else vocabulary[index] = next;
            SaveSettings(Settings with { Vocabulary = vocabulary });
        });
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) RefreshPage();
    }

    private async Task DeleteWordAsync(VocabularyEntry entry)
    {
        if (!await ConfirmAsync("删除热词", $"删除「{entry.Replacement}」？", "删除")) return;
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
