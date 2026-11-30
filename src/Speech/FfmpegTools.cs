using System.Diagnostics;
using LocalTypeless.Core;

namespace LocalTypeless.Speech;

public sealed record FfmpegTools(string FfmpegPath, string FfprobePath)
{
    public static FfmpegTools? Find(string? ffmpegPath = null)
    {
        if (!string.IsNullOrWhiteSpace(ffmpegPath))
        {
            var executable = Path.GetFullPath(ffmpegPath);
            return FromExecutable(executable);
        }

        var searchPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        var folders = searchPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Prepend(Path.Combine(PortableResources.DirectoryPath, "FFmpeg"))
            .Prepend(Path.Combine(AppContext.BaseDirectory, "FFmpeg"))
            .Prepend(AppContext.BaseDirectory);
        foreach (var folder in folders)
        {
            if (!Path.IsPathFullyQualified(folder))
            {
                continue;
            }
            var tools = FromExecutable(Path.Combine(folder, "ffmpeg.exe"));
            if (tools is not null)
            {
                return tools;
            }
        }
        return null;
    }

    private static FfmpegTools? FromExecutable(string executable)
    {
        var probe = Path.Combine(Path.GetDirectoryName(executable)!, "ffprobe.exe");
        return File.Exists(executable) && File.Exists(probe) ? new FfmpegTools(executable, probe) : null;
    }

    internal static Process Start(string executable, params string[] arguments)
    {
        var settings = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            settings.ArgumentList.Add(argument);
        }
        return Process.Start(settings) ?? throw new InvalidOperationException(L10n.Get("Core.ProcessStartFailed", Path.GetFileName(executable)));
    }

    internal static void Terminate(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException) when (process.HasExited)
        {
        }
        catch (System.ComponentModel.Win32Exception) when (process.HasExited)
        {
        }
    }
}
