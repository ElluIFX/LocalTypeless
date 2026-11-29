#Requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateSet('x64')]
    [string] $Platform = 'x64',

    [string] $ExpectedTag,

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
$releaseDirectory = Join-Path $artifactsDirectory 'release'
$stagingDirectory = Join-Path $artifactsDirectory 'release-staging'
$bundleExecutable = Join-Path $artifactsDirectory '.build/bundle/OpenTypeless.exe'

if (Test-Path -LiteralPath $releaseDirectory) {
    Remove-Item -LiteralPath $releaseDirectory -Recurse -Force
}
if (Test-Path -LiteralPath $stagingDirectory) {
    Remove-Item -LiteralPath $stagingDirectory -Recurse -Force
}
$null = New-Item -ItemType Directory -Path $releaseDirectory -Force
$null = New-Item -ItemType Directory -Path $stagingDirectory -Force

Write-Host "Publishing OpenTypeless $version ($Platform, binary only)..."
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

$packageName = "OpenTypeless-$version-win-$Platform"
$packageRoot = Join-Path $stagingDirectory $packageName
$null = New-Item -ItemType Directory -Path $packageRoot -Force
Copy-Item -LiteralPath $bundleExecutable -Destination (Join-Path $packageRoot 'OpenTypeless.exe') -Force
$licensePath = Join-Path $repository 'LICENSE'
if (Test-Path -LiteralPath $licensePath -PathType Leaf) {
    Copy-Item -LiteralPath $licensePath -Destination (Join-Path $packageRoot 'LICENSE') -Force
}

$archivePath = Join-Path $releaseDirectory "$packageName.zip"
Compress-Archive -Path (Join-Path $packageRoot '*') -DestinationPath $archivePath -CompressionLevel Optimal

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
    Write-Host "  $($_.FullName)"
}
