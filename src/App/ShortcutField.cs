using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using OpenTypeless.Core;
using Windows.System;
using Windows.UI.Core;

namespace OpenTypeless;

internal sealed class ShortcutField : StackPanel
{
    internal static event Action<bool>? CaptureChanged;
    private readonly Button _key = new();
    private readonly ComboBox _mode = new() { Header = "交互模式", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly HashSet<uint> _keys = [];
    private uint _modifiers;
    private Hotkey? _value;
    private bool _capturing;
    internal Hotkey? Value
    {
        get => _value is null ? null : new(_value.Modifiers, _value.Keys, (TriggerMode)_mode.SelectedValue);
        set
        {
            _value = value;
            _mode.SelectedValue = value?.Mode ?? TriggerMode.Toggle;
            _key.Content = value?.ToString() ?? "录入按键";
        }
    }

    internal ShortcutField(Hotkey? current)
    {
        Spacing = 6;
        Children.Add(new TextBlock { Text = "按键组合" });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(_key);
        Children.Add(row);
        var clear = new Button { Content = "清除" };
        clear.Click += (_, _) => { EndCapture(); Value = null; };
        row.Children.Add(clear);
        foreach (var (mode, name) in new[] { (TriggerMode.Hold, "长按说话"), (TriggerMode.Toggle, "点击切换"), (TriggerMode.Hybrid, "两者均可") })
            _mode.Items.Add(new ComboBoxItem { Content = name, Tag = mode });
        _mode.SelectedValuePath = "Tag";
        Children.Add(_mode);
        Value = current;
        _key.Click += (_, _) => BeginCapture();
        _key.PreviewKeyDown += KeyDownDuringCapture;
        _key.PreviewKeyUp += (_, e) =>
        {
            if (!_capturing) return;
            e.Handled = true;
            if (_keys.Count > 0 || _modifiers != 0) FinishCapture();
        };
        _key.AddHandler(PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (!_capturing) return;
            var point = e.GetCurrentPoint(_key);
            var properties = point.Properties;
            if (!properties.IsXButton1Pressed && !properties.IsXButton2Pressed) return;
            _modifiers = CurrentModifiers();
            if (properties.IsXButton1Pressed) _keys.Add(5);
            if (properties.IsXButton2Pressed) _keys.Add(6);
            ShowChord();
            _key.CapturePointer(e.Pointer);
            e.Handled = true;
        }), true);
        _key.AddHandler(PointerReleasedEvent, new PointerEventHandler((_, e) =>
        {
            if (!_capturing || !_keys.Overlaps([5u, 6u])) return;
            FinishCapture();
            _key.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
        }), true);
        _key.LostFocus += (_, _) => EndCapture();
        Unloaded += (_, _) => EndCapture();
    }

    private static bool Down(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private static uint CurrentModifiers() => (Down(VirtualKey.Control) ? 2u : 0u) | (Down(VirtualKey.Menu) ? 1u : 0u)
        | (Down(VirtualKey.Shift) ? 4u : 0u) | (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows) ? 8u : 0u);

    private void BeginCapture()
    {
        if (_capturing) return;
        _capturing = true;
        _keys.Clear();
        _modifiers = 0;
        CaptureChanged?.Invoke(true);
        _key.Content = "按住组合，再松开";
        _key.Focus(FocusState.Programmatic);
    }

    private void KeyDownDuringCapture(object sender, KeyRoutedEventArgs e)
    {
        if (!_capturing) return;
        e.Handled = true;
        if (e.Key == VirtualKey.Escape) { EndCapture(); return; }
        _modifiers = CurrentModifiers();
        uint key = (uint)e.OriginalKey;
        if (key is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or >= 0xA0 and <= 0xA5)
        {
            if (_modifiers != 0) ShowChord();
            return;
        }
        if (key is 0 or > 254) return;
        _keys.Add(key);
        ShowChord();
    }

    private void ShowChord() => _key.Content = new Hotkey(_modifiers, _keys.ToList()).ToString();
    private void FinishCapture()
    {
        _value = new(_modifiers, _keys.ToList(), (TriggerMode)_mode.SelectedValue);
        EndCapture();
    }

    private void EndCapture()
    {
        if (!_capturing) return;
        _capturing = false;
        _key.Content = _value?.ToString() ?? "录入按键";
        CaptureChanged?.Invoke(false);
    }
}
