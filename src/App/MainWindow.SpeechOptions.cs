using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using LocalTypeless.Core;

namespace LocalTypeless;

public sealed partial class MainWindow
{
    private readonly List<EngineOptionControl> _engineOptionControls = [];

    private void SetupEngineOptions()
    {
        var recognition = _speechView.AdvancedEngineOptions;
        var runtime = _speechView.AdvancedRuntimeOptions;
        var alignment = _speechView.AdvancedAlignmentOptions;
        AddEngineOption(recognition, "qwen_asr", "QwenContext", LocalSpeechSettings.QwenContextRange, 256,
            settings => settings.QwenContextLength, (settings, value) => settings with { QwenContextLength = (int)Math.Round(value) });
        AddEngineOption(recognition, "qwen_asr", "QwenSegment", LocalSpeechSettings.QwenSegmentRange, 1,
            settings => settings.QwenSegmentSeconds, (settings, value) => settings with { QwenSegmentSeconds = (int)Math.Round(value) });
        AddEngineToggle(recognition, "fun_asr_nano", "FunCtc",
            settings => settings.FunUseCtc, (settings, value) => settings with { FunUseCtc = value });
        AddEngineOption(recognition, "fun_asr_nano", "FunSimilarity", LocalSpeechSettings.FunSimilarityRange, 0.05,
            settings => settings.FunHotwordSimilarity, (settings, value) => settings with { FunHotwordSimilarity = value },
            enabled: settings => settings.FunUseCtc);
        AddEngineOption(recognition, "fun_asr_nano", "FunMaxHotwords", LocalSpeechSettings.FunHotwordCountRange, 1,
            settings => settings.FunMaxHotwords, (settings, value) => settings with { FunMaxHotwords = (int)Math.Round(value) },
            enabled: settings => settings.FunUseCtc);
        AddEngineOption(recognition, "fun_asr_nano", "FunTokenLimit", LocalSpeechSettings.FunTokenLimitRange, 32,
            settings => settings.FunTokenLimit, (settings, value) => settings with { FunTokenLimit = (int)Math.Round(value) });
        AddEngineOption(recognition, "sensevoice", "SenseCandidates", LocalSpeechSettings.SenseVoiceCandidateRange, 1,
            settings => settings.SenseVoiceCandidateCount, (settings, value) => settings with { SenseVoiceCandidateCount = (int)Math.Round(value) });

        AddEngineOption(runtime, "qwen_asr", "DirectMlPadding", LocalSpeechSettings.DirectMlPaddingRange, 1,
            settings => settings.QwenDirectMlPaddingSeconds, (settings, value) => settings with { QwenDirectMlPaddingSeconds = (int)Math.Round(value) },
            enabled: UsesDirectMl, automationId: "QwenDirectMlPadding");
        AddEngineToggle(runtime, "qwen_asr", "VulkanFp32",
            settings => settings.QwenVulkanForceFp32, (settings, value) => settings with { QwenVulkanForceFp32 = value },
            enabled: UsesVulkan, automationId: "QwenVulkanFp32");
        AddEngineOption(runtime, "fun_asr_nano", "DirectMlPadding", LocalSpeechSettings.DirectMlPaddingRange, 1,
            settings => settings.FunDirectMlPaddingSeconds, (settings, value) => settings with { FunDirectMlPaddingSeconds = (int)Math.Round(value) },
            enabled: UsesDirectMl, automationId: "FunDirectMlPadding");
        AddEngineToggle(runtime, "fun_asr_nano", "VulkanFp32",
            settings => settings.FunVulkanForceFp32, (settings, value) => settings with { FunVulkanForceFp32 = value },
            enabled: UsesVulkan, automationId: "FunVulkanFp32");
        AddEngineOption(runtime, "fun_asr_nano", "FunDecoderThreads", LocalSpeechSettings.FunDecoderThreadsRange, 1,
            settings => settings.FunDecoderThreads, (settings, value) => settings with { FunDecoderThreads = (int)Math.Round(value) });
        AddEngineOption(runtime, "sensevoice", "DirectMlPadding", LocalSpeechSettings.DirectMlPaddingRange, 1,
            settings => settings.SenseVoiceDirectMlPaddingSeconds, (settings, value) => settings with { SenseVoiceDirectMlPaddingSeconds = (int)Math.Round(value) },
            enabled: UsesDirectMl, automationId: "SenseVoiceDirectMlPadding");
        AddEngineOption(runtime, "paraformer", "ParaformerThreads", LocalSpeechSettings.ParaformerCpuThreadsRange, 1,
            settings => settings.ParaformerCpuThreads, (settings, value) => settings with { ParaformerCpuThreads = (int)Math.Round(value) });

        AddEngineOption(alignment, null, "AlignerContext", LocalSpeechSettings.AlignerContextRange, 256,
            settings => settings.AlignerContextLength, (settings, value) => settings with { AlignerContextLength = (int)Math.Round(value) });
        AddEngineOption(alignment, null, "DirectMlPadding", LocalSpeechSettings.DirectMlPaddingRange, 1,
            settings => settings.AlignerDirectMlPaddingSeconds, (settings, value) => settings with { AlignerDirectMlPaddingSeconds = (int)Math.Round(value) },
            enabled: settings => settings.AlignerEncoder == AlignmentEncoderBackend.DirectMl ||
                settings.AlignerEncoder == AlignmentEncoderBackend.MatchRecognition && UsesDirectMl(settings),
            automationId: "AlignerDirectMlPadding");
        AddEngineOption(alignment, null, "AlignerIdle", LocalSpeechSettings.AlignerIdleRange, 1,
            settings => settings.AlignerIdleSeconds, (settings, value) => settings with { AlignerIdleSeconds = (int)Math.Round(value) });

        var encoder = _speechView.AlignerProviderChoice;
        var decoder = _speechView.AlignerDecoderChoice;
        var matchLabel = L10n.Get("SpeechOptions.MatchRecognition");
        AddOption(encoder, nameof(AlignmentEncoderBackend.MatchRecognition), matchLabel);
        AddOption(encoder, nameof(AlignmentEncoderBackend.Cpu), "CPU");
        AddOption(encoder, nameof(AlignmentEncoderBackend.DirectMl), "DirectML");
        AddOption(decoder, nameof(AlignmentDecoderBackend.MatchRecognition), matchLabel);
        AddOption(decoder, nameof(AlignmentDecoderBackend.Cpu), "CPU");
        AddOption(decoder, nameof(AlignmentDecoderBackend.Vulkan), "Vulkan");
        encoder.SelectionChanged += (_, _) =>
        {
            if (!_refreshingSettings && encoder.SelectedItem is ComboBoxItem { Tag: string option } &&
                Enum.TryParse<AlignmentEncoderBackend>(option, out var backend))
                ChangeSetting(Settings with { Speech = Settings.Speech with { AlignerEncoder = backend } });
        };
        decoder.SelectionChanged += (_, _) =>
        {
            if (!_refreshingSettings && decoder.SelectedItem is ComboBoxItem { Tag: string option } &&
                Enum.TryParse<AlignmentDecoderBackend>(option, out var backend))
                ChangeSetting(Settings with { Speech = Settings.Speech with { AlignerDecoder = backend } });
        };
    }

