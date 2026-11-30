#Requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateSet('x64')]
    [string] $Platform = 'x64',

    [string] $ExpectedTag,

    [string] $CapsWriterPath = 'C:/GreenSoftware/CapsWriter-Offline',

    [string] $FFmpegPath,

    [string] $CppRuntimeDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repository = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath
$propsPath = Join-Path $repository 'Directory.Build.props'
[xml] $props = Get-Content -LiteralPath $propsPath -Raw
$version = ($props.Project.PropertyGroup.Version | Select-Object -First 1).Trim()
if (-not $version) {
    throw "Unable to read <Version> from $propsPath."
}

$tag = "v$version"
if ($ExpectedTag -and $ExpectedTag -ne $tag) {
    throw "Release tag '$ExpectedTag' does not match Directory.Build.props version '$tag'."
}

Write-Host "Checking localization resources..."
& (Join-Path $repository 'tests/show-localization.ps1') | Out-Null

$artifactsDirectory = Join-Path $repository 'artifacts'
$installedResources = Join-Path $artifactsDirectory 'OpenTypeless/Resources'
$workDirectory = Join-Path $artifactsDirectory '.build'
$releaseDirectory = Join-Path $artifactsDirectory 'release'
$stagingDirectory = Join-Path $artifactsDirectory 'release-staging'
$bundleExecutable = Join-Path $workDirectory 'bundle/OpenTypeless.exe'

if (-not $FFmpegPath) {
    $FFmpegPath = Join-Path $installedResources 'FFmpeg/ffmpeg.exe'
    if (-not (Test-Path -LiteralPath $FFmpegPath -PathType Leaf)) {
        $ffmpegCommand = Get-Command ffmpeg.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        $FFmpegPath = if ($ffmpegCommand) { $ffmpegCommand.Source }
    }
}
if (-not $FFmpegPath -or -not (Test-Path -LiteralPath $FFmpegPath -PathType Leaf)) {
    throw 'Specify -FFmpegPath with the path to ffmpeg.exe.'
}
$FFmpegPath = (Resolve-Path -LiteralPath $FFmpegPath).ProviderPath
$ffmpegDirectory = Split-Path -Parent $FFmpegPath
$ffprobePath = Join-Path $ffmpegDirectory 'ffprobe.exe'
if (-not (Test-Path -LiteralPath $ffprobePath -PathType Leaf)) {
    throw 'Place ffprobe.exe beside ffmpeg.exe.'
}

if (Test-Path -LiteralPath $releaseDirectory) {
    Remove-Item -LiteralPath $releaseDirectory -Recurse -Force
}
if (Test-Path -LiteralPath $stagingDirectory) {
    Remove-Item -LiteralPath $stagingDirectory -Recurse -Force
}
$null = New-Item -ItemType Directory -Path $releaseDirectory -Force
$null = New-Item -ItemType Directory -Path $stagingDirectory -Force

Write-Host "Publishing OpenTypeless $version ($Platform, with SpeechRuntime and FFmpeg)..."
$project = Join-Path $repository 'src/App/OpenTypeless.csproj'
$publishArgs = @(
    'publish', $project,
    '--configuration', 'Release',
    '--runtime', "win-$Platform",
    '--disable-build-servers',
    "-p:Platform=$Platform",
    '-p:PublishProfile=win-x64'
)
if ($CppRuntimeDirectory) {
    $crt = (Resolve-Path -LiteralPath $CppRuntimeDirectory).ProviderPath
    $publishArgs += "-p:CppRuntimeDirectory=$crt"
}
& dotnet.exe @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}
if (-not (Test-Path -LiteralPath $bundleExecutable -PathType Leaf)) {
    throw "Published executable not found at $bundleExecutable."
}

