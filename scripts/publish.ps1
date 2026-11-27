[CmdletBinding()]
param(
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '../artifacts/OpenTypeless'),
    [string] $ModelPath = (Join-Path $env:LOCALAPPDATA 'OpenTypeless/Models/ggml-small-q5_1.bin'),
    [string] $FFmpegPath = (Get-Command ffmpeg.exe -ErrorAction SilentlyContinue).Source,
    [string] $CppRuntimeDirectory
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot
$output = [IO.Path]::GetFullPath($OutputDirectory)
$project = Join-Path $projectRoot 'src/App/OpenTypeless.csproj'
if (!$CppRuntimeDirectory) {
    $locator = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    if (Test-Path -LiteralPath $locator) {
        $installations = & $locator -products '*' -property installationPath
        $candidates = foreach ($installation in $installations) {
            Get-Item -Path (Join-Path $installation 'VC/Redist/MSVC/*/x64/Microsoft.VC*.CRT') -ErrorAction SilentlyContinue
        }
        $CppRuntimeDirectory = ($candidates | Sort-Object { [version]$_.Parent.Parent.Name } -Descending | Select-Object -First 1).FullName
    }
}
if (!$CppRuntimeDirectory -or !(Test-Path -LiteralPath (Join-Path $CppRuntimeDirectory 'vcruntime140.dll'))) {
    throw 'Specify -CppRuntimeDirectory with the x64 MSVC redistributable CRT directory.'
}
$openMp = Get-ChildItem -Path (Join-Path (Split-Path $CppRuntimeDirectory) 'Microsoft.VC*.OpenMP/vcomp140.dll') |
    Select-Object -First 1
if (!$openMp) { throw 'The matching x64 MSVC OpenMP redistributable is required for local speech recognition.' }
if (!$FFmpegPath -or !(Test-Path -LiteralPath $FFmpegPath -PathType Leaf)) {
    throw 'Specify -FFmpegPath with the path to ffmpeg.exe.'
}
$probe = Join-Path (Split-Path $FFmpegPath) 'ffprobe.exe'
if (!(Test-Path -LiteralPath $probe -PathType Leaf)) {
    throw 'Place ffprobe.exe beside ffmpeg.exe.'
}
dotnet publish $project -c Release -p:Platform=x64 -r win-x64 --self-contained -o $output
if ($LASTEXITCODE -ne 0) { throw 'Publishing OpenTypeless failed.' }
Get-ChildItem -LiteralPath $CppRuntimeDirectory -Filter '*.dll' | Copy-Item -Destination $output -Force
Copy-Item -LiteralPath $openMp.FullName -Destination $output -Force

$toolsDirectory = New-Item -Path (Join-Path $output 'FFmpeg') -ItemType Directory -Force
Copy-Item -LiteralPath $FFmpegPath, $probe -Destination $toolsDirectory.FullName -Force
$notices = New-Item -Path (Join-Path $output 'Licenses') -ItemType Directory -Force
Get-ChildItem -LiteralPath (Join-Path $projectRoot 'licenses') -File | Copy-Item -Destination $notices.FullName -Force
$dotnetDirectory = Split-Path (Get-Command dotnet.exe).Source
foreach ($name in 'LICENSE.txt', 'ThirdPartyNotices.txt') {
    Copy-Item -LiteralPath (Join-Path $dotnetDirectory $name) -Destination (Join-Path $notices.FullName "DotNet-$name") -Force
}
$assets = Get-Content -Raw -LiteralPath (Join-Path $projectRoot 'src/App/obj/project.assets.json') | ConvertFrom-Json
foreach ($packageName in 'Whisper.net', 'Microsoft.WindowsAppSDK') {
    $package = $assets.libraries.PSObject.Properties | Where-Object Name -like "$packageName/*" | Select-Object -First 1
    $folder = $assets.packageFolders.PSObject.Properties.Name |
        ForEach-Object { Join-Path $_ $package.Value.path } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    Get-ChildItem -LiteralPath $folder -File | Where-Object { $_.BaseName -in 'LICENSE','NOTICE' } |
        ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $notices.FullName "$packageName-$($_.BaseName).txt") -Force }
}
& $FFmpegPath -version | Set-Content -LiteralPath (Join-Path $notices.FullName 'FFmpeg-build.txt') -Encoding utf8
if (Test-Path -LiteralPath $ModelPath -PathType Leaf) {
    $modelsDirectory = New-Item -Path (Join-Path $output 'Models') -ItemType Directory -Force
    Copy-Item -LiteralPath $ModelPath -Destination (Join-Path $modelsDirectory.FullName 'ggml-small-q5_1.bin') -Force
}
Write-Output (Join-Path $output 'OpenTypeless.exe')
