using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using LocalTypeless.Core;

namespace LocalTypeless.Speech;

public sealed record SpeechModelDefinition(string Id, string DisplayName, string DirectoryName, string Engine)
{
    internal ModelPack Pack { get; init; } = null!;
    public string? DownloadUrl { get; init; }
    public bool CanDownload => Pack?.Archive is not null;
}

internal sealed record ModelArchive(string Name, long Size, string Sha256);

internal sealed record ModelPack(string DirectoryName, string[] RequiredFiles, ModelArchive? Archive = null);

public sealed class SpeechModelStore
{
    private const string ReleaseBaseUrl = "https://github.com/ElluIFX/LocalTypeless/releases/";
    public const string DownloadUrl = ReleaseBaseUrl + "tag/models";
    public Func<ProxySettings>? ProxyProvider { get; set; }
    private const string ArchiveBaseUrl = ReleaseBaseUrl + "download/models/";
    private const string IntegrityManifest = ".localtypeless-sha256.json";

    private static readonly string[] QwenFiles =
        ["qwen3_asr_encoder_frontend*.onnx", "qwen3_asr_encoder_backend*.onnx", "qwen3_asr_llm*.gguf"];
    private static readonly ModelPack Aligner = new(
        "Qwen3-ForcedAligner/Qwen3-ForcedAligner-0.6B",
        ["qwen3_aligner_encoder_frontend*.onnx", "qwen3_aligner_encoder_backend*.onnx", "qwen3_aligner_llm*.gguf"],
        new("Qwen3-ForcedAligner-0.6B.zip", 686691333, "3C00C1F38B5F569D8C41AEFA581761C5BC1FC97A95E1293D0B7C683354FC161A"));
    private static readonly ModelPack Punctuation = new(
        "Punct-CT-Transformer/sherpa-onnx-punct-ct-transformer-zh-en-vocab272727-2024-04-12", ["model.onnx"],
        new("Punct-CT-Transformer.zip", 309698706, "106B58E345820EF3A04CA0754F4ACC8B055D48199A4F7878D9B36F3A231BF719"));

