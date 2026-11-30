using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LocalTypeless.Core;

public enum UpdateCheckStatus
{
    Error,
    UpToDate,
    UpdateAvailable,
    NoRelease,
    RateLimited
}

public enum UpdateDownloadStatus
{
    Succeeded,
    Cancelled,
    NetworkFailed,
    FileFailed,
    IntegrityFailed
}

public sealed record UpdateAsset(string Version, string FileName, string DownloadUrl, string Sha256, long Size);

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    string LatestVersion = "",
    string ReleaseUrl = "",
    UpdateAsset? Asset = null);

public sealed record UpdateDownloadResult(UpdateDownloadStatus Status, string? ZipPath = null);

public static class AppUpdater
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/ElluIFX/LocalTypeless/releases/latest";
    public const string ReleaseDownloadPrefix = "https://github.com/ElluIFX/LocalTypeless/releases/download/";
    public const string ReleasePagePrefix = "https://github.com/ElluIFX/LocalTypeless/releases/";
    public const string LatestReleasePageUrl = "https://github.com/ElluIFX/LocalTypeless/releases/latest";
    private const long MaximumDownloadBytes = 512L * 1024 * 1024;
    private const int MaximumMetadataBytes = 128 * 1024;
    private const int MaximumAssetRedirects = 3;
    private const string ReleaseAssetHost = "release-assets.githubusercontent.com";

    public static long GetIntervalSeconds(UpdateCheckFrequency frequency) => frequency switch
    {
        UpdateCheckFrequency.Hourly => 60L * 60,
        UpdateCheckFrequency.Weekly => 7L * 24 * 60 * 60,
        UpdateCheckFrequency.Monthly => 30L * 24 * 60 * 60,
        _ => 24L * 60 * 60
    };

    public static bool IsAutomaticCheckDue(AppSettings settings, long nowUnixSeconds)
    {
        if (!settings.AutoCheckUpdates || nowUnixSeconds < settings.UpdateRetryAfterUnixSeconds)
            return false;
        if (settings.LastUpdateCheckUnixSeconds <= 0)
            return true;
        return nowUnixSeconds >= settings.LastUpdateCheckUnixSeconds &&
            nowUnixSeconds - settings.LastUpdateCheckUnixSeconds >= GetIntervalSeconds(settings.UpdateCheckFrequency);
    }

    public static bool IsVersionSkipped(AppSettings settings, string version) =>
        !string.IsNullOrWhiteSpace(settings.SkippedUpdateVersion) &&
        string.Equals(NormalizeVersion(settings.SkippedUpdateVersion), NormalizeVersion(version), StringComparison.OrdinalIgnoreCase);

    public static string NormalizeVersion(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Length > 0 && (trimmed[0] == 'v' || trimmed[0] == 'V') ? trimmed[1..] : trimmed;
    }

    public static string SafeReleaseUrl(string? url) =>
        !string.IsNullOrEmpty(url) && url.StartsWith(ReleasePagePrefix, StringComparison.OrdinalIgnoreCase)
            ? url
            : LatestReleasePageUrl;

    public static bool TryParseVersion(string value, out (uint Major, uint Minor, uint Patch, uint Revision) parsed)
    {
        parsed = default;
        var text = NormalizeVersion(value);
        if (text.Length == 0) return false;
        var segments = text.Split('.');
        if (segments.Length is < 3 or > 4) return false;
        Span<uint> parts = stackalloc uint[4];
        for (var i = 0; i < segments.Length; i++)
        {
            if (segments[i].Length == 0 || !uint.TryParse(segments[i], out parts[i]))
                return false;
        }
        parsed = (parts[0], parts[1], parts[2], parts[3]);
        return true;
    }

    public static async Task<UpdateCheckResult> CheckForUpdatesAsync(
        HttpClient http,
        string currentVersion,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            request.Headers.UserAgent.ParseAdd($"LocalTypeless/{NormalizeVersion(currentVersion)}");

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (IsRateLimited(response))
                return new UpdateCheckResult(UpdateCheckStatus.RateLimited);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new UpdateCheckResult(UpdateCheckStatus.NoRelease);
            if (!response.IsSuccessStatusCode)
                return new UpdateCheckResult(UpdateCheckStatus.Error);

            var payload = await ReadBoundedTextAsync(response.Content, MaximumMetadataBytes, cancellationToken);
            if (payload is null)
                return new UpdateCheckResult(UpdateCheckStatus.Error);

            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (!root.TryGetProperty("tag_name", out var tagElement) || tagElement.ValueKind != JsonValueKind.String)
                return new UpdateCheckResult(UpdateCheckStatus.Error);

            var latestTag = tagElement.GetString() ?? "";
            if (!TryParseVersion(currentVersion, out var current) || !TryParseVersion(latestTag, out var latest))
                return new UpdateCheckResult(UpdateCheckStatus.Error);

            var releaseUrl = root.TryGetProperty("html_url", out var htmlElement) && htmlElement.ValueKind == JsonValueKind.String
                ? SafeReleaseUrl(htmlElement.GetString())
                : LatestReleasePageUrl;

            if (latest.CompareTo(current) <= 0)
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate, latestTag, releaseUrl);

            var normalizedLatest = NormalizeVersion(latestTag);
            var expectedAssetName = $"LocalTypeless-{normalizedLatest}-win-x64.zip";
            UpdateAsset? asset = null;
            Uri? checksumsUri = null;
            string? candidateUrl = null;
            long candidateSize = 0;

            if (root.TryGetProperty("assets", out var assetsElement) && assetsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in assetsElement.EnumerateArray())
                {
                    var name = entry.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String
                        ? nameProp.GetString() ?? ""
                        : "";
                    var url = entry.TryGetProperty("browser_download_url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String
                        ? urlProp.GetString() ?? ""
                        : "";

                    if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        checksumsUri = GetReleaseDownloadUri(url);
                        continue;
                    }

                    if (!string.Equals(name, expectedAssetName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (candidateUrl is not null)
                    {
                        candidateUrl = null;
                        asset = null;
                        break;
                    }

                    var size = entry.TryGetProperty("size", out var sizeProp) && sizeProp.TryGetInt64(out var parsedSize)
                        ? parsedSize
                        : 0;
                    if (GetReleaseDownloadUri(url) is null ||
                        size < 1 || size > MaximumDownloadBytes)
                    {
                        break;
                    }

                    candidateUrl = url;
                    candidateSize = size;

                    var digest = entry.TryGetProperty("digest", out var digestProp) && digestProp.ValueKind == JsonValueKind.String
                        ? digestProp.GetString() ?? ""
                        : "";
                    if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                    {
                        var sha = digest[7..].ToLowerInvariant();
                        if (IsValidSha256(sha))
                            asset = new UpdateAsset(normalizedLatest, expectedAssetName, url, sha, size);
                    }
                }
            }

            if (asset is null && candidateUrl is not null && checksumsUri is not null)
            {
                var sha = await TryFetchChecksumAsync(http, checksumsUri, expectedAssetName, currentVersion, cancellationToken);
                if (sha is not null)
                    asset = new UpdateAsset(normalizedLatest, expectedAssetName, candidateUrl, sha, candidateSize);
            }

            return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, latestTag, releaseUrl, asset);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return new UpdateCheckResult(UpdateCheckStatus.Error);
        }
    }

    public static async Task<UpdateDownloadResult> DownloadUpdateAsync(
        HttpClient http,
        UpdateAsset asset,
        IProgress<(long Downloaded, long Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (GetReleaseDownloadUri(asset.DownloadUrl) is not { } downloadUri ||
            !IsValidSha256(asset.Sha256) ||
            asset.Size < 1 || asset.Size > MaximumDownloadBytes)
        {
            return new UpdateDownloadResult(UpdateDownloadStatus.IntegrityFailed);
        }

        var updatesRoot = Path.Combine(Path.GetTempPath(), "LocalTypeless", "Updates");
        var finalPath = Path.Combine(updatesRoot, asset.FileName);
        var partPath = finalPath + ".part";

        try
        {
            Directory.CreateDirectory(updatesRoot);
            using var response = await SendReleaseAssetAsync(http, downloadUri, asset.Version, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new UpdateDownloadResult(UpdateDownloadStatus.NetworkFailed);

            var totalBytes = response.Content.Headers.ContentLength ?? asset.Size;
            if (totalBytes > MaximumDownloadBytes)
                return new UpdateDownloadResult(UpdateDownloadStatus.IntegrityFailed);

            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long downloaded = 0;

            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var target = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                while (true)
                {
                    var read = await source.ReadAsync(buffer, cancellationToken);
                    if (read == 0) break;
                    downloaded += read;
                    if (downloaded > MaximumDownloadBytes)
                        return new UpdateDownloadResult(UpdateDownloadStatus.IntegrityFailed);
                    hasher.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    progress?.Report((downloaded, Math.Max(totalBytes, downloaded)));
                }
            }
            var actualHash = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
            if (downloaded != asset.Size || !string.Equals(actualHash, asset.Sha256, StringComparison.OrdinalIgnoreCase))
                return new UpdateDownloadResult(UpdateDownloadStatus.IntegrityFailed);

            File.Move(partPath, finalPath, overwrite: true);
            return new UpdateDownloadResult(UpdateDownloadStatus.Succeeded, finalPath);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new UpdateDownloadResult(UpdateDownloadStatus.Cancelled);
        }
        catch (IOException)
        {
            return new UpdateDownloadResult(UpdateDownloadStatus.FileFailed);
        }
        catch
        {
            return new UpdateDownloadResult(UpdateDownloadStatus.NetworkFailed);
        }
        finally
        {
            TryDeleteFile(partPath);
        }
    }

    public static bool StageAndLaunchUpdate(
        string zipPath,
        string launcherPath,
        int currentProcessId)
    {
        if (!File.Exists(zipPath) || !File.Exists(launcherPath) ||
            !string.Equals(Path.GetFileName(launcherPath), "LocalTypeless.exe", StringComparison.OrdinalIgnoreCase))
            return false;

        string? stageDir = null;
        var launched = false;
        try
        {
            launcherPath = Path.GetFullPath(launcherPath);
            var installDirectory = Path.GetDirectoryName(launcherPath)!;
            stageDir = Path.Combine(installDirectory, $".localtypeless-update-{Guid.NewGuid():N}");
            var payloadDir = Path.Combine(stageDir, "payload");
            Directory.CreateDirectory(payloadDir);
            var payloadPrefix = payloadDir + Path.DirectorySeparatorChar;

            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    var normalized = entry.FullName.Replace('\\', '/');
                    if (normalized.Contains("..", StringComparison.Ordinal) || normalized.Contains(':') || Path.IsPathRooted(normalized))
                        return false;

                    var relative = normalized.StartsWith("LocalTypeless/", StringComparison.OrdinalIgnoreCase)
                        ? normalized["LocalTypeless/".Length..]
                        : normalized;
                    if (relative.StartsWith("Resources/", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(relative, "Resources", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (!relative.StartsWith("Bin/", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(relative, "LocalTypeless.exe", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(relative, "LICENSE", StringComparison.OrdinalIgnoreCase))
                        return false;

                    var dest = Path.GetFullPath(Path.Combine(payloadDir, relative));
                    if (!dest.StartsWith(payloadPrefix, StringComparison.OrdinalIgnoreCase))
                        return false;

                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    entry.ExtractToFile(dest);
                }
            }

            var launcher = new FileInfo(Path.Combine(payloadDir, "LocalTypeless.exe"));
            var application = new FileInfo(Path.Combine(payloadDir, "Bin", "LocalTypeless.exe"));
            if (!launcher.Exists || launcher.Length == 0 || !application.Exists || application.Length == 0)
                return false;

            var scriptPath = Path.Combine(stageDir, "apply-update.ps1");
            var script = """
param(
    [int] $ProcessId,
    [string] $TargetExe,
    [string] $ZipPath
)

$ErrorActionPreference = 'Stop'
$targetDir = [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($TargetExe))
$stageDir = [IO.Path]::GetFullPath($PSScriptRoot)
if ([IO.Directory]::GetParent($stageDir).FullName -ine $targetDir -or
    [IO.Path]::GetFileName($stageDir) -notmatch '^\.localtypeless-update-[0-9a-f]{32}$') {
    exit 1
}

$payloadDir = Join-Path $stageDir 'payload'
$backupDir = Join-Path $stageDir 'backup'
$components = @('Bin', 'LICENSE', 'LocalTypeless.exe') | Where-Object {
    Test-Path -LiteralPath (Join-Path $payloadDir $_)
}
$existingLicenses = Get-Item -LiteralPath (Join-Path $targetDir 'Licenses') -Force -ErrorAction SilentlyContinue
$backupComponents = @($components)
if ($existingLicenses -and $existingLicenses.PSIsContainer -and
    -not ($existingLicenses.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    $backupComponents += 'Licenses'
}

function Move-Component([string] $SourceDir, [string] $DestinationDir, [string] $Name) {
    $source = Join-Path $SourceDir $Name
    $destination = Join-Path $DestinationDir $Name
    $item = Get-Item -LiteralPath $source -Force
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'Cannot replace a linked application component.'
    }
    if ($item.PSIsContainer) {
        [IO.Directory]::Move($source, $destination)
    } else {
        [IO.File]::Move($source, $destination)
    }
}

$removeStage = $true
try {
    $process = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
    if ($process -and -not $process.WaitForExit(15000)) { exit 1 }

    $processDirectories = @($targetDir, (Join-Path $targetDir 'Bin'))
    foreach ($childName in @('LocalTypeless.InputHost', 'LocalTypeless.SpeechHost', 'LocalTypeless.LlamaHost')) {
        try {
            Get-Process -Name $childName -ErrorAction SilentlyContinue | Where-Object {
                $_.Path -and $processDirectories -contains [IO.Path]::GetDirectoryName($_.Path)
            } | ForEach-Object {
                if (-not $_.WaitForExit(3000)) {
                    try { $_.Kill() } catch {}
                }
            }
        } catch {}
    }

    $null = [IO.Directory]::CreateDirectory($backupDir)
    for ($attempt = 1; $attempt -le 20; $attempt++) {
        $restartAttempted = $false
        try {
            foreach ($name in $backupComponents) {
                if (Test-Path -LiteralPath (Join-Path $targetDir $name)) {
                    Move-Component $targetDir $backupDir $name
                }
                if ($name -in $components) {
                    Move-Component $payloadDir $targetDir $name
                }
            }
            $restartAttempted = $true
            $launcher = Start-Process -FilePath $TargetExe -ArgumentList '--update-restart' -WorkingDirectory $targetDir -PassThru
            if (-not $launcher.WaitForExit(10000)) {
                try { $launcher.Kill() } catch {}
                if (-not $launcher.WaitForExit(3000)) {
                    $removeStage = $false
                    exit 1
                }
                throw 'Updated application launcher timed out.'
            }
            if ($launcher.ExitCode -ne 0) {
                throw 'Updated application launcher failed.'
            }
            exit 0
        } catch {
            foreach ($name in $backupComponents) {
                try {
                    if ($name -in $components -and -not (Test-Path -LiteralPath (Join-Path $payloadDir $name))) {
                        Move-Component $targetDir $payloadDir $name
                    }
                    if (Test-Path -LiteralPath (Join-Path $backupDir $name)) {
                        Move-Component $backupDir $targetDir $name
                    }
                } catch {
                    $removeStage = $false
                }
            }
            if (-not $removeStage) { exit 1 }
            if ($restartAttempted) { break }
            Start-Sleep -Milliseconds 300
        }
    }

    try {
        Start-Process -FilePath $TargetExe -WorkingDirectory $targetDir
    } catch {}
    exit 1
} finally {
    if ($removeStage) {
        Remove-Item -LiteralPath $ZipPath -Force -ErrorAction SilentlyContinue
        try { [IO.Directory]::Delete($stageDir, $true) } catch {}
    }
}
""";
            File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var startInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = installDirectory
            };
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-ExecutionPolicy");
            startInfo.ArgumentList.Add("Bypass");
            startInfo.ArgumentList.Add("-WindowStyle");
            startInfo.ArgumentList.Add("Hidden");
            startInfo.ArgumentList.Add("-File");
            startInfo.ArgumentList.Add(scriptPath);
            startInfo.ArgumentList.Add("-ProcessId");
            startInfo.ArgumentList.Add(currentProcessId.ToString());
            startInfo.ArgumentList.Add("-TargetExe");
            startInfo.ArgumentList.Add(launcherPath);
            startInfo.ArgumentList.Add("-ZipPath");
            startInfo.ArgumentList.Add(zipPath);

            using var process = Process.Start(startInfo);
            launched = process is not null;
            return launched;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (!launched && stageDir is not null)
            {
                try { Directory.Delete(stageDir, recursive: true); } catch { }
            }
        }
    }

    private static Uri? GetReleaseDownloadUri(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.AbsoluteUri.StartsWith(ReleaseDownloadPrefix, StringComparison.OrdinalIgnoreCase) ? uri : null;

    private static bool IsTrustedAssetRedirect(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        (uri.IdnHost.Equals(ReleaseAssetHost, StringComparison.OrdinalIgnoreCase) ||
         uri.AbsoluteUri.StartsWith(ReleaseDownloadPrefix, StringComparison.OrdinalIgnoreCase));

    private static async Task<HttpResponseMessage> SendReleaseAssetAsync(
        HttpClient http, Uri uri, string version, CancellationToken cancellationToken)
    {
        for (var redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd($"LocalTypeless/{NormalizeVersion(version)}");
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or
                HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect))
                return response;

            using (response)
            {
                if (redirects >= MaximumAssetRedirects || response.Headers.Location is not { } location ||
                    !Uri.TryCreate(uri, location, out var target) || !IsTrustedAssetRedirect(target))
                    throw new HttpRequestException("The update asset redirected outside the allowed download route.");

                uri = target;
            }
        }
    }

    private static async Task<string?> TryFetchChecksumAsync(
        HttpClient http,
        Uri checksumsUri,
        string fileName,
        string currentVersion,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendReleaseAssetAsync(http, checksumsUri, currentVersion, cancellationToken);
            if (!response.IsSuccessStatusCode) return null;
            var text = await ReadBoundedTextAsync(response.Content, MaximumMetadataBytes, cancellationToken);
            if (text is null) return null;

            foreach (var rawLine in text.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.Length < 66) continue;
                var parts = line.Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 2) continue;
                var hash = parts[0].Trim().ToLowerInvariant();
                var name = parts[1].Trim().TrimStart('*');
                if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase) && IsValidSha256(hash))
                    return hash;
            }
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsRateLimited(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            return true;
        if (response.StatusCode != HttpStatusCode.Forbidden)
            return false;
        if (response.Headers.Contains("Retry-After"))
            return true;
        return response.Headers.TryGetValues("X-RateLimit-Remaining", out var values) &&
            values.Any(value => string.Equals(value.Trim(), "0", StringComparison.Ordinal));
    }

    private static async Task<string?> ReadBoundedTextAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is > 0 and var length && length > maxBytes)
            return null;
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken);
            if (read == 0) break;
            if (memory.Length + read > maxBytes) return null;
            memory.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(memory.ToArray());
    }

    private static bool IsValidSha256(string value) =>
        value.Length == 64 && value.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F'));

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