function Copy-Notices([string] $Destination) {
    $null = New-Item -ItemType Directory -Path $Destination -Force
    Get-ChildItem -LiteralPath (Join-Path $repository 'licenses') -File | Copy-Item -Destination $Destination -Force
    $dotnetDirectory = Split-Path (Get-Command dotnet.exe).Source
    foreach ($file in 'LICENSE.txt', 'ThirdPartyNotices.txt') {
        $src = Join-Path $dotnetDirectory $file
        if (Test-Path -LiteralPath $src -PathType Leaf) {
            Copy-Item -LiteralPath $src -Destination (Join-Path $Destination "DotNet-$file") -Force
        }
    }
    $assetsPath = Join-Path $workDirectory 'obj/OpenTypeless/project.assets.json'
    if (Test-Path -LiteralPath $assetsPath -PathType Leaf) {
        $assets = Get-Content -Raw -LiteralPath $assetsPath | ConvertFrom-Json
        foreach ($packageName in 'Microsoft.WindowsAppSDK.WinUI', 'Microsoft.WindowsAppSDK.Foundation',
            'Microsoft.WindowsAppSDK.InteractiveExperiences', 'Microsoft.WindowsAppSDK.DWrite') {
            $package = $assets.libraries.PSObject.Properties | Where-Object Name -like "$packageName/*" | Select-Object -First 1
            if (-not $package) { continue }
            $folder = $assets.packageFolders.PSObject.Properties.Name |
                ForEach-Object { Join-Path $_ $package.Value.path } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
            if (-not $folder) { continue }
            Get-ChildItem -LiteralPath $folder -File | Where-Object BaseName -in 'LICENSE', 'NOTICE' |
                ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $Destination "$packageName-$($_.BaseName).txt") -Force }
        }
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'build-ffmpeg.sh') -Destination $Destination -Force
}

$packageName = "OpenTypeless-$version-win-$Platform"
$packageRoot = Join-Path $stagingDirectory $packageName
$resourcesRoot = Join-Path $packageRoot 'Resources'
$null = New-Item -ItemType Directory -Path $resourcesRoot -Force

Copy-Item -LiteralPath $bundleExecutable -Destination (Join-Path $packageRoot 'OpenTypeless.exe') -Force
$licensePath = Join-Path $repository 'LICENSE'
if (Test-Path -LiteralPath $licensePath -PathType Leaf) {
    Copy-Item -LiteralPath $licensePath -Destination (Join-Path $packageRoot 'LICENSE') -Force
}

Write-Host "Bundling FFmpeg..."
$mediaDir = New-Item -ItemType Directory -Path (Join-Path $resourcesRoot 'FFmpeg') -Force
Copy-Item -LiteralPath $FFmpegPath, $ffprobePath -Destination $mediaDir.FullName -Force
Get-ChildItem -LiteralPath $ffmpegDirectory -File -Filter '*.dll' |
    Where-Object Name -Match '^(av(codec|device|filter|format|util)|sw(resample|scale)|postproc|libwinpthread)-\d+\.dll$' |
    Copy-Item -Destination $mediaDir.FullName -Force

Write-Host "Bundling third-party licenses..."
Copy-Notices (Join-Path $resourcesRoot 'Licenses')

Write-Host "Bundling SpeechRuntime..."
$speechRuntimeDest = Join-Path $resourcesRoot 'SpeechRuntime'
if (Test-Path -LiteralPath $CapsWriterPath -PathType Container) {
    & (Join-Path $PSScriptRoot 'build-speech-runtime.ps1') -CapsWriterPath $CapsWriterPath -OutputPath $speechRuntimeDest | Out-Null
} else {
    $existingRuntime = Join-Path $installedResources 'SpeechRuntime'
    if (-not (Test-Path -LiteralPath (Join-Path $existingRuntime 'python.exe') -PathType Leaf)) {
        throw "SpeechRuntime was not found. Provide -CapsWriterPath or run scripts/build.ps1 first."
    }
    Copy-Item -LiteralPath $existingRuntime -Destination $speechRuntimeDest -Recurse -Force
    Get-ChildItem -LiteralPath $speechRuntimeDest -Directory -Recurse -Filter '__pycache__' | Remove-Item -Recurse -Force
}

$archivePath = Join-Path $releaseDirectory "$packageName.zip"
Write-Host "Creating archive $archivePath..."
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $packageRoot,
    $archivePath,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $false
)

$checksumPath = Join-Path $releaseDirectory 'SHA256SUMS.txt'
$checksumLines = Get-ChildItem -LiteralPath $releaseDirectory -File |
    Where-Object { $_.Name -ne 'SHA256SUMS.txt' } |
    Sort-Object Name |
    ForEach-Object {
        $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $($_.Name)"
    }
[System.IO.File]::WriteAllLines($checksumPath, $checksumLines, [System.Text.UTF8Encoding]::new($false))

Remove-Item -LiteralPath $stagingDirectory -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "Release assets ($tag):"
Get-ChildItem -LiteralPath $releaseDirectory -File | Sort-Object Name | ForEach-Object {
    $mb = [Math]::Round($_.Length / 1MB, 2)
    Write-Host "  $($_.FullName) ($mb MB)"
}
