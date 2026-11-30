using System.Runtime.InteropServices;

namespace LocalTypeless.Desktop;

internal static class DiagnosticLog
{
    private static readonly object Gate = new();

    internal static void Failure(string operation, Exception exception) =>
        Write(operation, $"{exception.GetType().Name} 0x{Marshal.GetHRForException(exception):X8}");

    // Callers pass operation codes and system error numbers only.
    internal static void Write(string operation, string status)
    {
        try
        {
            lock (Gate)
            {
                var directory = Path.Combine(PortableResources.DirectoryPath, "Config");
                Directory.CreateDirectory(directory);
                var file = new FileInfo(Path.Combine(directory, "diagnostics.log"));
                if (file.Exists && file.Length >= 1024 * 1024)
                    File.Move(file.FullName, Path.Combine(directory, "diagnostics.previous.log"), true);
                File.AppendAllText(file.FullName, $"{DateTimeOffset.UtcNow:O} {operation} {status}{Environment.NewLine}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(ex.GetType().Name);
        }
    }
}
