[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $OutputDirectory,
    [Parameter(Mandatory)] [string] $CompiledExecutable,
    [string] $ModelsDirectory = $env:OPENTYPELESS_PUBLISH_MODELS,
    [string] $CapsWriterPath = $env:OPENTYPELESS_PUBLISH_CAPSWRITER,
    [string] $FFmpegPath = $env:OPENTYPELESS_PUBLISH_FFMPEG
)

$ErrorActionPreference = 'Stop'
& "$PSScriptRoot/check-localization.ps1"
$projectRoot = Split-Path $PSScriptRoot
$output = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($OutputDirectory))
$parent = [IO.Path]::GetDirectoryName($output)
$name = [IO.Path]::GetFileName($output)
if (!$parent -or $projectRoot.StartsWith("$output\", [StringComparison]::OrdinalIgnoreCase) -or $output -eq $projectRoot) {
    throw 'Choose a dedicated publish directory.'
}
if ((Test-Path -LiteralPath $output) -and ((Get-Item -LiteralPath $output).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'The publish directory must not be a link.'
}
if ((Test-Path -LiteralPath $output) -and (Get-ChildItem -LiteralPath $output -Force | Select-Object -First 1) -and
    !((Test-Path -LiteralPath "$output/OpenTypeless.exe") -and
      ((Test-Path -LiteralPath "$output/OpenTypeless.deps.json") -or (Test-Path -LiteralPath "$output/Resources/Models")))) {
    throw "The directory contains files from outside a recognized release: $output"
}
$installedResources = Join-Path $projectRoot 'artifacts/OpenTypeless/Resources'
if (!$CapsWriterPath) { $CapsWriterPath = 'C:/GreenSoftware/CapsWriter-Offline' }
$bundled = Get-Content -Raw -LiteralPath "$PSScriptRoot/bundled-models.json" | ConvertFrom-Json -AsHashtable
if (!$ModelsDirectory) {
    $ModelsDirectory = @("$output/Resources/Models", "$installedResources/Models", "$CapsWriterPath/models") |
        Where-Object { Test-Path -LiteralPath (Join-Path $_ 'Qwen3-ASR/Qwen3-ASR-1.7B/qwen3_asr_llm.gguf') } |
        Select-Object -First 1
}
if (!$ModelsDirectory) { throw 'Specify -ModelsDirectory with the Qwen3-ASR and ForcedAligner model packs.' }
function Copy-BundledModels([string] $destination) {
    foreach ($pack in $bundled.Keys) {
        $folder = New-Item -ItemType Directory -Force -Path (Join-Path $destination $pack)
        foreach ($file in $bundled[$pack].Keys) {
            $copy = Join-Path $folder.FullName $file
            Copy-Item -LiteralPath (Join-Path $ModelsDirectory "$pack/$file") -Destination $copy
            if ((Get-FileHash -LiteralPath $copy).Hash -ne $bundled[$pack][$file]) {
                throw "Model checksum mismatch for $pack/$file"
            }
        }
        $bundled[$pack] | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $folder.FullName '.opentypeless-sha256.json') -Encoding utf8NoBOM
    }
}
function Copy-AdditionalModels([string] $source, [string] $destination) {
    if (!(Test-Path -LiteralPath $source -PathType Container)) { return }
    foreach ($group in Get-ChildItem -LiteralPath $source -Directory) {
        foreach ($pack in Get-ChildItem -LiteralPath $group.FullName -Directory) {
            if ($bundled.Contains("$($group.Name)/$($pack.Name)")) { continue }
            $folder = New-Item -ItemType Directory -Force -Path (Join-Path $destination $group.Name)
            Copy-Item -LiteralPath $pack.FullName -Destination $folder.FullName -Recurse
        }
    }
}
function Move-ReleaseDirectory([string] $source, [string] $destination) {
    for ($attempt = 0; $attempt -lt 12; $attempt++) {
        try { [IO.Directory]::Move($source, $destination); return }
        catch {
            if ($attempt -eq 11 -or $_.Exception.GetBaseException() -isnot [IO.IOException] -and
                $_.Exception.GetBaseException() -isnot [UnauthorizedAccessException]) { throw }
            Start-Sleep -Milliseconds 750
        }
    }
}
if (!$FFmpegPath) {
    $FFmpegPath = @("$projectRoot/artifacts/media-build/ffmpeg.exe", "$projectRoot/artifacts/ffmpeg-win-x64/ffmpeg.exe", "$output/Resources/FFmpeg/ffmpeg.exe", "$installedResources/FFmpeg/ffmpeg.exe") |
        Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
}
if (!$FFmpegPath -or !(Test-Path -LiteralPath $FFmpegPath -PathType Leaf)) {
    throw 'Specify -FFmpegPath with the path to ffmpeg.exe.'
}
$FFmpegPath = (Resolve-Path -LiteralPath $FFmpegPath).Path
$probe = Join-Path (Split-Path $FFmpegPath) 'ffprobe.exe'
if (!(Test-Path -LiteralPath $probe -PathType Leaf)) {
    throw 'Place ffprobe.exe beside ffmpeg.exe.'
}
function Copy-Notices([string] $directory) {
    $notices = New-Item -Path $directory -ItemType Directory -Force
    Get-ChildItem -LiteralPath (Join-Path $projectRoot 'licenses') -File | Copy-Item -Destination $notices.FullName -Force
    $dotnetDirectory = Split-Path (Get-Command dotnet.exe).Source
    foreach ($file in 'LICENSE.txt', 'ThirdPartyNotices.txt') {
        Copy-Item -LiteralPath (Join-Path $dotnetDirectory $file) -Destination (Join-Path $directory "DotNet-$file")
    }
    $assets = Get-Content -Raw -LiteralPath (Join-Path $projectRoot 'src/App/obj/project.assets.json') | ConvertFrom-Json
    foreach ($packageName in 'Microsoft.WindowsAppSDK.WinUI', 'Microsoft.WindowsAppSDK.Foundation', 'Microsoft.WindowsAppSDK.InteractiveExperiences', 'Microsoft.WindowsAppSDK.DWrite') {
        $package = $assets.libraries.PSObject.Properties | Where-Object Name -like "$packageName/*" | Select-Object -First 1
        $folder = $assets.packageFolders.PSObject.Properties.Name |
            ForEach-Object { Join-Path $_ $package.Value.path } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        Get-ChildItem -LiteralPath $folder -File | Where-Object { $_.BaseName -in 'LICENSE','NOTICE' } |
            ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $directory "$packageName-$($_.BaseName).txt") }
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'build-ffmpeg.sh') -Destination $notices.FullName
}

