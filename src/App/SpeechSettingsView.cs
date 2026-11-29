using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenTypeless.Core;
using OpenTypeless.Speech;

namespace OpenTypeless;

public sealed class SpeechSettingsView : UserControl
{
    internal ComboBox ModelChoice { get; } = new() { Name = nameof(ModelChoice) };
    internal ComboBox LanguageChoice { get; } = new() { Name = nameof(LanguageChoice) };
    internal ComboBox ProviderChoice { get; } = new() { Name = nameof(ProviderChoice) };
    internal ComboBox AlignerProviderChoice { get; } = new() { Name = nameof(AlignerProviderChoice) };
    internal ComboBox AlignerDecoderChoice { get; } = new() { Name = nameof(AlignerDecoderChoice) };
    internal ToggleSwitch NormalizationChoice { get; } = new() { Name = nameof(NormalizationChoice) };
    internal ToggleSwitch GpuChoice { get; } = new() { Name = nameof(GpuChoice) };
    internal ToggleSwitch PreloadModelChoice { get; } = new() { Name = nameof(PreloadModelChoice) };
    internal ComboBox ReleaseModelChoice { get; } = new() { Name = nameof(ReleaseModelChoice) };
    internal NumberBox TemperatureChoice { get; } = new()
    {
        Name = nameof(TemperatureChoice),
        Minimum = 0,
        Maximum = 2,
        SmallChange = 0.1,
        LargeChange = 0.5,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline
    };
    internal SettingsGroup AdvancedEngineOptions { get; }
    internal SettingsGroup AdvancedRuntimeOptions { get; }
    internal SettingsGroup AdvancedAlignmentOptions { get; }
    internal FrameworkElement RecognitionOptions => AdvancedEngineOptions.Element;
    internal FrameworkElement AlignmentOptions => AdvancedAlignmentOptions.Element;
    internal Grid TemperatureOptions { get; }
    internal Grid NormalizationOptions { get; }
    internal Grid GpuOptions { get; }
    internal TextBlock ModelDescription { get; } = SettingsPageRegistry.Description();
    internal TextBlock RuntimeStatus { get; } = SettingsPageRegistry.Description(live: true);
    internal Dictionary<string, ModelPackageCard> ModelCards { get; } = new(StringComparer.Ordinal);
    internal ModelPackageCard AlignerCard { get; }
    internal ModelPackageCard PunctuationCard { get; }

    public SpeechSettingsView()
    {
        var registry = new SettingsPageRegistry();
        var recognition = registry.RegisterGroup("Settings.RecognitionOptionsTitle");
        recognition.RegisterRow(new("Settings.RecognitionModel", ModelChoice) { Description = ModelDescription });
        recognition.RegisterRow(new("Settings.RecognitionLanguage", LanguageChoice));
        AdvancedEngineOptions = recognition.RegisterExpander("Settings.AdvancedRecognition");
        RecognitionOptions.Name = nameof(RecognitionOptions);
        TemperatureOptions = AdvancedEngineOptions.RegisterRow(new("Settings.DecodeTemperature", TemperatureChoice)
        {
            Help = new("Settings.DecodeTemperatureHelp", L10n.Get("Settings.DecodeTemperatureHelpLabel"))
        }).Element;
        NormalizationOptions = AdvancedEngineOptions.RegisterRow(new("Settings.NormalizeSpeech", NormalizationChoice)).Element;

        var runtime = registry.RegisterGroup("SpeechOptions.RuntimeTitle");
        runtime.RegisterRow(new("Settings.EncoderBackend", ProviderChoice));
        GpuOptions = runtime.RegisterRow(new("Settings.UseVulkan", GpuChoice)).Element;
        runtime.RegisterRow(new("Settings.PreloadModel", PreloadModelChoice) { DescriptionKey = "Settings.PreloadModelHelp" });
        runtime.RegisterRow(new("Settings.ReleaseModel", ReleaseModelChoice)
        {
            DescriptionKey = "Settings.ReleaseModelHelp"
        });
        RuntimeStatus.Visibility = Visibility.Collapsed;
        runtime.RegisterContent(RuntimeStatus);
        AdvancedRuntimeOptions = runtime.RegisterExpander("SpeechOptions.AdvancedRuntime");

        var modelFiles = registry.RegisterGroup("Settings.ModelFiles");
        foreach (var model in SpeechModelStore.Models)
        {
            ModelCards.Add(model.Id, new(modelFiles, model.Id, model.DisplayName, "DownloadModel",
                model.DownloadUrl ?? SpeechModelStore.DownloadUrl, manualImport: !model.CanDownload));
        }

        AlignerCard = new(modelFiles, "forced-aligner", "Qwen3-ForcedAligner", "DownloadComponent");
        PunctuationCard = new(modelFiles, "punctuation", "CT-Transformer", "DownloadComponent");
        AdvancedAlignmentOptions = modelFiles.RegisterExpander("SpeechOptions.AlignmentTitle");
        AlignmentOptions.Name = nameof(AlignmentOptions);
        AdvancedAlignmentOptions.RegisterRow(new("SpeechOptions.AlignerEncoder", AlignerProviderChoice));
        AdvancedAlignmentOptions.RegisterRow(new("SpeechOptions.AlignerDecoder", AlignerDecoderChoice));

        Content = registry.Render();
    }
}

