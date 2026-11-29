#Requires -Version 7.0
[CmdletBinding()]
param(
    [string] $ModelsDirectory,
    [string] $CapsWriterPath = 'C:/GreenSoftware/CapsWriter-Offline',
    [string] $FFmpegPath,
    [string] $CppRuntimeDirectory,
    [switch] $NoLaunch
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repository = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath
$repositoryPrefix = $repository + [IO.Path]::DirectorySeparatorChar

function Get-WorkspacePath([string] $Path) {
    $absolute = [IO.Path]::GetFullPath($Path, $repository)
    if (!$absolute.StartsWith($repositoryPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "The build path must be inside the repository ($absolute)."
    }
    for ($directory = $absolute; $directory -ne $repository; $directory = [IO.Path]::GetDirectoryName($directory)) {
        $item = Get-Item -LiteralPath $directory -Force -ErrorAction SilentlyContinue
        if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "The build path must not use a directory link ($directory)."
        }
    }
    return $absolute
}

function Move-ReleaseDirectory([string] $Source, [string] $Destination) {
    $sourcePath = Get-WorkspacePath $Source
    $targetPath = Get-WorkspacePath $Destination
    for ($attempt = 1; $attempt -le 12; $attempt++) {
        try {
            [IO.Directory]::Move($sourcePath, $targetPath)
            return
        }
        catch {
            $cause = $_.Exception.GetBaseException()
            if ($attempt -eq 12 -or ($cause -isnot [IO.IOException] -and $cause -isnot [UnauthorizedAccessException])) {
                throw
            }
            Start-Sleep -Milliseconds 750
        }
    }
}

function Remove-BuildWorkspace {
    $directory = Get-WorkspacePath 'artifacts/.build'
    if (Test-Path -LiteralPath $directory -PathType Container) {
        Remove-Item -LiteralPath $directory -Recurse -Force
    }
}

function Copy-Notices([string] $Destination) {
    $null = New-Item -ItemType Directory -Path $Destination
    Get-ChildItem -LiteralPath (Join-Path $repository 'licenses') -File | Copy-Item -Destination $Destination
    $dotnetDirectory = Split-Path (Get-Command dotnet.exe).Source
    foreach ($file in 'LICENSE.txt', 'ThirdPartyNotices.txt') {
        Copy-Item -LiteralPath (Join-Path $dotnetDirectory $file) -Destination (Join-Path $Destination "DotNet-$file")
    }
    $assets = Get-Content -Raw -LiteralPath (Join-Path $work 'obj/OpenTypeless/project.assets.json') | ConvertFrom-Json
    foreach ($packageName in 'Microsoft.WindowsAppSDK.WinUI', 'Microsoft.WindowsAppSDK.Foundation',
        'Microsoft.WindowsAppSDK.InteractiveExperiences', 'Microsoft.WindowsAppSDK.DWrite') {
        $package = $assets.libraries.PSObject.Properties | Where-Object Name -like "$packageName/*" | Select-Object -First 1
        $folder = $assets.packageFolders.PSObject.Properties.Name |
            ForEach-Object { Join-Path $_ $package.Value.path } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        Get-ChildItem -LiteralPath $folder -File | Where-Object BaseName -in 'LICENSE','NOTICE' |
            ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $Destination "$packageName-$($_.BaseName).txt") }
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'build-ffmpeg.sh') -Destination $Destination
}

function Copy-ReleaseModels([string] $Source, [string] $Existing, [string] $Destination) {
    $bundled = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'bundled-models.json') | ConvertFrom-Json -AsHashtable
    foreach ($pack in $bundled.Keys) {
        $folder = New-Item -ItemType Directory -Force -Path (Join-Path $Destination $pack)
        foreach ($file in $bundled[$pack].Keys) {
            $copy = Join-Path $folder.FullName $file
            Copy-Item -LiteralPath (Join-Path $Source "$pack/$file") -Destination $copy
            if ((Get-FileHash -LiteralPath $copy).Hash -ne $bundled[$pack][$file]) {
                throw "Model checksum mismatch for $pack/$file."
            }
        }
        $bundled[$pack] | ConvertTo-Json |
            Set-Content -LiteralPath (Join-Path $folder.FullName '.opentypeless-sha256.json') -Encoding utf8NoBOM
    }
    if (Test-Path -LiteralPath $Existing -PathType Container) {
        foreach ($group in Get-ChildItem -LiteralPath $Existing -Directory) {
            foreach ($pack in Get-ChildItem -LiteralPath $group.FullName -Directory) {
                if (Test-Path -LiteralPath (Join-Path $Destination "$($group.Name)/$($pack.Name)")) { continue }
                $folder = New-Item -ItemType Directory -Force -Path (Join-Path $Destination $group.Name)
                Copy-Item -LiteralPath $pack.FullName -Destination $folder.FullName -Recurse
            }
        }
    }
}

