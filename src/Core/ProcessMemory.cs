using System.Runtime;
using System.Runtime.InteropServices;

namespace LocalTypeless.Core;

public static class ProcessMemory
{
    public static void Trim(bool aggressive = false)
    {
        try
        {
            if (aggressive)
            {
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            }
            else
            {
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: true);
            }

            SetProcessWorkingSetSizeEx(GetCurrentProcess(), new nint(-1), new nint(-1), 0);
        }
        catch
        {
            // Best-effort memory trim.
        }
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSizeEx(nint hProcess, nint dwMinimumWorkingSetSize, nint dwMaximumWorkingSetSize, uint flags);
}
