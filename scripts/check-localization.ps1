[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$directory = Join-Path $PSScriptRoot '../src/Core/Resources'
function Get-Strings([string] $file) {
    $table = @{}
    foreach ($entry in ([xml](Get-Content -Raw -LiteralPath $file)).root.data) {
        if ($table.ContainsKey($entry.name) -or [string]::IsNullOrEmpty($entry.value)) {
            throw "Duplicate or empty string in $file ($($entry.name))."
        }
        $table.Add($entry.name, $entry.value)
    }
    return $table
}
foreach ($english in Get-ChildItem -LiteralPath $directory -Filter '*.resx' | Where-Object BaseName -NotLike '*.zh-CN') {
    $source = Get-Strings $english.FullName
    $chinese = Get-Strings (Join-Path $directory ($english.BaseName + '.zh-CN.resx'))
    if (Compare-Object @($source.Keys) @($chinese.Keys)) { throw "Translation keys differ for $($english.Name)." }
    foreach ($key in $source.Keys) {
        $parameters = foreach ($value in $source[$key], $chinese[$key]) {
            $matches = [regex]::Matches($value, '(?<!\{)\{(\d+)(?=[,:}])')
            ($matches | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique) -join ','
        }
        if ($parameters[0] -ne $parameters[1]) { throw "Translation parameters differ for $($english.BaseName).$key." }
    }
}
