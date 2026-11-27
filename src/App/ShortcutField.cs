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
    internal static event Action<ShortcutField?>? CaptureChanged;
    private readonly Button _key = new();
    private readonly ComboBox _mode = new() { Header = "交互模式", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly HashSet<uint> _keys = [];
    private uint _modifiers;
    private Hotkey? _value;
    private bool _capturing;
    private TriggerMode SelectedMode => _mode.SelectedIndex switch
    {
        0 => TriggerMode.Hold,
        2 => TriggerMode.Hybrid,
        _ => TriggerMode.Toggle
    };

    internal Hotkey? Value
    {
        get => _value is null ? null : new(_value.Modifiers, _value.Keys, SelectedMode);
        set
        {
            _value = value;
            _mode.SelectedIndex = value?.Mode switch
            {
                TriggerMode.Hold => 0,
                TriggerMode.Hybrid => 2,
                _ => 1
            };
            _key.Content = value?.ToString() ?? "录入按键";
            UpdateHint();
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
        _mode.Items.Add("长按说话");
        _mode.Items.Add("点击切换");
        _mode.Items.Add("两者均可");
        Children.Add(_mode);
        Children.Add(_hint);
        Value = current;
        _key.Click += (_, _) => BeginCapture();
        _key.PreviewKeyDown += KeyDownDuringCapture;
        _key.PreviewKeyUp += (_, e) =>
        {
            if (!_capturing) return;
            e.Handled = true;
            if (_keys.Count > 0 || _modifiers != 0) FinishCapture();
        };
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
        CaptureChanged?.Invoke(this);
        _key.Content = "按住组合，再松开";
        _hint.Visibility = Visibility.Collapsed;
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

    internal void CaptureMouseEdge(uint key, bool down)
    {
        if (!_capturing) return;
        if (down)
        {
            _keys.Add(key);
            ShowChord();
        }
        else if (_keys.Contains(key))
        {
            FinishCapture();
        }
    }

    private void ShowChord() => _key.Content = new Hotkey(_modifiers, _keys.ToList()).ToString();
    private void FinishCapture()
    {
        _value = new(_modifiers, _keys.ToList(), SelectedMode);
        EndCapture();
    }

    private void EndCapture()
    {
        if (!_capturing) return;
        _capturing = false;
        _key.Content = _value?.ToString() ?? "录入按键";
        UpdateHint();
        CaptureChanged?.Invoke(null);
    }

    private void UpdateHint()
    {
        if (_value is not { } binding)
        {
            _hint.Visibility = Visibility.Collapsed;
            return;
        }

        var keys = binding.Keys;
        var hints = new List<string>();
        if (keys.Any(IsSideButton) && (binding.Modifiers != 0 || keys.Any(key => !IsSideButton(key))))
            hints.Add("先按住键盘键，再按鼠标侧键，避免提前触发鼠标导航");
        if (keys.Count > 1 && binding.Modifiers == 0 && keys.Any(IsPrintableKey))
            hints.Add("先按下的字符键可能输入到原应用");
        _hint.Text = string.Join("\n", hints);
        _hint.Visibility = hints.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static bool IsSideButton(uint key) => key is 5 or 6;

    private static bool IsPrintableKey(uint key) => key is 0x20 or >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A
        or >= 0x60 and <= 0x6F or >= 0xBA and <= 0xC0 or >= 0xDB and <= 0xDF or 0xE2;
}
