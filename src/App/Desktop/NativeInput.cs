using System.Runtime.InteropServices;

namespace OpenTypeless.Desktop;

internal static class NativeInput
{
    private static readonly int InputSize = Marshal.SizeOf<Input>();
    internal static Input Keyboard(ushort key, ushort scan, uint flags) => new()
    {
        Type = 1,
        Data = new() { Keyboard = new() { VirtualKey = key, Scan = scan, Flags = flags } }
    };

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
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
}
