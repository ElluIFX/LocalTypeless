using System.ComponentModel;
using System.Runtime.ExceptionServices;
using Downloader;
using LocalTypeless.Core;

namespace LocalTypeless.Speech;

internal static class ModelArchiveDownloader
{
    private static readonly string[] GitHubMirrorPrefixes =
    [
        "https://gh-proxy.com/",
        "https://ghfast.top/"
    ];

    internal static async Task DownloadAsync(string address, string destination, long expectedSize,
        IProgress<double>? progress, ProxySettings? proxy, CancellationToken cancellationToken)
    {
        var candidates = BuildCandidates(address);
        Exception? lastError = null;

        for (int index = 0; index < candidates.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(destination))
            {
                try { File.Delete(destination); } catch { }
            }

            try
            {
                await DownloadSingleAsync(candidates[index], destination, expectedSize, progress, proxy, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (index < candidates.Count - 1)
            {
                lastError = ex;
            }
        }

        if (lastError is not null) ExceptionDispatchInfo.Throw(lastError);
    }

    private static List<string> BuildCandidates(string address)
    {
        var list = new List<string>(1 + GitHubMirrorPrefixes.Length) { address };
        if (address.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var prefix in GitHubMirrorPrefixes)
                list.Add(prefix + address);
        }
        return list;
    }

    private static async Task DownloadSingleAsync(string address, string destination, long expectedSize,
        IProgress<double>? progress, ProxySettings? proxy, CancellationToken cancellationToken)
    {
        await using var service = new DownloadService(new DownloadConfiguration
        {
            ChunkCount = 4,
            ParallelCount = 4,
            ParallelDownload = true,
            ClearPackageOnCompletionWithFailure = true,
            RequestConfiguration = new RequestConfiguration
            {
                Proxy = ProviderHttp.ResolveWebProxy(proxy)
            }
        });
        AsyncCompletedEventArgs? completion = null;
        int incorrectSize = 0;
        service.DownloadFileCompleted += (_, result) => completion = result;
        service.DownloadStarted += (_, started) =>
        {
            if (started.TotalBytesToReceive is > 0 && started.TotalBytesToReceive != expectedSize)
            {
                Volatile.Write(ref incorrectSize, started.TotalBytesToReceive > expectedSize ? 1 : -1);
                service.CancelAsync();
            }
        };
        service.DownloadProgressChanged += (_, changed) =>
        {
            if (changed.ReceivedBytesSize > expectedSize)
            {
                Volatile.Write(ref incorrectSize, 1);
                service.CancelAsync();
            }
            else progress?.Report(changed.ReceivedBytesSize * 0.7 / expectedSize);
        };

        await service.DownloadFileTaskAsync(address, destination, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (incorrectSize > 0) throw new InvalidDataException(L10n.Get("Core.ModelDataTooLarge"));
        if (incorrectSize == 0 && completion?.Error is { } failure) ExceptionDispatchInfo.Throw(failure);
        var file = new FileInfo(destination);
        if (completion is not { Cancelled: false } || !file.Exists || file.Length != expectedSize)
            throw new InvalidDataException(L10n.Get("Core.IncompleteModelData"));
        progress?.Report(0.7);
    }
}
