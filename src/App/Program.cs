using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using LocalTypeless.Speech.Native;
using WinRT;

namespace LocalTypeless;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            if (string.Equals(args[0], "--speech-worker", StringComparison.OrdinalIgnoreCase))
                return RunOnMtaThread(() => NativeSpeechHost.RunSpeechWorker(args));
            if (string.Equals(args[0], "--aligner-worker", StringComparison.OrdinalIgnoreCase))
                return RunOnMtaThread(() => NativeSpeechHost.RunAlignerWorker(args));
        }

        ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        return 0;
    }

    private static int RunOnMtaThread(Func<int> entry)
    {
        var exitCode = 1;
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try { exitCode = entry(); }
            catch (Exception ex) { captured = ex; }
        })
        {
            IsBackground = false
        };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        thread.Join();
        if (captured is not null)
            throw new InvalidOperationException("Speech worker thread failed.", captured);
        return exitCode;
    }
}
