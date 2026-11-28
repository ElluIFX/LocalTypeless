[CmdletBinding()]
param([string] $Key = '*')

$directory = Join-Path $PSScriptRoot '../src/Core/Resources'
foreach ($english in Get-ChildItem -LiteralPath $directory -Filter '*.resx' | Where-Object BaseName -NotLike '*.zh-CN') {
    $source = ([xml](Get-Content -Raw -LiteralPath $english.FullName)).root.data
    $translation = Join-Path $directory ($english.BaseName + '.zh-CN.resx')
    $chinese = ([xml](Get-Content -Raw -LiteralPath $translation)).root.data
    $englishStrings = @{}
    $chineseStrings = @{}
    foreach ($entry in $source) { $englishStrings[$entry.name] = $entry.value }
    foreach ($entry in $chinese) { $chineseStrings[$entry.name] = $entry.value }
    foreach ($name in (@($englishStrings.Keys) + @($chineseStrings.Keys) | Sort-Object -Unique)) {
        $resourceKey = $english.BaseName + '.' + $name
        if ($resourceKey -like $Key) {
            [pscustomobject]@{ Key = $resourceKey; English = $englishStrings[$name]; Chinese = $chineseStrings[$name] }
        }
    }
}