internal sealed class ModelPackageCard
{
    private static readonly string ImportGlyph = ((char)Symbol.OpenFile).ToString();
    private readonly string _downloadKey;
    private readonly TextBlock _state = SettingsPageRegistry.Description();
    private readonly TextBlock _path = SettingsPageRegistry.Description(selectable: true);
    private readonly TextBlock _status = SettingsPageRegistry.Description(live: true);
    private readonly ProgressBar _progress = new() { Maximum = 1, Visibility = Visibility.Collapsed };

    internal ModelPackageCard(SettingsGroup group, string id, string title, string downloadKey, string? sourceUrl = null,
        bool manualImport = false)
    {
        Title = title;
        _downloadKey = downloadKey;
        Download = ActionButton(id, "Download", downloadKey, "\uE896");
        Import = ActionButton(id, "Import", "ImportFolder", ImportGlyph);
        Open = ActionButton(id, "Open", "OpenModelFolder", "\uE838");
        Refresh = ActionButton(id, "Refresh", "RefreshInstallation", "\uE72C");
        Cancel = ActionButton(id, "Cancel", "Cancel", "\uE711");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4,
            Children = { Download, Import, Open, Refresh, Cancel } };
        var details = new List<FrameworkElement> { _path };
        if (sourceUrl is not null)
        {
            var source = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            source.Children.Add(new HyperlinkButton
            {
                Content = L10n.Get("Settings.ModelSource"),
                NavigateUri = new Uri(sourceUrl),
                Padding = new Thickness(0, 4, 0, 4)
            });
            if (manualImport)
                source.Children.Add(SettingsPageRegistry.HelpButton(new("Settings.ManualImportHelp", L10n.Get("Settings.ManualImportHelpLabel"))));
            details.Add(source);
        }
        details.Add(_status);
        details.Add(_progress);
        AutomationProperties.SetAutomationId(_progress, id + ".Progress");
        AutomationProperties.SetName(_progress, title + " · " + L10n.Get("Settings.ModelInstallProgress"));
        _status.Visibility = Visibility.Collapsed;
        Cancel.Visibility = Visibility.Collapsed;
        var row = group.RegisterRow(new(null, actions) { Description = _state, Details = details });
        row.Label.Text = title;
        Element = row.Element;
        Element.Visibility = Visibility.Collapsed;
    }

    internal string Title { get; }
    internal Grid Element { get; }
    internal Button Download { get; }
    internal Button Import { get; }
    internal Button Open { get; }
    internal Button Refresh { get; }
    internal Button Cancel { get; }
    internal void SetPath(string path) => _path.Text = path;

    internal void SetState(string state, bool installed, bool canDownload, bool available, bool transferring, bool cancelling)
    {
        _state.Text = state;
        SetAction(Download, installed ? "DownloadAgain" : _downloadKey, installed ? "\uE8EE" : "\uE896");
        SetAction(Import, installed ? "ReplaceFromFolder" : "ImportFolder", ImportGlyph);
        var actions = transferring ? Visibility.Collapsed : Visibility.Visible;
        Download.Visibility = canDownload ? actions : Visibility.Collapsed;
        Import.Visibility = Open.Visibility = Refresh.Visibility = actions;
        Download.IsEnabled = Import.IsEnabled = available;
        Cancel.Visibility = transferring ? Visibility.Visible : Visibility.Collapsed;
        Cancel.IsEnabled = !cancelling;
    }

    internal void SetProgress(string? message, double? progress = null)
    {
        _status.Text = message ?? "";
        _status.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        _progress.Visibility = progress.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (progress is { } fraction)
        {
            _progress.IsIndeterminate = fraction <= 0;
            _progress.Value = fraction;
        }
    }

    private Button ActionButton(string id, string action, string key, string glyph)
    {
        var button = new Button { Content = new FontIcon { FontSize = 15 }, Width = 34, MinHeight = 32, Padding = new Thickness(0) };
        AutomationProperties.SetAutomationId(button, id + "." + action);
        SetAction(button, key, glyph);
        return button;
    }

    private void SetAction(Button button, string key, string glyph)
    {
        var label = L10n.Get("Settings." + key);
        ((FontIcon)button.Content).Glyph = glyph;
        AutomationProperties.SetName(button, Title + " · " + label);
        ToolTipService.SetToolTip(button, label);
    }
}
