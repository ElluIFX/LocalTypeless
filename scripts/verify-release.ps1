[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Archive,
    [Parameter(Mandatory)] [string] $Destination,
    [Parameter(Mandatory)] [string] $ChecksDirectory,
    [Parameter(Mandatory)] [string] $FixturesDirectory,
    [Parameter(Mandatory)] [string] $AdditionalModelsDirectory,
    [string] $UiCheck = (Join-Path (Split-Path $PSScriptRoot) 'tests/DesktopChecks/verify-release-ui.ps1'),
    [string] $SubtitleCheck = (Join-Path (Split-Path $PSScriptRoot) 'tests/DesktopChecks/verify-subtitles.ps1'),
    [Parameter(Mandatory)] [string] $EvidenceDirectory,
    [string] $ExpectedText
)

$ErrorActionPreference = 'Stop'
if ($env:USERNAME -ne 'WDAGUtilityAccount') { throw 'Run release verification inside Windows Sandbox.' }
if (Test-Path -LiteralPath $Destination) { throw 'Choose a new directory for the extracted package.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($Archive)
try {
    $entries = @($zip.Entries | ForEach-Object { $_.FullName.Replace('\','/') })
    $roots = @($entries | ForEach-Object { $_.Split('/')[0] } | Sort-Object -Unique)
    if (Compare-Object $roots @('OpenTypeless.exe','Resources')) { throw 'Unexpected archive layout.' }
    if ($entries -match '(?i)(^|/)(__pycache__|Config|tests?)(/|$)|whisper|\.(pdb|lib|pyi|mp3|mp4|srt|log)$') {
        throw 'The package contains private, obsolete, test or development files.'
    }
} finally { $zip.Dispose() }
[IO.Compression.ZipFile]::ExtractToDirectory($Archive, $Destination)
$executable = Get-Item -LiteralPath (Join-Path $Destination 'OpenTypeless.exe')
Write-Output "OpenTypeless $($executable.VersionInfo.ProductVersion), SHA256 $((Get-FileHash -LiteralPath $executable.FullName).Hash)"
$resources = Join-Path $Destination 'Resources'
$packs = @(Get-ChildItem -LiteralPath "$resources/Models" -Filter '.opentypeless-sha256.json' -File -Force -Recurse)
if ($packs.Count -ne 2) { throw 'The package must include the default recognizer and aligner.' }
foreach ($pack in $packs) {
    $manifest = Get-Content -LiteralPath $pack.FullName -Raw | ConvertFrom-Json
    foreach ($property in $manifest.PSObject.Properties) {
        if ((Get-FileHash -LiteralPath (Join-Path $pack.DirectoryName $property.Name)).Hash -ne $property.Value) {
            throw "Model file checksum mismatch: $($property.Name)"
        }
    }
}
foreach ($tool in 'ffmpeg.exe','ffprobe.exe') {
    $version = & "$resources/FFmpeg/$tool" -version
    if ($LASTEXITCODE) { throw "Cannot start bundled $tool." }
    Write-Output $version[0]
}
& "$ChecksDirectory/Core/CoreChecks.exe"
if ($LASTEXITCODE) { throw 'Core checks failed.' }
$desktop = Join-Path $env:TEMP ('OpenTypeless-DesktopChecks-' + [guid]::NewGuid().ToString('N'))
try {
    Copy-Item -LiteralPath "$ChecksDirectory/Desktop" -Destination $desktop -Recurse
    & "$desktop/OpenTypeless.DesktopChecks.exe" --hotkeys
    if ($LASTEXITCODE) { throw 'Shortcut hook regressions failed.' }
} finally {
    if (Test-Path -LiteralPath $desktop) {
        $item = Get-Item -LiteralPath $desktop
        if (!$item.LinkType -and $item.FullName -eq $desktop) { Remove-Item -LiteralPath $item.FullName -Recurse }
    }
}
$env:PATH = "$resources/FFmpeg;$env:PATH"
$env:OPENTYPELESS_TEST_MODELS = "$resources/Models"
$env:OPENTYPELESS_TEST_RUNTIME = "$resources/SpeechRuntime"
$env:OPENTYPELESS_TEST_MODEL_ID = 'qwen3-asr-1.7b'
$env:OPENTYPELESS_TEST_PROVIDER = 'DML'
$env:OPENTYPELESS_TEST_VULKAN = '1'
$env:OPENTYPELESS_TEST_PCM = Join-Path $env:TEMP ('OpenTypeless-Speech-' + [guid]::NewGuid().ToString('N') + '.f32')
$env:OPENTYPELESS_TEST_EXPECT_TEXT = $ExpectedText
& "$resources/FFmpeg/ffmpeg.exe" -hide_banner -nostdin -v error -i "$FixturesDirectory/spoken-fixture.mp4" -t 18 -ac 1 -ar 16000 -f f32le $env:OPENTYPELESS_TEST_PCM
if ($LASTEXITCODE) { throw 'Cannot decode the input for the dictation check.' }
$speech = Join-Path $ChecksDirectory 'Speech/SpeechChecks.exe'
& $speech --model-import $AdditionalModelsDirectory
if ($LASTEXITCODE) { throw 'Model import and cancellation checks failed.' }
& $speech "$FixturesDirectory/delayed.mp4" "$FixturesDirectory/spoken-fixture.mp4" --media-errors "$FixturesDirectory/invalid.mp4" "$FixturesDirectory/no-audio.mp4" 2.9
if ($LASTEXITCODE) { throw 'Bundled Qwen, alignment or cancellation checks failed.' }
& $speech "$FixturesDirectory/delayed.mp4" "$FixturesDirectory/spoken-fixture.mp4" --cpu
if ($LASTEXITCODE) { throw 'CPU inference failed.' }
$env:OPENTYPELESS_TEST_MODELS = $AdditionalModelsDirectory
foreach ($id in 'qwen3-asr-1.7b-q4-k','qwen3-asr-0.6b','fun-asr-nano','sensevoice-small','paraformer') {
    $env:OPENTYPELESS_TEST_MODEL_ID = $id
    Write-Output "Checking $id"
    & $speech "$FixturesDirectory/spoken-fixture.mp4" "$FixturesDirectory/spoken-fixture.mp4"
    if ($LASTEXITCODE) { throw "Real-audio checks failed for $id." }
}
Remove-Item -LiteralPath $env:OPENTYPELESS_TEST_PCM
$previousBundle = $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR
$bundleDirectory = Join-Path ([IO.Path]::GetTempPath()) ('OpenTypeless-Bundle-' + [guid]::NewGuid().ToString('N'))
try {
    $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = $bundleDirectory
    & $UiCheck -Executable $executable.FullName -EvidenceDirectory $EvidenceDirectory
    if (!$?) { throw 'Release UI checks failed.' }
    $subtitleOptions = @{}
    if ($ExpectedText) { $subtitleOptions.ExpectedText = $ExpectedText }
    & $SubtitleCheck -Executable $executable.FullName -MediaFile "$FixturesDirectory/spoken-fixture.mp4" -EvidenceDirectory $EvidenceDirectory @subtitleOptions
    if (!$?) { throw 'Subtitle UI export failed.' }
    $files = @(Get-ChildItem -LiteralPath $bundleDirectory -File -Recurse -Force)
    if (!($files | Where-Object Extension -eq '.xbf') -or !($files | Where-Object Name -eq 'OpenTypeless.pri')) {
        throw 'The executable did not extract its compiled XAML and resource index.'
    }
    $residue = @($files | Where-Object {
        $_.Extension -in '.pdb','.pubxml','.xaml' -or
        ($_.Extension -eq '.mui' -and $_.Directory.Name -notin 'en-US','zh-CN') -or
        $_.Name -match '(?i)Whisper|^Microsoft\.Windows\.(AI\.|Widgets\.|Search\.)'
    })
    if ($residue.Count) { throw "Unexpected bundled file: $($residue[0].Name)" }
    Write-Output "$($files.Count) embedded files checked, including compiled XAML and PRI."
} finally {
    $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = $previousBundle
    if (Test-Path -LiteralPath $bundleDirectory) {
        $item = Get-Item -LiteralPath $bundleDirectory
        if (!$item.LinkType -and $item.FullName -eq $bundleDirectory) { Remove-Item -LiteralPath $item.FullName -Recurse }
    }
}
Write-Output "Verified release at $Destination"