$session = (Get-Process -Id $PID).SessionId
$possibleProcesses = @(Get-Process -Name OpenTypeless -ErrorAction SilentlyContinue | Where-Object SessionId -eq $session)
if ($possibleProcesses | Where-Object { !$_.Path }) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class OpenTypelessBuildProcess
{
    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder path, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    public static string GetImagePath(int processId)
    {
        const uint QueryLimitedInformation = 0x1000;
        var process = OpenProcess(QueryLimitedInformation, false, processId);
        if (process == IntPtr.Zero) return null;
        try
        {
            var size = 32768;
            var path = new StringBuilder(size);
            return QueryFullProcessImageName(process, 0, path, ref size) ? path.ToString() : null;
        }
        finally { CloseHandle(process); }
    }
}
'@
}
$appProcesses = @(foreach ($process in $possibleProcesses) {
    $path = $process.Path
    if (!$path) { $path = [OpenTypelessBuildProcess]::GetImagePath($process.Id) }
    if ($path -and $path.StartsWith($repositoryPrefix, [StringComparison]::OrdinalIgnoreCase)) { $process }
})
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$isAdministrator = [Security.Principal.WindowsPrincipal]::new($identity).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)

if (!$isAdministrator -and $appProcesses.Count -gt 0) {
    $parameters = foreach ($name in 'ModelsDirectory', 'CapsWriterPath', 'FFmpegPath', 'CppRuntimeDirectory') {
        if ($PSBoundParameters.ContainsKey($name)) {
            $path = (Resolve-Path -LiteralPath $PSBoundParameters[$name]).ProviderPath
            " -$name '" + $path.Replace("'", "''") + "'"
        }
    }
    $invocation = "& '" + $PSCommandPath.Replace("'", "''") + "'" + ($parameters -join '')
    if ($NoLaunch) { $invocation += ' -NoLaunch' }
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($invocation))
    Write-Host 'Requesting administrator rights to restart the running OpenTypeless build.'
    $runner = Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -Verb RunAs -WindowStyle Hidden -PassThru `
        -WorkingDirectory $repository -ArgumentList '-NoProfile', '-EncodedCommand', $encoded
    $runner.WaitForExit()
    if ($runner.ExitCode -ne 0) {
        throw "The elevated build failed with exit code $($runner.ExitCode)."
    }
    return
}

$artifacts = Get-WorkspacePath 'artifacts'
$output = Get-WorkspacePath 'artifacts/OpenTypeless'
$work = Get-WorkspacePath 'artifacts/.build'
$stage = Get-WorkspacePath 'artifacts/.build/release'
$previous = Get-WorkspacePath 'artifacts/.build/previous'
$lockPath = Get-WorkspacePath 'artifacts/.build.lock'
$null = New-Item -ItemType Directory -Path $artifacts -Force
$buildLock = [IO.FileStream]::new($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite,
    [IO.FileShare]::None, 4096, [IO.FileOptions]::DeleteOnClose)
try {
    foreach ($process in $appProcesses) {
        if ($process.HasExited) { continue }
        Write-Host "Stopping OpenTypeless (PID $($process.Id))..."
        $process.Kill($true)
        if (!$process.WaitForExit(15000)) {
            throw "OpenTypeless did not exit (PID $($process.Id))."
        }
    }

    if ((Test-Path -LiteralPath $previous) -and !(Test-Path -LiteralPath $output)) {
        Move-ReleaseDirectory $previous $output
    }
    Remove-BuildWorkspace
    try {
        if ((Test-Path -LiteralPath $output) -and (Get-ChildItem -LiteralPath $output -Force | Select-Object -First 1) -and
            !(Test-Path -LiteralPath (Join-Path $output 'OpenTypeless.exe') -PathType Leaf) -and
            !(Test-Path -LiteralPath (Join-Path $output 'Resources/Models') -PathType Container)) {
            throw "The release directory contains unrelated files ($output)."
        }
        $installedResources = Join-Path $output 'Resources'
        $installedModels = Join-Path $installedResources 'Models'
        $CapsWriterPath = (Resolve-Path -LiteralPath $CapsWriterPath).ProviderPath
        if (!$ModelsDirectory) {
            $ModelsDirectory = @($installedModels, (Join-Path $CapsWriterPath 'models')) |
                Where-Object { Test-Path -LiteralPath (Join-Path $_ 'Qwen3-ASR/Qwen3-ASR-1.7B/qwen3_asr_llm.gguf') } |
                Select-Object -First 1
        }
        if (!$ModelsDirectory) { throw 'Specify -ModelsDirectory with the Qwen3-ASR and ForcedAligner model packs.' }
        if (!$FFmpegPath) {
            $FFmpegPath = Join-Path $installedResources 'FFmpeg/ffmpeg.exe'
            if (!(Test-Path -LiteralPath $FFmpegPath -PathType Leaf)) {
                $ffmpegCommand = Get-Command ffmpeg.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
                $FFmpegPath = if ($ffmpegCommand) { $ffmpegCommand.Source }
            }
        }
        if (!$FFmpegPath -or !(Test-Path -LiteralPath $FFmpegPath -PathType Leaf)) {
            throw 'Specify -FFmpegPath with the path to ffmpeg.exe.'
        }
        $FFmpegPath = (Resolve-Path -LiteralPath $FFmpegPath).ProviderPath
        $ffmpegDirectory = Split-Path -Parent $FFmpegPath
        $probe = Join-Path $ffmpegDirectory 'ffprobe.exe'
        if (!(Test-Path -LiteralPath $probe -PathType Leaf)) {
            throw 'Place ffprobe.exe beside ffmpeg.exe.'
        }

        Write-Host 'Building OpenTypeless Release x64...'
        $project = Join-Path $repository 'src/App/OpenTypeless.csproj'
        $buildArguments = @('publish', $project, '--configuration', 'Release', '--runtime', 'win-x64',
            '--disable-build-servers', '-p:Platform=x64', '-p:PublishProfile=win-x64')
        if ($CppRuntimeDirectory) {
            $crt = (Resolve-Path -LiteralPath $CppRuntimeDirectory).ProviderPath
            $buildArguments += "-p:CppRuntimeDirectory=$crt"
        }
        & dotnet.exe @buildArguments
        if ($LASTEXITCODE -ne 0) { throw "Compilation failed with exit code $LASTEXITCODE." }

        Write-Host 'Assembling the portable release...'
        $null = New-Item -ItemType Directory -Path $stage
        Copy-Item -LiteralPath (Join-Path $work 'bundle/OpenTypeless.exe') -Destination $stage
        $resources = Join-Path $stage 'Resources'
        $media = New-Item -ItemType Directory -Path (Join-Path $resources 'FFmpeg') -Force
        Copy-Item -LiteralPath $FFmpegPath, $probe -Destination $media.FullName
        Get-ChildItem -LiteralPath $ffmpegDirectory -File -Filter '*.dll' |
            Where-Object Name -Match '^(av(codec|device|filter|format|util)|sw(resample|scale)|postproc|libwinpthread)-\d+\.dll$' |
            Copy-Item -Destination $media.FullName
        Copy-Notices (Join-Path $resources 'Licenses')
        & (Join-Path $PSScriptRoot 'build-speech-runtime.ps1') -CapsWriterPath $CapsWriterPath `
            -OutputPath (Join-Path $resources 'SpeechRuntime') | Out-Null
        Copy-ReleaseModels $ModelsDirectory $installedModels (Join-Path $resources 'Models')
        $config = Join-Path $installedResources 'Config'
        if (Test-Path -LiteralPath $config -PathType Container) {
            Copy-Item -LiteralPath $config -Destination $resources -Recurse
        } else {
            $null = New-Item -ItemType Directory -Path (Join-Path $resources 'Config')
        }

        if (Test-Path -LiteralPath $output) { Move-ReleaseDirectory $output $previous }
        try {
            Move-ReleaseDirectory $stage $output
        } catch {
            if (Test-Path -LiteralPath $previous) { Move-ReleaseDirectory $previous $output }
            throw
        }
    } finally {
        if ((Test-Path -LiteralPath $output) -or !(Test-Path -LiteralPath $previous)) {
            Remove-BuildWorkspace
        }
    }

    $executable = Join-Path $output 'OpenTypeless.exe'
    if ($NoLaunch) {
        Write-Host "Published $executable"
        return
    }
    $launch = @{ FilePath = $executable; WorkingDirectory = $output; PassThru = $true }
    if (!$isAdministrator) { $launch.Verb = 'RunAs' }
    Write-Host "Launching $executable"
    $running = Start-Process @launch
    Write-Host "OpenTypeless started (PID $($running.Id))."
} finally {
    $buildLock.Dispose()
}
