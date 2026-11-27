using System.Security.Cryptography;

namespace OpenTypeless.Speech;

public sealed class SpeechModelStore
{
    public const string ModelFileName = "ggml-small-q5_1.bin";
    private const long ModelSize = 190085487;
    private const string ModelSha256 = "AE85E4A935D7A567BD102FE55AFC16BB595BDB618E11B2FC7591BC08120411BB";
    private const string ModelUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/" + ModelFileName;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(2) };
    private readonly SemaphoreSlim _installGate = new(1);

    public string InstallPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OpenTypeless", "Models", ModelFileName);

    public string? FindInstalledModel()
    {
        var bundledPath = Path.Combine(AppContext.BaseDirectory, "Models", ModelFileName);
        if (HasExpectedSize(bundledPath))
        {
            return bundledPath;
        }

        return HasExpectedSize(InstallPath) ? InstallPath : null;
    }

    public async Task<string> InstallAsync(
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        await _installGate.WaitAsync(cancellationToken);
        var temporaryPath = InstallPath + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            var installedPath = await FindVerifiedModelAsync(cancellationToken);
            if (installedPath is not null)
            {
                progress?.Report(1);
                return installedPath;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(InstallPath)!);
            using var response = await Http.GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using var download = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[128 * 1024];
            long size = 0;

            await using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, true))
            {
                while (await download.ReadAsync(buffer, cancellationToken) is > 0 and var count)
                {
                    size += count;
                    if (size > ModelSize)
                    {
                        throw new InvalidDataException("The downloaded speech model exceeds its expected size.");
                    }

                    await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                    hash.AppendData(buffer, 0, count);
                    progress?.Report(Math.Min(0.99, (double)size / ModelSize));
                }
            }

            if (size != ModelSize || Convert.ToHexString(hash.GetHashAndReset()) != ModelSha256)
            {
                throw new InvalidDataException("The downloaded speech model did not pass verification.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, InstallPath, overwrite: true);
            progress?.Report(1);
            return InstallPath;
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
            }
            finally
            {
                _installGate.Release();
            }
        }
    }

    public async Task<string?> FindVerifiedModelAsync(CancellationToken cancellationToken = default)
    {
        var bundledPath = Path.Combine(AppContext.BaseDirectory, "Models", ModelFileName);
        foreach (var path in new[] { bundledPath, InstallPath })
        {
            if (HasExpectedSize(path) && await IsVerifiedAsync(path, cancellationToken))
            {
                return path;
            }
        }
        return null;
    }

    private static bool HasExpectedSize(string path)
    {
        var file = new FileInfo(path);
        return file.Exists && file.Length == ModelSize;
    }

    private static async Task<bool> IsVerifiedAsync(string path, CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, true);
        return Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken)) == ModelSha256;
    }
}
