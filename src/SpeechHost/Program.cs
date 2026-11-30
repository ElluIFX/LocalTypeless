using LocalTypeless.Speech.Native;

namespace LocalTypeless.SpeechHost;

internal static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--aligner-worker", StringComparison.OrdinalIgnoreCase))
            return NativeSpeechHost.RunAlignerWorker(args);

        return NativeSpeechHost.RunSpeechWorker(args);
    }
}
