using System.Runtime.InteropServices;
using LocalTypeless.Core;

namespace LocalTypeless.Desktop;

internal static class NativeInput
{
    private const uint KeyEventExtendedKey = 0x0001;
    private const uint KeyEventKeyUp = 0x0002;
    private static readonly int InputSize = Marshal.SizeOf<Input>();
    internal static Input Keyboard(ushort key, ushort scan, uint flags) => new()
    {
        Type = 1,
        Data = new() { Keyboard = new() { VirtualKey = key, Scan = scan, Flags = flags } }
    };

    internal static void SendKeyChord(Hotkey chord)
    {
        var keys = chord.MatchingKeys().Where(k => k is >= 8 and <= 0xFE).Distinct().ToArray();
        if (keys.Length == 0) return;

        var inputs = new Input[keys.Length * 2];
        var index = 0;
        foreach (var vk in keys)
        {
            var scan = (ushort)MapVirtualKeyW(vk, 0);
            var ext = IsExtendedKey(vk) ? KeyEventExtendedKey : 0u;
            inputs[index++] = Keyboard(vk, scan, ext);
        }
        for (var i = keys.Length - 1; i >= 0; i--)
        {
            var vk = keys[i];
            var scan = (ushort)MapVirtualKeyW(vk, 0);
            var ext = IsExtendedKey(vk) ? KeyEventExtendedKey : 0u;
            inputs[index++] = Keyboard(vk, scan, ext | KeyEventKeyUp);
        }
        Send(inputs, index);
    }

    private static bool IsExtendedKey(byte vk) => vk is
        0x21 or 0x22 or 0x23 or 0x24 or // PgUp, PgDn, End, Home
        0x25 or 0x26 or 0x27 or 0x28 or // Arrows
        0x2D or 0x2E or                 // Ins, Del
        0x5B or 0x5C or 0x5D or         // LWin, RWin, Apps
        0xA3 or 0xA5 or                 // RCtrl, RAlt
        0x6F;                           // Numpad /

    internal static Input MouseButton(byte key, bool down) => new()
    {
        Data = new()
        {
            Mouse = new()
            {
                Data = key == 4 ? 0u : (uint)(key - 4),
                Flags = key == 4 ? (down ? 0x20u : 0x40u) : (down ? 0x80u : 0x100u)
            }
        }
    };

    internal static uint Send(params Input[] inputs) => Send(inputs, inputs.Length);

    internal static uint Send(Input[] inputs, int count) => SendInput((uint)count, inputs, InputSize);

    internal static nint TargetWindow(Input input)
    {
        if (input.Type == 1)
            return TryReadGuiThread(0, out var state) ? state.Focus : 0;
        return GetCursorPos(out var point) ? WindowFromPoint(point) : 0;
    }

    internal static bool TryReadGuiThread(uint thread, out GuiThreadInfo state)
    {
        state = new() { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        return GetGUIThreadInfo(thread, ref state);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GuiThreadInfo
    {
        public uint Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int CaretLeft, CaretTop, CaretRight, CaretBottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Input { public uint Type; public InputData Data; }

    [StructLayout(LayoutKind.Explicit)]
    internal struct InputData
    {
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KeyboardInput
    {
        public ushort VirtualKey, Scan;
        public uint Flags, Time;
        public nuint Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MouseInput
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public nuint Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
}
