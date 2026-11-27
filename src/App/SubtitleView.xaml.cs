using Microsoft.UI.Xaml.Controls;

namespace OpenTypeless;

public sealed partial class SubtitleView : UserControl
{
    public SubtitleView() => InitializeComponent();
}

public sealed record CueRow(string Stamp, string Text);