    private static bool UsesDirectMl(LocalSpeechSettings settings) =>
        string.Equals(settings.OnnxProvider, "DML", StringComparison.OrdinalIgnoreCase);

    private static bool UsesVulkan(LocalSpeechSettings settings) =>
        settings.UseGpu || settings.AlignerDecoder == AlignmentDecoderBackend.Vulkan;

    private void AddEngineOption(SettingsGroup group, string? engine, string key,
        (double Minimum, double Maximum) range, double step,
        Func<LocalSpeechSettings, double> read, Func<LocalSpeechSettings, double, LocalSpeechSettings> write,
        Func<LocalSpeechSettings, bool>? enabled = null, string? automationId = null)
    {
        var control = new NumberBox
        {
            Minimum = range.Minimum,
            Maximum = range.Maximum,
            SmallChange = step,
            LargeChange = step * 4,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline
        };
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

        var row = RegisterEngineOption(group, key, control, automationId);
        _engineOptionControls.Add(new(engine, row, settings =>
        {
            control.IsEnabled = enabled?.Invoke(settings) ?? true;
            control.Value = read(settings);
        }));
    }

    private void AddEngineToggle(SettingsGroup group, string engine, string key,
        Func<LocalSpeechSettings, bool> read, Func<LocalSpeechSettings, bool, LocalSpeechSettings> write,
        Func<LocalSpeechSettings, bool>? enabled = null, string? automationId = null)
    {
        var control = new ToggleSwitch();
        control.Toggled += (_, _) =>
        {
            if (!_refreshingSettings)
                ChangeSetting(Settings with { Speech = write(Settings.Speech, control.IsOn) });
        };
        var row = RegisterEngineOption(group, key, control, automationId);
        _engineOptionControls.Add(new(engine, row, settings =>
        {
            control.IsEnabled = enabled?.Invoke(settings) ?? true;
            control.IsOn = read(settings);
        }));
    }

    private static Grid RegisterEngineOption(SettingsGroup group, string key, Control control, string? automationId)
    {
        string titleKey = "SpeechOptions." + key;
        return group.RegisterRow(new(titleKey, control)
        {
            Help = new(titleKey + "Help", L10n.Get("SpeechOptions.HelpLabel", L10n.Get(titleKey))),
            AutomationId = automationId ?? key
        }).Element;
    }

    private void RefreshEngineOptions(string engine)
    {
        foreach (var option in _engineOptionControls)
        {
            option.Row.Visibility = option.Engine is null || option.Engine == engine ? Visibility.Visible : Visibility.Collapsed;
            option.Refresh(Settings.Speech);
        }
        SelectOption(_speechView.AlignerProviderChoice, Settings.Speech.AlignerEncoder.ToString());
        SelectOption(_speechView.AlignerDecoderChoice, Settings.Speech.AlignerDecoder.ToString());
    }

    private sealed record EngineOptionControl(
        string? Engine, FrameworkElement Row, Action<LocalSpeechSettings> Refresh);
}