    public static IReadOnlyList<SpeechModelDefinition> Models { get; } = Array.AsReadOnly<SpeechModelDefinition>(
    [
        Define(LocalSpeechSettings.DefaultModelId, "Qwen3-ASR-1.7B Q5_K", "qwen_asr", new(
            "Qwen3-ASR/Qwen3-ASR-1.7B", QwenFiles,
            new("Qwen3-ASR-1.7B-q5_k.zip", 1953082565, "BEAAF4509AB3F196A70319F77BBE8711F4A569B7A725DE74E53346C8978CCDCE"))),
        Define("qwen3-asr-1.7b-q4-k", "Qwen3-ASR-1.7B Q4_K", "qwen_asr", new(
            "Qwen3-ASR/Qwen3-ASR-1.7B-Q4_K", QwenFiles,
            new("Qwen3-ASR-1.7B-q4_k.zip", 1523267703, "68EF6C0C2EE2C8D90DE131A281F49F738F3B16F6AEC564637F58F312AC28C94B"))),
        Define("qwen3-asr-0.6b", "Qwen3-ASR-0.6B", "qwen_asr", new("Qwen3-ASR/Qwen3-ASR-0.6B", QwenFiles)) with
        {
            DownloadUrl = "https://huggingface.co/qzxyz/qwen3asr_rk/tree/800ff333bfef5033f765f11306e3f6258d519aae/models"
        },
        Define("fun-asr-nano", "Fun-ASR-Nano", "fun_asr_nano", new(
            "Fun-ASR-Nano/Fun-ASR-Nano-GGUF",
            ["Fun-ASR-Nano-Encoder-Adaptor.fp16.onnx", "Fun-ASR-Nano-CTC.fp16.onnx", "Fun-ASR-Nano-Decoder.q5_k.gguf", "tokens.txt"],
            new("Fun-ASR-Nano-GGUF.zip", 1000994173, "DE9DD9FDE38D2F0B6EAF50FC544B21F139894FAA87BDC1266A5C9BF530899C44"))),
        Define("sensevoice-small", "SenseVoice-Small", "sensevoice", new(
            "SenseVoice-Small/Sensevoice-Small-ONNX",
            ["SenseVoice-Encoder.fp16.onnx", "SenseVoice-CTC.fp16.onnx", "tokenizer.bpe.model"],
            new("Sensevoice-Small-ONNX.zip", 495833689, "67AE4ED07B9FF34FF3090D0FE60CA69D7218813C01E07250B296649290BD14F0"))),
        Define("paraformer", "Paraformer + CT-Transformer", "paraformer", new(
            "Paraformer/speech_paraformer-large-vad-punc_asr_nat-zh-cn-16k-common-vocab8404-onnx",
            ["model.onnx", "tokens.txt"],
            new("Paraformer.zip", 261181912, "2D674443D789A846E64FF5C02C884CC366660774C482B02084994146B8C3B123")))
    ]);

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> InstallGates = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (long Size, string Sha256)> BundledFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["qwen3_asr_encoder_backend.onnx"] = (611276553, "4B0B1E34E8393F29222006AAE0719283B0FF28B61F289B6FF8377B3DDBDA27E3"),
        ["qwen3_asr_encoder_frontend.onnx"] = (24063978, "FC288BA9A0CA732251B33628C803CD5188D3DD77A2CD7336F0F0FD37969ED4CD"),
        ["qwen3_asr_llm.gguf"] = (1471800896, "89E198470F41D487AB5B6B8A36A35400B3B1534451C4499236983050FE9193E5"),
        ["qwen3_aligner_encoder_backend.int4.onnx"] = (239010346, "ECE431A065778A4B6B4F6997F1DD360498775E62FA67CEC146A4870AA88BF1D6"),
        ["qwen3_aligner_encoder_frontend.int4.onnx"] = (22812064, "4C90B9C56E7B871D0C65C1FBFB0F79F5F4FE8A1F6C0DFD711DC5C420BFE0248B"),
        ["qwen3_aligner_llm.q5_k.gguf"] = (551573952, "0EE6F86D2625ADBFEEE114C05932D3592C6D5264004B94A7C37822F103CF00E3")
    };
    private readonly Dictionary<string, AssetFingerprint> _verifiedAssets = new(StringComparer.OrdinalIgnoreCase);

    public SpeechModelStore(string? rootPath = null) =>
        RootPath = Path.GetFullPath(rootPath ?? Path.Combine(PortableResources.DirectoryPath, "Models"));

    public string RootPath { get; }
    public string AlignerPath => Path.Combine(RootPath, Aligner.DirectoryName);
    public string PunctuationPath => Path.Combine(RootPath, Punctuation.DirectoryName);

    private static SpeechModelDefinition Define(string id, string name, string engine, ModelPack pack) =>
        new(id, name, pack.DirectoryName, engine) { Pack = pack, DownloadUrl = pack.Archive is null ? null : DownloadUrl };

    internal static SpeechModelDefinition GetModel(string modelId) =>
        Models.FirstOrDefault(model => model.Id == modelId)
        ?? throw new ArgumentException(L10n.Get("Core.UnknownSpeechModel", modelId), nameof(modelId));

    public bool IsReady(string modelId, SpeechTask task = SpeechTask.Dictation) =>
        IsReady(GetModel(modelId), task, funUseCtc: true);

    public bool IsReady(LocalSpeechSettings settings, SpeechTask task = SpeechTask.Dictation) =>
        IsReady(GetModel(settings.ModelId), task, settings.FunUseCtc);

    public static bool RequiresAligner(LocalSpeechSettings settings) =>
        RequiresAligner(GetModel(settings.ModelId), settings.FunUseCtc);

    private bool IsReady(SpeechModelDefinition model, SpeechTask task, bool funUseCtc) =>
        IsModelReady(model)
        && (task != SpeechTask.File || !RequiresAligner(model, funUseCtc) || IsAlignerReady())
        && (model.Engine != "paraformer" || IsPunctuationReady());

    private static bool RequiresAligner(SpeechModelDefinition model, bool funUseCtc) =>
        model.Engine == "qwen_asr" || model.Engine == "fun_asr_nano" && !funUseCtc;

    public bool IsModelReady(string modelId) => IsModelReady(GetModel(modelId));

    private bool IsModelReady(SpeechModelDefinition model) =>
        ResolveFiles(Path.Combine(RootPath, model.DirectoryName), model.Pack) is not null;

    public bool IsAlignerReady() => ResolveFiles(AlignerPath, Aligner) is not null;

    public bool IsPunctuationReady() => ResolveFiles(PunctuationPath, Punctuation) is not null;

    public Task<string> ImportAsync(string modelId, string sourceDirectory,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        ImportPackAsync(GetModel(modelId).Pack, sourceDirectory, progress, cancellationToken);

    public Task<string> ImportAlignerAsync(string sourceDirectory,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        ImportPackAsync(Aligner, sourceDirectory, progress, cancellationToken);

    public Task<string> ImportPunctuationAsync(string sourceDirectory,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        ImportPackAsync(Punctuation, sourceDirectory, progress, cancellationToken);

    public Task<string> InstallAsync(string modelId,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        DownloadPackAsync(GetModel(modelId).Pack, progress, cancellationToken);

    public Task<string> InstallAlignerAsync(
        IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        DownloadPackAsync(Aligner, progress, cancellationToken);

    public Task<string> InstallPunctuationAsync(
        IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        DownloadPackAsync(Punctuation, progress, cancellationToken);

    internal async Task<(Dictionary<string, object> Options, string Revision)> GetWorkerOptionsAsync(
        SpeechModelDefinition model, LocalSpeechSettings settings, SpeechTask task, CancellationToken cancellationToken)
    {
        var modelFiles = await VerifyInstalledAsync(model.Pack, cancellationToken).ConfigureAwait(false);
        var options = new Dictionary<string, object>
        {
            ["modelDirectory"] = model.DirectoryName
        };
        if (model.Engine == "qwen_asr")
        {
            options["encoderFrontendFile"] = modelFiles[0].Name;
            options["encoderBackendFile"] = modelFiles[1].Name;
            options["decoderFile"] = modelFiles[2].Name;
        }
        if (task == SpeechTask.File && model.Engine is ("qwen_asr" or "fun_asr_nano"))
        {
            var alignerAvailable = RequiresAligner(model, settings.FunUseCtc) || IsAlignerReady();
            options["alignerAvailable"] = alignerAvailable;
            if (alignerAvailable)
            {
                var alignerFiles = await VerifyInstalledAsync(Aligner, cancellationToken).ConfigureAwait(false);
                options["alignerModelDirectory"] = Aligner.DirectoryName;
                options["alignerEncoderFrontendFile"] = alignerFiles[0].Name;
                options["alignerEncoderBackendFile"] = alignerFiles[1].Name;
                options["alignerDecoderFile"] = alignerFiles[2].Name;
                options["alignerRevision"] = Revision(alignerFiles);
            }
        }
        if (model.Engine == "paraformer")
        {
            var punctuationFiles = await VerifyInstalledAsync(Punctuation, cancellationToken).ConfigureAwait(false);
            options["punctuationRevision"] = Revision(punctuationFiles);
        }
        return (options, Revision(modelFiles));
    }

    private static string Revision(FileInfo[] files) => string.Join('|', files.Select(file =>
        FormattableString.Invariant($"{file.FullName}:{file.Length}:{file.LastWriteTimeUtc.Ticks}")));

    private static FileInfo[]? ResolveFiles(string directory, ModelPack pack)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        try
        {
            var folder = new DirectoryInfo(directory);
            var files = new FileInfo[pack.RequiredFiles.Length];
            for (var i = 0; i < files.Length; i++)
            {
                var matches = folder.GetFiles(pack.RequiredFiles[i]);
                if (matches.Length != 1 || !IsModelAsset(matches[0])) return null;
                files[i] = matches[0];
            }
            var companionFiles = folder.EnumerateFiles().Where(file =>
                (file.Extension.ToLowerInvariant() is ".data" or ".onnx_data" or ".bin" || file.Name == "weights")
                && IsModelAsset(file));
            return [.. files, .. companionFiles];
        }
        catch (IOException exception) when (exception is DirectoryNotFoundException or FileNotFoundException)
        {
            return null;
        }
    }

    private static bool IsModelAsset(FileInfo file) =>
        file.Length >= (file.Extension.ToLowerInvariant() is ".onnx" ? 1024
            : file.Extension.Equals(".gguf", StringComparison.OrdinalIgnoreCase) ? 1024 * 1024 : 1)
        && (file.Attributes & FileAttributes.ReparsePoint) == 0;

    private static FileInfo[] FindSourceFiles(ModelPack pack, string sourceDirectory)
    {
        var source = Path.GetFullPath(sourceDirectory);
        var directFiles = ResolveFiles(source, pack) ?? ResolveFiles(Path.Combine(source, pack.DirectoryName), pack);
        if (directFiles is not null)
        {
            return directFiles;
        }

        var matches = Directory.EnumerateDirectories(source, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = 3,
            AttributesToSkip = FileAttributes.ReparsePoint
        }).Select(directory => ResolveFiles(directory, pack)).OfType<FileInfo[]>().Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : throw new InvalidDataException(
            L10n.Get("Core.ImportModelFolder", string.Join(", ", pack.RequiredFiles)));
    }

    private async Task<string> DownloadPackAsync(ModelPack pack, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var archive = pack.Archive ?? throw new InvalidOperationException(L10n.Get("Core.LocalImportRequired"));
        Directory.CreateDirectory(RootPath);
        var staging = Directory.CreateTempSubdirectory("LocalTypeless-model-");
        try
        {
            var archivePath = Path.Combine(staging.FullName, archive.Name);
            await ModelArchiveDownloader.DownloadAsync(ArchiveBaseUrl + archive.Name, archivePath, archive.Size,
                progress, ProxyProvider?.Invoke(), cancellationToken).ConfigureAwait(false);
            if (await HashAsync(archivePath, cancellationToken).ConfigureAwait(false) != archive.Sha256)
                throw new InvalidDataException(L10n.Get("Core.ModelChecksumFailed", archive.Name));

            var extracted = Path.Combine(staging.FullName, "extracted");
            Directory.CreateDirectory(extracted);
            using (var zip = ZipFile.OpenRead(archivePath))
            {
                foreach (var entry in zip.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entry.Name.Length == 0)
                    {
                        continue;
                    }
                    var path = Path.GetFullPath(Path.Combine(extracted, entry.FullName));
                    if (!path.StartsWith(extracted + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException(L10n.Get("Core.InvalidModelArchivePath"));
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    await using var input = entry.Open();
                    await using var output = OpenWrite(path);
                    await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                }
            }

            return await ImportPackAsync(pack, extracted, progress is null ? null : new DownloadProgress(progress),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            staging.Delete(true);
        }
    }

    private async Task<string> ImportPackAsync(ModelPack pack, string sourceDirectory,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var destination = Path.Combine(RootPath, pack.DirectoryName);
        var gate = InstallGates.GetOrAdd(Path.GetFullPath(destination), static _ => new SemaphoreSlim(1));
        var staging = destination + "." + Guid.NewGuid().ToString("N");
        var backup = staging + ".backup";
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var sourceFiles = FindSourceFiles(pack, sourceDirectory);
            Directory.CreateDirectory(staging);
            var total = sourceFiles.Sum(file => file.Length);
            long processed = 0;
            var manifest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in sourceFiles)
            {
                var path = Path.Combine(staging, source.Name);
                string digest;
                await using (var input = OpenRead(source.FullName))
                await using (var output = OpenWrite(path))
                {
                    digest = await CopyAndHashAsync(input, output, source.Length,
                        bytes => progress?.Report((double)(processed + bytes) / total * 0.8), cancellationToken).ConfigureAwait(false);
                }
                if (digest != await HashAsync(path, cancellationToken).ConfigureAwait(false))
                {
                    throw new InvalidDataException(L10n.Get("Core.ModelCopyVerificationFailed", source.Name));
                }
                await VerifyGgufAsync(path, cancellationToken).ConfigureAwait(false);
                manifest.Add(source.Name, digest);
                processed += source.Length;
            }

            await File.WriteAllTextAsync(Path.Combine(staging, IntegrityManifest), JsonSerializer.Serialize(manifest),
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(destination))
            {
                Directory.Move(destination, backup);
            }
            try
            {
                Directory.Move(staging, destination);
            }
            catch
            {
                if (Directory.Exists(backup))
                {
                    Directory.Move(backup, destination);
                }
                throw;
            }
            if (Directory.Exists(backup))
            {
                Directory.Delete(backup, true);
            }
            progress?.Report(1);
            return destination;
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                {
                    Directory.Delete(staging, true);
                }
            }
            finally
            {
                gate.Release();
            }
        }
    }

    private async Task<FileInfo[]> VerifyInstalledAsync(ModelPack pack, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(RootPath, pack.DirectoryName);
        var files = ResolveFiles(directory, pack)
            ?? throw new FileNotFoundException(L10n.Get("Core.MissingSpeechModel", directory), directory);
        var manifestPath = Path.Combine(directory, IntegrityManifest);
        var manifest = File.Exists(manifestPath)
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(
                await File.ReadAllTextAsync(manifestPath, cancellationToken).ConfigureAwait(false))
                ?? throw new InvalidDataException(L10n.Get("Core.InvalidModelManifest", directory))
            : null;
        foreach (var file in files)
        {
            string? expected = null;
            if (manifest is not null && !manifest.TryGetValue(file.Name, out expected))
            {
                throw new InvalidDataException(L10n.Get("Core.MissingModelManifestEntry", file.Name));
            }
            if (manifest is null && BundledFiles.TryGetValue(file.Name, out var bundled) && file.Length == bundled.Size)
            {
                expected = bundled.Sha256;
            }

            var fingerprint = new AssetFingerprint(file.Length, file.LastWriteTimeUtc, expected);
            lock (_verifiedAssets)
            {
                if (_verifiedAssets.TryGetValue(file.FullName, out var verified) && fingerprint == verified)
                {
                    continue;
                }
            }
            if (expected is not null && await HashAsync(file.FullName, cancellationToken).ConfigureAwait(false) != expected)
            {
                throw new InvalidDataException(L10n.Get("Core.ModelChecksumFailed", file.Name));
            }
            await VerifyGgufAsync(file.FullName, cancellationToken).ConfigureAwait(false);
            lock (_verifiedAssets)
            {
                _verifiedAssets[file.FullName] = fingerprint;
            }
        }
        return files;
    }

    private static async Task VerifyGgufAsync(string path, CancellationToken cancellationToken)
    {
        if (!string.Equals(Path.GetExtension(path), ".gguf", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        await using var input = OpenRead(path);
        var header = new byte[4];
        await input.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        if (!header.AsSpan().SequenceEqual("GGUF"u8))
        {
            throw new InvalidDataException(L10n.Get("Core.InvalidGgufModel", Path.GetFileName(path)));
        }
    }

    private static async Task<string> CopyAndHashAsync(Stream input, Stream output, long expectedSize,
        Action<long> progress, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        long size = 0;
        long nextProgress = 0;
        while (await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false) is > 0 and var count)
        {
            size += count;
            if (size > expectedSize)
            {
                throw new InvalidDataException(L10n.Get("Core.ModelDataTooLarge"));
            }
            await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            hash.AppendData(buffer, 0, count);
            if (size >= nextProgress)
            {
                progress(size);
                nextProgress = size + Math.Max(1, expectedSize / 100);
            }
        }
        if (size != expectedSize)
        {
            throw new InvalidDataException(L10n.Get("Core.IncompleteModelData"));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static async Task<string> HashAsync(string path, CancellationToken cancellationToken)
    {
        await using var input = OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, cancellationToken).ConfigureAwait(false));
    }

    private static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read,
        FileShare.Read, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);

    private static FileStream OpenWrite(string path) => new(path, FileMode.CreateNew, FileAccess.Write,
        FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);

    private sealed record AssetFingerprint(long Size, DateTime LastWrite, string? Sha256);

    private sealed class DownloadProgress(IProgress<double> progress) : IProgress<double>
    {
        public void Report(double value) => progress.Report(0.7 + value * 0.3);
    }
}
