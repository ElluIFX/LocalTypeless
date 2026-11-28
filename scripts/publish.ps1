[CmdletBinding()]
param(
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '../artifacts/OpenTypeless'),
    [string] $ModelsDirectory,
    [string] $CapsWriterPath,
    [string] $FFmpegPath,
    [string] $CppRuntimeDirectory
)

$ErrorActionPreference = 'Stop'
$properties = foreach ($key in 'ModelsDirectory','CapsWriterPath','FFmpegPath','CppRuntimeDirectory') {
    if ($PSBoundParameters[$key]) {
        $path = (Resolve-Path -LiteralPath $PSBoundParameters[$key]).Path
        "-p:${key}=$path"
    }
}
dotnet publish "$PSScriptRoot/../src/App/OpenTypeless.csproj" -c Release -p:Platform=x64 -r win-x64 `
    -p:PublishProfile=win-x64 @properties -o $OutputDirectory
if ($LASTEXITCODE) { throw 'Publishing OpenTypeless failed.' }
