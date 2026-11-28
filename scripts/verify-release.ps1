[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Archive,
    [Parameter(Mandatory)] [string] $Destination,
    [Parameter(Mandatory)] [string] $ChecksDirectory,
    [Parameter(Mandatory)] [string] $FixturesDirectory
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
$env:PATH = "$resources/FFmpeg;$env:PATH"
$env:OPENTYPELESS_TEST_MODELS = "$resources/Models"
$env:OPENTYPELESS_TEST_RUNTIME = "$resources/SpeechRuntime"
$env:OPENTYPELESS_TEST_MODEL_ID = 'qwen3-asr-1.7b'
$env:OPENTYPELESS_TEST_PROVIDER = 'DML'
$env:OPENTYPELESS_TEST_VULKAN = '1'
$speech = Join-Path $ChecksDirectory 'Speech/SpeechChecks.exe'
& $speech "$FixturesDirectory/delayed.mp4" "$FixturesDirectory/spoken-fixture.mp4" --media-errors "$FixturesDirectory/invalid.mp4" "$FixturesDirectory/no-audio.mp4" 2.9
if ($LASTEXITCODE) { throw 'Bundled Qwen, alignment or cancellation checks failed.' }
Write-Output "Verified release at $Destination"
