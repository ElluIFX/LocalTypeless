param([string] $Directory = $env:LOCALTYPELESS_PUBLISH_CRT)

$ErrorActionPreference = 'Stop'
if (!$Directory) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    $candidates = foreach ($installation in (& $vswhere -products '*' -property installationPath)) {
        Get-Item -Path "$installation/VC/Redist/MSVC/*/x64/Microsoft.VC*.CRT" -ErrorAction SilentlyContinue
    }
    $Directory = ($candidates | Sort-Object { [version]$_.Parent.Parent.Name } -Descending | Select-Object -First 1).FullName
}
if (!$Directory -or !(Test-Path -LiteralPath "$Directory/vcruntime140.dll")) {
    throw 'Specify CppRuntimeDirectory with the x64 MSVC redistributable CRT directory.'
}
(Get-ChildItem -LiteralPath $Directory -File -Filter '*.dll').FullName
