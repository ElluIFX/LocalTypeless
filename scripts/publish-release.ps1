#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^v20[0-9]{2}\.[0-9]{2}\.[0-9]{2}(?:\.[0-9]+)?$')]
    [string] $Tag,

    [Parameter(Mandatory)]
    [string] $Repository,

    [Parameter(Mandatory)]
    [string] $AssetsDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Invoke-GitHubCli {
    & gh @args
    if ($LASTEXITCODE -ne 0) { throw "GitHub CLI failed with exit code $LASTEXITCODE." }
}

function Get-TaggedRelease {
    $filter = '.[] | select(.tag_name == "{0}")' -f $Tag
    $taggedReleases = @(Invoke-GitHubCli api "repos/$Repository/releases?per_page=100" --paginate --jq $filter | ConvertFrom-Json)
    if ($taggedReleases.Count -gt 1) { throw "Found more than one release for $Tag." }
    $taggedReleases | Select-Object -First 1
}

function Assert-ReleaseMetadata($Release) {
    if (!$Release -or $Release.tag_name -cne $Tag -or $Release.name -cne $title -or $Release.prerelease) {
        throw "Unexpected GitHub Release metadata for $Tag."
    }
    if (($Release.body -replace '\r\n', "`n").Trim() -cne $notes) {
        throw "The release notes for $Tag differ from the tagged source."
    }
}

function Get-MissingReleaseAssets($Release) {
    foreach ($remote in $Release.assets) {
        if ($assets.Keys -cnotcontains $remote.name) { throw "Unexpected release asset: $($remote.name)." }
        $expected = $assets[$remote.name]
        if ($remote.state -ne 'uploaded' -or $remote.size -ne $expected.File.Length -or
            $remote.digest -ne "sha256:$($expected.Hash)") {
            throw "Remote asset failed length or SHA-256 verification: $($remote.name)."
        }
    }

    $uploaded = @($Release.assets | ForEach-Object name)
    foreach ($expected in $assets.Values) {
        if ($uploaded -cnotcontains $expected.File.Name) { $expected.File.FullName }
    }
}

$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath
$version = $Tag.Substring(1)
$props = [xml] (Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)
if ($props.Project.PropertyGroup.Version -cne $version) { throw "The project version does not match $Tag." }

$tagRef = "refs/tags/$Tag"
$tagType = & git -C $root cat-file -t $tagRef
if ($LASTEXITCODE -ne 0 -or $tagType -ne 'tag') { throw "Release requires an annotated tag: $Tag." }
$tagObject = & git -C $root rev-parse --verify $tagRef
if ($LASTEXITCODE -ne 0) { throw "Could not read annotated tag $Tag." }
$tagCommit = & git -C $root rev-parse --verify "$tagRef^{commit}"
if ($LASTEXITCODE -ne 0) { throw "Could not resolve $Tag to a commit." }
$head = & git -C $root rev-parse --verify HEAD
if ($LASTEXITCODE -ne 0 -or $tagCommit -ne $head) { throw "The checkout does not match $Tag." }
& git -C $root merge-base --is-ancestor $head refs/remotes/origin/main
if ($LASTEXITCODE -ne 0) { throw "The release commit for $Tag is not on main." }

$remoteTag = Invoke-GitHubCli api "repos/$Repository/git/ref/tags/$Tag" | ConvertFrom-Json
if ($remoteTag.object.type -ne 'tag' -or $remoteTag.object.sha -ne $tagObject) {
    throw "The remote tag for $Tag differs from the checkout."
}

$title = "LocalTypeless $version"
$notesPath = Join-Path $root ".github/release-notes/$Tag.md"
$notes = ((Get-Content -LiteralPath $notesPath -Raw) -replace '\r\n', "`n").Trim()
if (!$notes) { throw "Release notes are empty for $Tag." }

$archiveName = "LocalTypeless-$version-win-x64.zip"
$checksumName = 'SHA256SUMS.txt'
$assets = [ordered] @{}
foreach ($name in $archiveName, $checksumName) {
    $file = Get-Item -LiteralPath (Join-Path $AssetsDirectory $name)
    if ($file.PSIsContainer) { throw "Expected a release asset file: $name." }
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $assets[$name] = @{ File = $file; Hash = $hash }
}
$checksum = (Get-Content -LiteralPath $assets[$checksumName].File.FullName -Raw).Trim()
if ($checksum -cne "$($assets[$archiveName].Hash)  $archiveName") { throw 'Release ZIP SHA-256 mismatch.' }

$release = Get-TaggedRelease
if (!$release) {
    Invoke-GitHubCli release create $Tag --repo $Repository --verify-tag --draft --title $title --notes-file $notesPath
    $release = Get-TaggedRelease
}
Assert-ReleaseMetadata $release
if (!$release.draft) {
    Write-Host "Release already published: $($release.html_url)"
    return
}

$missing = @(Get-MissingReleaseAssets $release)
if ($missing.Count -gt 0) { Invoke-GitHubCli release upload $Tag @missing --repo $Repository }

$releaseApi = "repos/$Repository/releases/$($release.id)"
$draft = Invoke-GitHubCli api $releaseApi | ConvertFrom-Json
Assert-ReleaseMetadata $draft
if (!$draft.draft -or @(Get-MissingReleaseAssets $draft).Count -ne 0) {
    throw "Expected a draft with both verified release assets for $Tag."
}
Write-Host 'The ZIP and SHA256SUMS.txt match the uploaded asset digests.'
Invoke-GitHubCli release edit $Tag --repo $Repository --draft=false --latest

$published = Invoke-GitHubCli api "repos/$Repository/releases/latest" | ConvertFrom-Json
Assert-ReleaseMetadata $published
if ($published.draft -or @(Get-MissingReleaseAssets $published).Count -ne 0) {
    throw "Could not verify the published release assets for $Tag."
}
Write-Host "Published and verified: $($published.html_url)"
