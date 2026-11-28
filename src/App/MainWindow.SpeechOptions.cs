using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenTypeless.Core;

namespace OpenTypeless;

public sealed partial class MainWindow
{
    private readonly List<EngineOptionControl> _engineOptionControls = [];

    private void SetupEngineOptions()
    {
        AddEngineOption("qwen_asr", "QwenContext", LocalSpeechSettings.QwenContextRange, 256,
            settings => settings.QwenContextLength, (settings, value) => settings with { QwenContextLength = (int)Math.Round(value) });
        AddEngineOption("fun_asr_nano", "FunSimilarity", LocalSpeechSettings.FunSimilarityRange, 0.05,
            settings => settings.FunHotwordSimilarity, (settings, value) => settings with { FunHotwordSimilarity = value });
        AddEngineOption("fun_asr_nano", "FunMaxHotwords", LocalSpeechSettings.FunHotwordCountRange, 1,
            settings => settings.FunMaxHotwords, (settings, value) => settings with { FunMaxHotwords = (int)Math.Round(value) });
        AddEngineOption("sensevoice", "SenseCandidates", LocalSpeechSettings.SenseVoiceCandidateRange, 1,
            settings => settings.SenseVoiceCandidateCount, (settings, value) => settings with { SenseVoiceCandidateCount = (int)Math.Round(value) });
        AddEngineOption("paraformer", "ParaformerThreads", LocalSpeechSettings.ParaformerCpuThreadsRange, 1,
            settings => settings.ParaformerCpuThreads, (settings, value) => settings with { ParaformerCpuThreads = (int)Math.Round(value) });
    }

    private void AddEngineOption(string engine, string key, (double Minimum, double Maximum) range, double step,
        Func<LocalSpeechSettings, double> read, Func<LocalSpeechSettings, double, LocalSpeechSettings> write)
    {
        var title = L10n.Get("SpeechOptions." + key);
        var description = L10n.Get("SpeechOptions." + key + "Help");
        var control = new NumberBox
        {
            Header = title,
            Minimum = range.Minimum,
            Maximum = range.Maximum,
            MinWidth = 160,
            SmallChange = step,
            LargeChange = step * 4,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline
        };
        AutomationProperties.SetName(control, title);
        AutomationProperties.SetAutomationId(control, key);
        control.ValueChanged += (_, args) =>
        {
            double next = args.NewValue;
            if (_refreshingSettings || !double.IsFinite(next) || next < range.Minimum || next > range.Maximum) return;
            ChangeSetting(Settings with { Speech = write(Settings.Speech, next) });
            control.Value = read(Settings.Speech);
        };
        control.LostFocus += (_, _) =>
        {
            if (double.IsNaN(control.Value)) control.Value = read(Settings.Speech);
        };

        TextBlock HelpText() => new() { Text = description, TextWrapping = TextWrapping.Wrap, MaxWidth = 260 };
        var help = new Button
        {
            Content = new FontIcon { Glyph = "\uE946" },
            VerticalAlignment = VerticalAlignment.Bottom,
            Flyout = new Flyout { Content = HelpText() }
        };
        AutomationProperties.SetName(help, L10n.Get("SpeechOptions.HelpLabel", title));
        ToolTipService.SetToolTip(help, HelpText());

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(control);
        row.Children.Add(help);
        _settingsView.AdvancedEngineOptions.Children.Add(row);
        _engineOptionControls.Add(new(engine, row, control, read));
    }

    private void RefreshEngineOptions(string engine)
    {
        foreach (var option in _engineOptionControls)
        {
            option.Row.Visibility = option.Engine == engine ? Visibility.Visible : Visibility.Collapsed;
            option.Control.Value = option.Read(Settings.Speech);
        }
    }

    private sealed record EngineOptionControl(
        string Engine, FrameworkElement Row, NumberBox Control, Func<LocalSpeechSettings, double> Read);
}
