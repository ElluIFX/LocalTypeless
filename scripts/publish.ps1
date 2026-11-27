[CmdletBinding()]
param(
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '../artifacts/OpenTypeless'),
    [string] $ModelPath = (Join-Path $env:LOCALAPPDATA 'OpenTypeless/Models/ggml-small-q5_1.bin'),
    [string] $FFmpegPath = (Get-Command ffmpeg.exe -ErrorAction SilentlyContinue).Source
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot
$output = [IO.Path]::GetFullPath($OutputDirectory)
$project = Join-Path $projectRoot 'src/App/OpenTypeless.csproj'
if (!$FFmpegPath -or !(Test-Path -LiteralPath $FFmpegPath -PathType Leaf)) {
    throw 'Specify -FFmpegPath with the path to ffmpeg.exe.'
}
$probe = Join-Path (Split-Path $FFmpegPath) 'ffprobe.exe'
if (!(Test-Path -LiteralPath $probe -PathType Leaf)) {
    throw 'Place ffprobe.exe beside ffmpeg.exe.'
}
dotnet publish $project -c Release -p:Platform=x64 -r win-x64 --self-contained -o $output
if ($LASTEXITCODE -ne 0) { throw 'Publishing OpenTypeless failed.' }

$toolsDirectory = New-Item -Path (Join-Path $output 'FFmpeg') -ItemType Directory -Force
Copy-Item -LiteralPath $FFmpegPath, $probe -Destination $toolsDirectory.FullName -Force
if (Test-Path -LiteralPath $ModelPath -PathType Leaf) {
    $modelsDirectory = New-Item -Path (Join-Path $output 'Models') -ItemType Directory -Force
    Copy-Item -LiteralPath $ModelPath -Destination (Join-Path $modelsDirectory.FullName 'ggml-small-q5_1.bin') -Force
}
Write-Output (Join-Path $output 'OpenTypeless.exe')
