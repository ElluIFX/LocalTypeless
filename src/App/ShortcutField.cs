using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using LocalTypeless.Core;
using Windows.System;

namespace LocalTypeless;

internal sealed class ShortcutField : StackPanel
{
    internal static event Action<ShortcutField?>? CaptureChanged;
    private readonly Button _key = new() { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _keyText = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _clear = new() { Content = new SymbolIcon { Symbol = Symbol.Cancel }, Padding = new Thickness(8, 5, 8, 5) };
    private readonly ComboBox _mode = new() { HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 136 };
    private readonly bool _showMode;
    private readonly bool _allowMouse;
    private readonly string _unsetTextKey;
    private readonly HashSet<uint> _keys = [];
    private Hotkey? _value;
    private bool _capturing;
    internal event Action? ValueChanged;
    private TriggerMode SelectedMode => !_showMode ? TriggerMode.Toggle : _mode.SelectedIndex switch
    {
        0 => TriggerMode.Hold,
        2 => TriggerMode.Hybrid,
        _ => TriggerMode.Toggle
    };

    internal Hotkey? Value => _value is null ? null : new(_value.Modifiers, _value.Keys, SelectedMode);

    internal ShortcutField(Hotkey? current, bool showMode = true, bool allowMouse = true, string? unsetTextKey = null)
    {
        _showMode = showMode;
        _allowMouse = allowMouse;
        _unsetTextKey = string.IsNullOrWhiteSpace(unsetTextKey) ? "Editor.ShortcutUnset" : unsetTextKey;
        Spacing = 6;
        _key.Content = _keyText;
        ToolTipService.SetToolTip(_key, L10n.Get("Editor.RecordKeys"));
        AutomationProperties.SetLiveSetting(_keyText, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_key, "ShortcutTrigger");
        AutomationProperties.SetAutomationId(_clear, "ShortcutClear");
        AutomationProperties.SetAutomationId(_mode, "ShortcutMode");
        var clearLabel = L10n.Get("Editor.ClearShortcut");
        AutomationProperties.SetName(_clear, clearLabel);
        ToolTipService.SetToolTip(_clear, clearLabel);
        AutomationProperties.SetName(_mode, L10n.Get("Editor.InteractionMode"));
        var combination = new Grid { ColumnSpacing = 4, Children = { _key, _clear } };
        combination.ColumnDefinitions.Add(new());
        combination.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(_clear, 1);
        if (_showMode)
        {
            _mode.Items.Add(L10n.Get("Editor.Hold"));
            _mode.Items.Add(L10n.Get("Editor.Toggle"));
            _mode.Items.Add(L10n.Get("Editor.Hybrid"));
            var row = new Grid { ColumnSpacing = 12, RowSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.RowDefinitions.Add(new() { Height = GridLength.Auto });
            row.RowDefinitions.Add(new() { Height = GridLength.Auto });
            Grid.SetColumn(_mode, 1);
            row.Children.Add(combination);
            row.Children.Add(_mode);
            row.SizeChanged += (_, args) =>
            {
                var stacked = args.NewSize.Width < 356;
                Grid.SetColumnSpan(combination, stacked ? 2 : 1);
                Grid.SetColumn(_mode, stacked ? 0 : 1);
                Grid.SetColumnSpan(_mode, stacked ? 2 : 1);
                Grid.SetRow(_mode, stacked ? 1 : 0);
            };
            Children.Add(row);
        }
        else
        {
            Children.Add(combination);
        }
        RestoreValue(current);
        _clear.Click += (_, _) =>
        {
            EndCapture();
            _value = null;
            UpdateDisplay();
            ValueChanged?.Invoke();
        };
        _key.Click += (_, _) =>
        {
            if (_capturing) EndCapture();
            else BeginCapture();
        };
        _key.PreviewKeyDown += (_, e) => CaptureRoutedKey(e, down: true);
        _key.PreviewKeyUp += (_, e) => CaptureRoutedKey(e, down: false);
        _key.LostFocus += (_, _) => EndCapture();
        Unloaded += (_, _) => EndCapture();
    }

    internal void RestoreValue(Hotkey? value)
    {
        _value = value;
        _mode.SelectionChanged -= ModeChanged;
        _mode.SelectedIndex = value?.Mode switch { TriggerMode.Hold => 0, TriggerMode.Hybrid => 2, _ => 1 };
        _mode.SelectionChanged += ModeChanged;
        UpdateDisplay();
    }

    private void ModeChanged(object sender, SelectionChangedEventArgs e) => ValueChanged?.Invoke();

    private void BeginCapture()
    {
        if (_capturing) return;
        _capturing = true;
        _keys.Clear();
        CaptureChanged?.Invoke(this);
        UpdateDisplay();
        _key.Focus(FocusState.Programmatic);
    }

    private void CaptureRoutedKey(KeyRoutedEventArgs e, bool down)
    {
        if (!_capturing) return;
        e.Handled = true;
        uint key = (uint)e.OriginalKey;
        if (key is > 0 and <= 0xFE)
            CaptureEdge(Hotkey.PhysicalKey((byte)key, e.KeyStatus.ScanCode, e.KeyStatus.IsExtendedKey), down);
    }

    internal void CaptureEdge(uint key, bool down)
    {
        if (!_capturing) return;
        if (!_allowMouse && key is >= 1 and <= 6) return;
        if (key == (uint)VirtualKey.Escape)
        {
            if (down) EndCapture();
            return;
        }
        if (key == (uint)VirtualKey.RightWindows) key = (uint)VirtualKey.LeftWindows;
        if (down)
        {
            if (_keys.Add(key)) UpdateDisplay();
        }
        else if (_keys.Contains(key))
        {
            _value = new(0, _keys.ToList(), SelectedMode);
            EndCapture();
            ValueChanged?.Invoke();
        }
    }

    private void EndCapture()
    {
        if (!_capturing) return;
        _capturing = false;
        UpdateDisplay();
        CaptureChanged?.Invoke(null);
    }

    private void UpdateDisplay()
    {
        string caption = _capturing
            ? _keys.Count == 0 ? L10n.Get("Editor.ShortcutRecording") :
                new Hotkey(0, _keys.ToList()).ToString()
            : _value?.ToString() ?? L10n.Get(_unsetTextKey);
        _keyText.Text = caption;
        if (!_capturing && _value is null)
            _keyText.Style = (Style)Application.Current.Resources["SecondaryText"];
        else _keyText.ClearValue(StyleProperty);
        AutomationProperties.SetName(_key, caption);
        FrameworkElementAutomationPeer.FromElement(_keyText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        _clear.IsEnabled = _capturing || _value is not null;
    }
}