$work = Join-Path $parent ('.opentypeless-' + [guid]::NewGuid().ToString('N'))
$stage = Join-Path $work 'publish'
$previous = Join-Path $work 'previous'
$archive = Join-Path $parent "$name-win-x64.zip"
$null = New-Item -ItemType Directory -Path $stage -Force
try {
    Copy-Item -LiteralPath $CompiledExecutable -Destination "$stage/OpenTypeless.exe"
    $resources = Join-Path $stage 'Resources'
    $tools = New-Item -Path "$resources/FFmpeg" -ItemType Directory -Force
    Copy-Item -LiteralPath $FFmpegPath,$probe -Destination $tools.FullName
    $mediaLibraries = Get-ChildItem -LiteralPath (Split-Path $FFmpegPath) -File -Filter '*.dll' |
        Where-Object Name -Match '^(av(codec|device|filter|format|util)|sw(resample|scale)|postproc|libwinpthread)-\d+\.dll$'
    $mediaLibraries | Copy-Item -Destination $tools.FullName
    Copy-Notices "$resources/Licenses"
    & "$PSScriptRoot/build-speech-runtime.ps1" -CapsWriterPath $CapsWriterPath -OutputPath "$resources/SpeechRuntime" | Out-Host
    $models = New-Item -Path "$resources/Models" -ItemType Directory
    Copy-BundledModels $models.FullName
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, "$work/package.zip", [IO.Compression.CompressionLevel]::Optimal, $false)

    # Only the local installation inherits personal settings and additional models.
    if (Test-Path -LiteralPath "$output/Resources/Config") {
        Copy-Item -LiteralPath "$output/Resources/Config" -Destination $resources -Recurse
    } else { $null = New-Item -ItemType Directory -Path "$resources/Config" }
    Copy-AdditionalModels "$output/Resources/Models" $models.FullName
    if (Test-Path -LiteralPath $output) { Move-ReleaseDirectory $output $previous }
    try {
        Move-ReleaseDirectory $stage $output
        [IO.File]::Move("$work/package.zip", $archive, $true)
    } catch {
        if (!(Test-Path -LiteralPath $stage)) { Move-ReleaseDirectory $output $stage }
        if (Test-Path -LiteralPath $previous) { Move-ReleaseDirectory $previous $output }
        throw
    }
    Write-Output (Join-Path $output 'OpenTypeless.exe'), $archive
} finally {
    # A failed rollback leaves the previous installation available for recovery.
    $owned = Get-Item -LiteralPath $work
    if (Test-Path -LiteralPath "$work/package.zip") {
        Write-Warning "Completed package retained for recovery in $work"
    } elseif ($owned.Parent.FullName -eq $parent -and !$owned.LinkType -and
        (!(Test-Path -LiteralPath $previous) -or ((Test-Path -LiteralPath $output) -and !(Test-Path -LiteralPath "$work/package.zip")))) {
        Remove-Item -LiteralPath $owned.FullName -Recurse -Force
    }
}
