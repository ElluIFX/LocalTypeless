#Requires -Version 7.0
[CmdletBinding()]
param(
    [string] $ModelsDirectory,
    [string] $NativeRuntimeSource,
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
        Get-ChildItem -LiteralPath $directory -Force | Where-Object { $_.Name -notlike 'sandbox-*' } | ForEach-Object {
            Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

function Copy-Notices([string] $Destination) {
    $null = New-Item -ItemType Directory -Path $Destination
    Get-ChildItem -LiteralPath (Join-Path $repository 'licenses') -File | Copy-Item -Destination $Destination
    $dotnetDirectory = Split-Path (Get-Command dotnet.exe).Source
    foreach ($file in 'LICENSE.txt', 'ThirdPartyNotices.txt') {
        Copy-Item -LiteralPath (Join-Path $dotnetDirectory $file) -Destination (Join-Path $Destination "DotNet-$file")
    }
    $assets = Get-Content -Raw -LiteralPath (Join-Path $work 'obj/LocalTypeless/project.assets.json') | ConvertFrom-Json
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
            Set-Content -LiteralPath (Join-Path $folder.FullName '.localtypeless-sha256.json') -Encoding utf8NoBOM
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
$possibleProcesses = @(Get-Process -Name LocalTypeless -ErrorAction SilentlyContinue | Where-Object SessionId -eq $session)
if ($possibleProcesses | Where-Object { !$_.Path }) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class LocalTypelessBuildProcess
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
    if (!$path) { $path = [LocalTypelessBuildProcess]::GetImagePath($process.Id) }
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
    Write-Host 'Requesting administrator rights to restart the running LocalTypeless build.'
    $runner = Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -Verb RunAs -WindowStyle Hidden -PassThru `
        -WorkingDirectory $repository -ArgumentList '-NoProfile', '-EncodedCommand', $encoded
    $runner.WaitForExit()
    if ($runner.ExitCode -ne 0) {
        throw "The elevated build failed with exit code $($runner.ExitCode)."
    }
    return
}

$artifacts = Get-WorkspacePath 'artifacts'
$output = Get-WorkspacePath 'artifacts/LocalTypeless'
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
        Write-Host "Stopping LocalTypeless (PID $($process.Id))..."
        $process.Kill($true)
        if (!$process.WaitForExit(15000)) {
            throw "LocalTypeless did not exit (PID $($process.Id))."
        }
    }

    if ((Test-Path -LiteralPath $previous) -and !(Test-Path -LiteralPath $output)) {
        Move-ReleaseDirectory $previous $output
    }
    Remove-BuildWorkspace
    try {
        if ((Test-Path -LiteralPath $output) -and (Get-ChildItem -LiteralPath $output -Force | Select-Object -First 1) -and
            !(Test-Path -LiteralPath (Join-Path $output 'LocalTypeless.exe') -PathType Leaf) -and
            !(Test-Path -LiteralPath (Join-Path $output 'Resources/Models') -PathType Container)) {
            throw "The release directory contains unrelated files ($output)."
        }
        $installedResources = Join-Path $output 'Resources'
        $installedModels = Join-Path $installedResources 'Models'
        if (!$ModelsDirectory) {
            $ModelsDirectory = @($installedModels) |
                Where-Object { Test-Path -LiteralPath (Join-Path $_ 'Qwen3-ASR/Qwen3-ASR-1.7B/qwen3_asr_llm.gguf') } |
                Select-Object -First 1
        }
        if (!$FFmpegPath) {
            $ffmpegCandidates = @(
                (Join-Path $output 'FFmpeg/ffmpeg.exe'),
                (Join-Path $installedResources 'FFmpeg/ffmpeg.exe')
            )
            $FFmpegPath = $ffmpegCandidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
            if (!$FFmpegPath) {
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

        Write-Host 'Building LocalTypeless multi-process Release x64...'
        $appBundle = Join-Path $work 'bundle'
        $inputBundle = Join-Path $work 'bundle-input'
        $speechBundle = Join-Path $work 'bundle-speech'

        $project = Join-Path $repository 'src/App/LocalTypeless.csproj'
        $buildArguments = @('publish', $project, '--configuration', 'Release', '--runtime', 'win-x64',
            '--disable-build-servers', '-p:Platform=x64', '-p:PublishProfile=win-x64')
        if ($CppRuntimeDirectory) {
            $crt = (Resolve-Path -LiteralPath $CppRuntimeDirectory).ProviderPath
            $buildArguments += "-p:CppRuntimeDirectory=$crt"
        }
        & dotnet.exe @buildArguments
        if ($LASTEXITCODE -ne 0) { throw "LocalTypeless compilation failed with exit code $LASTEXITCODE." }

        & dotnet.exe publish (Join-Path $repository 'src/InputHost/LocalTypeless.InputHost.csproj') `
            --configuration Release --runtime win-x64 --disable-build-servers -p:Platform=x64 -o $inputBundle
        if ($LASTEXITCODE -ne 0) { throw "InputHost compilation failed with exit code $LASTEXITCODE." }

        & dotnet.exe publish (Join-Path $repository 'src/SpeechHost/LocalTypeless.SpeechHost.csproj') `
            --configuration Release --runtime win-x64 --disable-build-servers -p:Platform=x64 -o $speechBundle
        if ($LASTEXITCODE -ne 0) { throw "SpeechHost compilation failed with exit code $LASTEXITCODE." }

        Write-Host 'Compiling LocalTypeless.LlamaHost.exe (native C++ Vulkan/CPU GGUF host)...'
        $llamaDir = Join-Path $repository 'src/LlamaHost'
        $llamaSrc = Join-Path $llamaDir 'main.cpp'
        $llamaRc = Join-Path $llamaDir 'LlamaHost.rc'
        $llamaRes = Join-Path $work 'LlamaHost.res'
        $llamaOut = Join-Path $speechBundle 'LocalTypeless.LlamaHost.exe'
        $llamaObj = Join-Path $work 'LlamaHost.obj'
        $vcvarsCandidates = @(
            'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat',
            'C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat',
            'C:\Program Files\Microsoft Visual Studio\2022\Professional\VC\Auxiliary\Build\vcvars64.bat',
            'C:\Program Files\Microsoft Visual Studio\2022\Enterprise\VC\Auxiliary\Build\vcvars64.bat',
            'C:\Program Files\Microsoft Visual Studio\18\Community\VC\Auxiliary\Build\vcvars64.bat'
        )
        $vcvars = $vcvarsCandidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
        if (-not $vcvars) { throw 'Visual Studio C++ Build Tools (vcvars64.bat) not found for LocalTypeless.LlamaHost.exe.' }
        & cmd.exe /c "call `"$vcvars`" >nul 2>&1 && rc.exe /nologo /I `"$llamaDir`" /fo `"$llamaRes`" `"$llamaRc`" && cl.exe /nologo /std:c++17 /W3 /EHsc /O2 /Fe:`"$llamaOut`" /Fo:`"$llamaObj`" `"$llamaSrc`" `"$llamaRes`""
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $llamaOut -PathType Leaf)) {
            throw "LlamaHost compilation failed with exit code $LASTEXITCODE."
        }

        Write-Host 'Assembling the portable multi-process release...'
        $null = New-Item -ItemType Directory -Path $stage
        Copy-Item -Path (Join-Path $appBundle '*') -Destination $stage -Recurse -Force
        foreach ($extraBundle in @($inputBundle, $speechBundle)) {
            Get-ChildItem -LiteralPath $extraBundle -File | Where-Object { $_.Extension -ne '.pdb' } | ForEach-Object {
                $dest = Join-Path $stage $_.Name
                if (-not (Test-Path -LiteralPath $dest) -or $_.Name -like 'LocalTypeless.*') {
                    Copy-Item -LiteralPath $_.FullName -Destination $dest -Force
                }
            }
        }
        Get-ChildItem -LiteralPath $stage -Filter '*.pdb' -Recurse -File | Remove-Item -Force -ErrorAction SilentlyContinue

        $licensePath = Join-Path $repository 'LICENSE'
        if (Test-Path -LiteralPath $licensePath -PathType Leaf) {
            Copy-Item -LiteralPath $licensePath -Destination (Join-Path $stage 'LICENSE') -Force
        }

        $media = New-Item -ItemType Directory -Path (Join-Path $stage 'FFmpeg') -Force
        Copy-Item -LiteralPath $FFmpegPath, $probe -Destination $media.FullName -Force
        Get-ChildItem -LiteralPath $ffmpegDirectory -File -Filter '*.dll' |
            Where-Object Name -Match '^(av(codec|device|filter|format|util)|sw(resample|scale)|postproc|libwinpthread)-\d+\.dll$' |
            Copy-Item -Destination $media.FullName -Force
        Copy-Notices (Join-Path $stage 'Licenses')

        $nativeArgs = @{ OutputPath = $stage }
        if ($NativeRuntimeSource) { $nativeArgs.SourcePath = $NativeRuntimeSource }
        & (Join-Path $PSScriptRoot 'build-native-runtime.ps1') @nativeArgs

        $resources = Join-Path $stage 'Resources'
        $null = New-Item -ItemType Directory -Path $resources -Force
        if ($ModelsDirectory) {
            Copy-ReleaseModels $ModelsDirectory $installedModels (Join-Path $resources 'Models')
        }
        $config = Join-Path $installedResources 'Config'
        if (Test-Path -LiteralPath $config -PathType Container) {
            Copy-Item -LiteralPath $config -Destination $resources -Recurse
        } else {
            $null = New-Item -ItemType Directory -Path (Join-Path $resources 'Config')
        }

        $moved = $false
        try {
            if (Test-Path -LiteralPath $output) { Move-ReleaseDirectory $output $previous }
            Move-ReleaseDirectory $stage $output
            $moved = $true
        } catch {
            if ((Test-Path -LiteralPath $previous) -and -not (Test-Path -LiteralPath $output)) {
                Move-ReleaseDirectory $previous $output
            }
            Write-Host "Directory move blocked ($($_.Exception.Message)); updating $output in-place while preserving Resources/..."
            if (-not (Test-Path -LiteralPath $output)) {
                $null = New-Item -ItemType Directory -Path $output -Force
            }
            Get-ChildItem -LiteralPath $output -Force | Where-Object { $_.Name -ine 'Resources' } | ForEach-Object {
                Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction SilentlyContinue
            }
            Get-ChildItem -LiteralPath $stage -Force | Where-Object { $_.Name -ine 'Resources' } | ForEach-Object {
                Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $output $_.Name) -Recurse -Force
            }
            $moved = $true
        }
        if (-not $moved) { throw "Failed to deploy $stage to $output." }
    } finally {
        if ((Test-Path -LiteralPath $output) -or !(Test-Path -LiteralPath $previous)) {
            Remove-BuildWorkspace
        }
    }

    $executable = Join-Path $output 'LocalTypeless.exe'
    if ($NoLaunch) {
        Write-Host "Published $executable"
        return
    }
    Write-Host "Launching $executable (normal privilege; InputHost handles elevation)"
    $running = Start-Process -FilePath $executable -WorkingDirectory $output -PassThru
    Write-Host "LocalTypeless started (PID $($running.Id))."
} finally {
    $buildLock.Dispose()
}
