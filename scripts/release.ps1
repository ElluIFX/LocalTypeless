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
$workDirectory = Join-Path $artifactsDirectory '.build'
function Get-ReleaseDirectory([string] $Name) {
    $directory = [IO.Path]::GetFullPath((Join-Path $artifactsDirectory $Name))
    if ([IO.Path]::GetDirectoryName($directory) -ne $artifactsDirectory) {
        throw "The release directory must be inside $artifactsDirectory ($directory)."
    }
    foreach ($path in $artifactsDirectory, $directory) {
        $item = Get-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
        if ($item -and (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint))) {
            throw "The release directory must not use a file or directory link ($path)."
        }
    }
    return $directory
}

$releaseDirectory = Get-ReleaseDirectory 'release'
$stagingDirectory = Get-ReleaseDirectory 'release-staging'
$bundleExecutable = Join-Path $workDirectory 'bundle/LocalTypeless.exe'

if (Test-Path -LiteralPath $releaseDirectory) {
    Remove-Item -LiteralPath $releaseDirectory -Recurse -Force
}
if (Test-Path -LiteralPath $stagingDirectory) {
    Remove-Item -LiteralPath $stagingDirectory -Recurse -Force
}
$null = New-Item -ItemType Directory -Path $releaseDirectory -Force
$null = New-Item -ItemType Directory -Path $stagingDirectory -Force

Write-Host "Publishing LocalTypeless $version ($Platform, multi-process native runtime, no Resources/)..."
$project = Join-Path $repository 'src/App/LocalTypeless.csproj'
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
    throw "dotnet publish (App) failed with exit code $LASTEXITCODE."
}
if (-not (Test-Path -LiteralPath $bundleExecutable -PathType Leaf)) {
    throw "Published executable not found at $bundleExecutable."
}

$inputBundle = Join-Path $workDirectory 'bundle-input'
$speechBundle = Join-Path $workDirectory 'bundle-speech'
& dotnet.exe publish (Join-Path $repository 'src/InputHost/LocalTypeless.InputHost.csproj') `
    --configuration Release --runtime "win-$Platform" --disable-build-servers "-p:Platform=$Platform" -o $inputBundle
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (InputHost) failed with exit code $LASTEXITCODE." }

& dotnet.exe publish (Join-Path $repository 'src/SpeechHost/LocalTypeless.SpeechHost.csproj') `
    --configuration Release --runtime "win-$Platform" --disable-build-servers "-p:Platform=$Platform" -o $speechBundle
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (SpeechHost) failed with exit code $LASTEXITCODE." }

$llamaDir = Join-Path $repository 'src/LlamaHost'
$llamaSrc = Join-Path $llamaDir 'main.cpp'
$llamaRc = Join-Path $llamaDir 'LlamaHost.rc'
$llamaRes = Join-Path $workDirectory 'LlamaHost.res'
$llamaOut = Join-Path $speechBundle 'LocalTypeless.LlamaHost.exe'
$llamaObj = Join-Path $workDirectory 'LlamaHost.obj'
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
    $assetsPath = Join-Path $workDirectory 'obj/LocalTypeless/project.assets.json'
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

$packageName = "LocalTypeless-$version-win-$Platform"
$packageRoot = Join-Path $stagingDirectory $packageName
$bin = Join-Path $packageRoot 'Bin'
$null = New-Item -ItemType Directory -Path $bin -Force

Copy-Item -Path (Join-Path $workDirectory 'bundle\*') -Destination $bin -Recurse -Force
foreach ($extraBundle in @($inputBundle, $speechBundle)) {
    Get-ChildItem -LiteralPath $extraBundle -File | Where-Object { $_.Extension -ne '.pdb' } | ForEach-Object {
        $dest = Join-Path $bin $_.Name
        if (-not (Test-Path -LiteralPath $dest) -or $_.Name -like 'LocalTypeless.*') {
            Copy-Item -LiteralPath $_.FullName -Destination $dest -Force
        }
    }
}
Get-ChildItem -LiteralPath $bin -Filter '*.pdb' -Recurse -File | Remove-Item -Force -ErrorAction SilentlyContinue

Write-Host 'Compiling the LocalTypeless launcher...'
$launcherDir = Join-Path $repository 'src/Launcher'
$launcherSrc = Join-Path $launcherDir 'main.cpp'
$launcherRc = Join-Path $launcherDir 'Launcher.rc'
$launcherRes = Join-Path $workDirectory 'Launcher.res'
$launcherOut = Join-Path $packageRoot 'LocalTypeless.exe'
$launcherObj = Join-Path $workDirectory 'Launcher.obj'
& cmd.exe /c "call `"$vcvars`" >nul 2>&1 && rc.exe /nologo /I `"$launcherDir`" /fo `"$launcherRes`" `"$launcherRc`" && cl.exe /nologo /std:c++17 /W4 /WX /EHsc /O1 /MT /DUNICODE /D_UNICODE /Fe:`"$launcherOut`" /Fo:`"$launcherObj`" `"$launcherSrc`" `"$launcherRes`" /link /SUBSYSTEM:WINDOWS"
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $launcherOut -PathType Leaf)) {
    throw "Launcher compilation failed with exit code $LASTEXITCODE."
}

$licensePath = Join-Path $repository 'LICENSE'
if (Test-Path -LiteralPath $licensePath -PathType Leaf) {
    Copy-Item -LiteralPath $licensePath -Destination (Join-Path $packageRoot 'LICENSE') -Force
}

Write-Host "Bundling third-party licenses..."
Copy-Notices (Join-Path $bin 'Licenses')

Write-Host "Bundling native speech runtime DLLs..."
& (Join-Path $PSScriptRoot 'build-native-runtime.ps1') -OutputPath $bin

$resourcesDirectory = Get-ChildItem -LiteralPath $packageRoot -Recurse -Directory -Force -Filter 'Resources' |
    Select-Object -First 1
if ($resourcesDirectory) {
    throw "Resources directories are not allowed in a release package ($($resourcesDirectory.FullName))."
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

$archive = [System.IO.Compression.ZipFile]::OpenRead($archivePath)
try {
    $resourcesEntry = $archive.Entries | Where-Object FullName -Match '(^|[\\/])Resources([\\/]|$)' |
        Select-Object -First 1
} finally {
    $archive.Dispose()
}
if ($resourcesEntry) {
    Remove-Item -LiteralPath $archivePath -Force
    throw "Resources entries are not allowed in a release archive ($($resourcesEntry.FullName))."
}

$checksumPath = Join-Path $releaseDirectory 'SHA256SUMS.txt'
$checksumLines = Get-ChildItem -LiteralPath $releaseDirectory -File |
    Where-Object { $_.Name -ne 'SHA256SUMS.txt' } |
    Sort-Object Name |
    ForEach-Object {
        $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $($_.Name)"
    }
[System.IO.File]::WriteAllLines($checksumPath, $checksumLines, [System.Text.UTF8Encoding]::new($false))

Remove-Item -LiteralPath (Get-ReleaseDirectory 'release-staging') -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "Release assets ($tag):"
Get-ChildItem -LiteralPath $releaseDirectory -File | Sort-Object Name | ForEach-Object {
    $mb = [Math]::Round($_.Length / 1MB, 2)
    Write-Host "  $($_.FullName) ($mb MB)"
}
