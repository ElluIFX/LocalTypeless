using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using LocalTypeless.Core;
using LocalTypeless.Desktop;

namespace LocalTypeless;

public sealed class CopyButton : Button
{
    private readonly FontIcon _icon = new() { FontSize = 15 };
    private DispatcherQueueTimer? _reset;

    public CopyButton()
    {
        DefaultStyleKey = typeof(Button);
        Style = (Style)Application.Current.Resources["CopyButtonStyle"];
        Content = _icon;
        ResetFeedback();
        Unloaded += (_, _) =>
        {
            _reset?.Stop();
            ResetFeedback();
        };
    }

    internal void CopyText(string text, nint owner)
    {
        var copied = DesktopClipboard.WriteText(text, owner);
        _icon.Glyph = copied ? "\uE8FB" : "\uE711";
        _icon.Style = (Style)Application.Current.Resources[copied ? "CopySuccessIconStyle" : "CopyFailureIconStyle"];
        SetLabel(L10n.Get(copied ? "Desktop.ResultCopied" : "Desktop.ClipboardBusy"));
        if (_reset is null)
        {
            _reset = DispatcherQueue.CreateTimer();
            _reset.Interval = TimeSpan.FromMilliseconds(1400);
            _reset.IsRepeating = false;
            _reset.Tick += (_, _) => ResetFeedback();
        }
        _reset.Stop();
        _reset.Start();
    }

    private void ResetFeedback()
    {
        _icon.Glyph = "\uE8C8";
        _icon.ClearValue(StyleProperty);
        SetLabel(L10n.Get("Settings.Copy"));
    }

    private void SetLabel(string label)
    {
        AutomationProperties.SetName(this, label);
        ToolTipService.SetToolTip(this, label);
    }
}
