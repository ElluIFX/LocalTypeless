#Requires -Version 7.0
[CmdletBinding()]
param(
    [string] $SourcePath,
    [Parameter(Mandatory)]
    [string] $OutputPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot

function Resolve-SourceRoot([string] $candidate) {
    if ($candidate -and (Test-Path -LiteralPath $candidate -PathType Container)) {
        return (Resolve-Path -LiteralPath $candidate).Path
    }
    $defaults = @(
        (Join-Path $repoRoot 'artifacts\LocalTypeless\Bin'),
        (Join-Path $repoRoot 'artifacts\LocalTypeless\NativeRuntime'),
        (Join-Path $repoRoot 'artifacts\LocalTypeless'),
        (Join-Path $repoRoot 'artifacts\LocalTypeless\Resources\SpeechRuntime'),
        'C:\GreenSoftware\CapsWriter-Offline'
    )
    foreach ($d in $defaults) {
        if ((Test-Path -LiteralPath (Join-Path $d 'onnxruntime.dll') -PathType Leaf) -and
            (Test-Path -LiteralPath (Join-Path $d 'llama.dll') -PathType Leaf) -and
            (Test-Path -LiteralPath (Join-Path $d 'sherpa-onnx-c-api.dll') -PathType Leaf)) {
            return (Resolve-Path -LiteralPath $d).Path
        }
        foreach ($pkgRoot in @('packages', 'internal')) {
            if ((Test-Path -LiteralPath (Join-Path $d "$pkgRoot\onnxruntime\capi\onnxruntime.dll") -PathType Leaf) -and
                (Test-Path -LiteralPath (Join-Path $d 'core\server\engines\llama\bin\llama.dll') -PathType Leaf) -and
                (Test-Path -LiteralPath (Join-Path $d "$pkgRoot\sherpa_onnx\lib\sherpa-onnx-c-api.dll") -PathType Leaf)) {
                return (Resolve-Path -LiteralPath $d).Path
            }
        }
    }
    throw "Could not locate native speech runtime DLLs. Pass -SourcePath pointing to an existing native runtime or CapsWriter SpeechRuntime directory."
}

$src = Resolve-SourceRoot $SourcePath
New-Item -ItemType Directory -Path $OutputPath -Force | Out-Null
$dest = (Resolve-Path -LiteralPath $OutputPath).Path

$flatLayout = Test-Path -LiteralPath (Join-Path $src 'llama.dll') -PathType Leaf
$pkgRoot = if (Test-Path -LiteralPath (Join-Path $src 'packages\onnxruntime\capi\onnxruntime.dll') -PathType Leaf) { 'packages' } else { 'internal' }

$ortDir = if ($flatLayout) { $src } else { Join-Path $src "$pkgRoot\onnxruntime\capi" }
$llamaDir = if ($flatLayout) { $src } else { Join-Path $src 'core\server\engines\llama\bin' }
$sherpaDir = if ($flatLayout) { $src } else { Join-Path $src "$pkgRoot\sherpa_onnx\lib" }

$copied = 0
function Copy-Pattern([string] $dir, [string[]] $patterns) {
    foreach ($pat in $patterns) {
        $files = @(Get-ChildItem -LiteralPath $dir -Filter $pat -File -ErrorAction SilentlyContinue)
        foreach ($f in $files) {
            $target = Join-Path $dest $f.Name
            if (-not ($f.FullName.Equals($target, [StringComparison]::OrdinalIgnoreCase))) {
                Copy-Item -LiteralPath $f.FullName -Destination $target -Force
            }
            $script:copied++
        }
    }
}

# 1. ONNX Runtime (DirectML-enabled build) + DirectML
Copy-Pattern $ortDir @('onnxruntime.dll', 'onnxruntime_providers_shared.dll', 'DirectML.dll')

# 2. llama.cpp + ggml (Vulkan + dynamic CPU backends + OpenMP)
Copy-Pattern $llamaDir @('llama.dll', 'ggml.dll', 'ggml-base.dll', 'ggml-vulkan.dll', 'ggml-cpu*.dll', 'libomp140.x86_64.dll')

# 3. sherpa-onnx C/C++ API (reuses the DirectML-enabled onnxruntime.dll above)
Copy-Pattern $sherpaDir @('sherpa-onnx-c-api.dll', 'sherpa-onnx-cxx-api.dll')

$required = @('onnxruntime.dll', 'DirectML.dll', 'llama.dll', 'ggml.dll', 'ggml-vulkan.dll', 'sherpa-onnx-c-api.dll')
foreach ($req in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $dest $req) -PathType Leaf)) {
        throw "Native runtime assembly missing required file: $req"
    }
}

$totalBytes = (Get-ChildItem -LiteralPath $dest -Filter '*.dll' -File | Where-Object {
    $_.Name -match '^(onnxruntime|DirectML|llama|ggml|libomp140|sherpa-onnx)'
} | Measure-Object -Property Length -Sum).Sum

Write-Host ("Assembled {0} native speech DLLs ({1:N2} MB) into {2}" -f $copied, ($totalBytes / 1MB), $dest)
