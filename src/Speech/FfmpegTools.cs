using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using LocalTypeless.Core;

namespace LocalTypeless.Speech;

public sealed record FfmpegTools(string FfmpegPath, string FfprobePath)
{
    public const string OfficialDownloadUrl = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";
    public const string OfficialSourcePage = "https://www.gyan.dev/ffmpeg/builds/";
    private static readonly string[] DownloadCandidates =
    [
        OfficialDownloadUrl,
        "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip",
        "https://gh-proxy.com/https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip",
        "https://ghfast.top/https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip"
    ];

    public static string ManagedDirectory => Path.Combine(PortableResources.DirectoryPath, "FFmpeg");

    public static bool IsManagedReady() => FromExecutable(Path.Combine(ManagedDirectory, "ffmpeg.exe")) is not null;

    public static FfmpegTools? Find(string? ffmpegPath = null)
    {
        if (!string.IsNullOrWhiteSpace(ffmpegPath))
        {
            var executable = Path.GetFullPath(ffmpegPath);
            return FromExecutable(executable);
        }

        var searchPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        var folders = searchPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Prepend(ManagedDirectory);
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

    public static async Task InstallAsync(IProgress<double>? progress = null, ProxySettings? proxy = null, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(PortableResources.DirectoryPath);
        var staging = Directory.CreateTempSubdirectory("LocalTypeless-ffmpeg-");
        try
        {
            var archivePath = Path.Combine(staging.FullName, "ffmpeg-release-essentials.zip");
            using var handler = CreateDownloadHandler(proxy);
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("LocalTypeless/1.0");

            Exception? lastDownloadError = null;
            var downloaded = false;
            for (int index = 0; index < DownloadCandidates.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (File.Exists(archivePath))
                {
                    try { File.Delete(archivePath); } catch { }
                }

                try
                {
                    using var response = await http.GetAsync(DownloadCandidates[index], HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    var total = response.Content.Headers.ContentLength ?? -1L;
                    await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    await using var output = new FileStream(archivePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                    var buffer = new byte[81920];
                    long received = 0;
                    int read;
                    while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        received += read;
                        if (total > 0) progress?.Report(Math.Clamp((double)received / total * 0.8, 0, 0.8));
                    }
                    downloaded = true;
                    break;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (index < DownloadCandidates.Length - 1)
                {
                    lastDownloadError = ex;
                }
            }
            if (!downloaded && lastDownloadError is not null)
                throw lastDownloadError;

            var extracted = Path.Combine(staging.FullName, "extracted");
            Directory.CreateDirectory(extracted);
            var hasFfmpeg = false;
            var hasFfprobe = false;
            using (var zip = ZipFile.OpenRead(archivePath))
            {
                foreach (var entry in zip.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entry.Name.Length == 0) continue;
                    string? targetName = entry.Name switch
                    {
                        var n when n.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase) => "ffmpeg.exe",
                        var n when n.Equals("ffprobe.exe", StringComparison.OrdinalIgnoreCase) => "ffprobe.exe",
                        var n when n.Equals("LICENSE", StringComparison.OrdinalIgnoreCase) => "LICENSE",
                        _ => null
                    };
                    if (targetName is null) continue;
                    var dest = Path.Combine(extracted, targetName);
                    await using var entryStream = entry.Open();
                    await using var fileStream = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                    await entryStream.CopyToAsync(fileStream, cancellationToken).ConfigureAwait(false);
                    if (targetName == "ffmpeg.exe") hasFfmpeg = true;
                    else if (targetName == "ffprobe.exe") hasFfprobe = true;
                }
            }

            if (!hasFfmpeg || !hasFfprobe)
                throw new InvalidDataException(L10n.Get("Core.FfmpegPairRequired"));

            progress?.Report(0.9);
            DeployDirectory(extracted, ManagedDirectory);
            progress?.Report(1.0);
        }
        finally
        {
            try { staging.Delete(recursive: true); } catch { }
        }
    }

    public static Task ImportAsync(string sourceDirectory, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidates = new[] { sourceDirectory, Path.Combine(sourceDirectory, "bin") };
            string? matchedDir = null;
            foreach (var dir in candidates)
            {
                if (FromExecutable(Path.Combine(dir, "ffmpeg.exe")) is not null)
                {
                    matchedDir = dir;
                    break;
                }
            }
            if (matchedDir is null)
                throw new InvalidDataException(L10n.Get("Core.FfmpegPairRequired"));

            var staging = Directory.CreateTempSubdirectory("LocalTypeless-ffmpeg-import-");
            try
            {
                File.Copy(Path.Combine(matchedDir, "ffmpeg.exe"), Path.Combine(staging.FullName, "ffmpeg.exe"), overwrite: true);
                progress?.Report(0.45);
                File.Copy(Path.Combine(matchedDir, "ffprobe.exe"), Path.Combine(staging.FullName, "ffprobe.exe"), overwrite: true);
                var license = Path.Combine(matchedDir, "LICENSE");
                if (File.Exists(license))
                    File.Copy(license, Path.Combine(staging.FullName, "LICENSE"), overwrite: true);
                progress?.Report(0.85);
                DeployDirectory(staging.FullName, ManagedDirectory);
                progress?.Report(1.0);
            }
            finally
            {
                try { staging.Delete(recursive: true); } catch { }
            }
        }, cancellationToken);
    }

    private static SocketsHttpHandler CreateDownloadHandler(ProxySettings? proxy)
    {
        var resolved = proxy ?? new ProxySettings();
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Brotli | DecompressionMethods.Deflate,
            ConnectTimeout = TimeSpan.FromSeconds(15)
        };
        if (resolved.Mode == NetworkProxyMode.Direct)
        {
            handler.UseProxy = false;
            handler.Proxy = null;
        }
        else
        {
            handler.UseProxy = true;
            handler.Proxy = ProviderHttp.ResolveWebProxy(resolved);
        }
        return handler;
    }

    private static void DeployDirectory(string sourceDirectory, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);
        foreach (var file in Directory.EnumerateFiles(sourceDirectory))
        {
            var dest = Path.Combine(destinationDirectory, Path.GetFileName(file));
            File.Copy(file, dest, overwrite: true);
        }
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
