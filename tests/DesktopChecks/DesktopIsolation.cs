using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenTypeless.DesktopChecks;

internal static class DesktopIsolation
{
    private const uint ReadObjects = 0x0001;
    private const uint Switch = 0x0100;
    private const uint FullDesktopAccess = 0x000F01FF;
    private const uint MaximumAllowed = 0x02000000;
    private const string TestStationPrefix = "OpenTypeless_Clipboard_";

    public static int Run(string mode)
    {
        var previous = OpenInputDesktop(0, false, ReadObjects | Switch);
        if (previous == 0) return ReportWin32Error("open the active desktop");
        var name = $"OpenTypeless_Checks_{Environment.ProcessId}";
        var desktop = CreateDesktop(name, 0, 0, 0, FullDesktopAccess, 0);
        try
        {
            if (desktop == 0) return ReportWin32Error("open the isolated desktop");
            if (!SwitchDesktop(desktop)) return ReportWin32Error("activate the isolated desktop");
            return RunWorker(mode, $"WinSta0\\{name}");
        }
        finally
        {
            if (desktop != 0)
            {
                if (!SwitchDesktop(previous)) ReportWin32Error("restore the original desktop");
                CloseDesktop(desktop);
            }
            CloseDesktop(previous);
        }
    }

    public static int RunClipboard()
    {
        var previous = GetProcessWindowStation();
        var name = $"{TestStationPrefix}{Environment.ProcessId}";
        var station = CreateWindowStation(name, 0, MaximumAllowed, 0);
        if (station == 0) return ReportWin32Error("create a private clipboard window station");
        nint desktop = 0;
        try
        {
            if (!SetProcessWindowStation(station)) return ReportWin32Error("open the private clipboard window station");
            try { desktop = CreateDesktop("Default", 0, 0, 0, FullDesktopAccess, 0); }
            finally { SetProcessWindowStation(previous); }
            if (desktop == 0) return ReportWin32Error("create the private clipboard desktop");
            return RunWorker("--clipboard-worker", $"{name}\\Default");
        }
        finally
        {
            if (desktop != 0) CloseDesktop(desktop);
            CloseWindowStation(station);
        }
    }

    public static bool HasPrivateClipboard()
    {
        var name = new StringBuilder(256);
        return GetUserObjectInformation(GetProcessWindowStation(), 2, name, (uint)(name.Capacity * sizeof(char)), out _) &&
            name.ToString().StartsWith(TestStationPrefix, StringComparison.Ordinal);
    }

    private static int RunWorker(string mode, string desktop)
    {
        var log = Path.GetTempFileName();
        try
        {
            var startup = new StartupInfo { Size = (uint)Marshal.SizeOf<StartupInfo>(), Desktop = desktop };
            var command = new StringBuilder($"\"{Environment.ProcessPath}\" {mode} --result \"{log}\"");
            if (!CreateProcess(null, command, 0, 0, false, 0, 0, null, ref startup, out var child))
                return ReportWin32Error("start the isolated test worker");
            try
            {
                if (WaitForSingleObject(child.Process, 25_000) != 0)
                {
                    TerminateProcess(child.Process, 1);
                    Console.Error.WriteLine("The isolated test worker timed out.");
                    return 1;
                }
                Console.Write(File.ReadAllText(log));
                return GetExitCodeProcess(child.Process, out var code) ? unchecked((int)code) : 1;
            }
            finally { CloseHandle(child.Thread); CloseHandle(child.Process); }
        }
        finally { File.Delete(log); }
    }

    private static int ReportWin32Error(string context)
    {
        Console.Error.WriteLine($"Failed to {context}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
        return 1;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public uint Size;
        public string? Reserved, Desktop, Title;
        public uint X, Y, Width, Height, XChars, YChars, Fill, Flags;
        public ushort Show, ReservedLength;
        public nint ReservedBytes, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { public nint Process, Thread; public uint ProcessId, ThreadId; }

    [DllImport("user32.dll", SetLastError = true)] private static extern nint OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateDesktop(string name, nint device, nint mode, uint flags, uint access, nint attributes);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SwitchDesktop(nint desktop);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll")] private static extern nint GetProcessWindowStation();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowStation(string name, uint flags, uint access, nint attributes);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetProcessWindowStation(nint station);
    [DllImport("user32.dll")] private static extern bool CloseWindowStation(nint station);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(nint handle, int index, StringBuilder value, uint size, out uint needed);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateProcess(string? application, StringBuilder command, nint processAttributes, nint threadAttributes, bool inherit, uint flags, nint environment, string? directory, ref StartupInfo startup, out ProcessInfo process);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(nint handle, uint timeout);
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(nint handle, uint code);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(nint handle, out uint code);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
}
