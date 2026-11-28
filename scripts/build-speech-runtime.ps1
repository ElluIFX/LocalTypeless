#Requires -Version 7.0
[CmdletBinding()]
param(
    [string]$CapsWriterPath = 'C:/GreenSoftware/CapsWriter-Offline',
    [string]$PythonArchive,
    [ValidateNotNullOrEmpty()][string]$OutputPath = (Join-Path $PSScriptRoot '../artifacts/speech-runtime')
)

$ErrorActionPreference = 'Stop'
$reference = (Resolve-Path -LiteralPath $CapsWriterPath).Path
$internal = Join-Path $reference 'internal'
$engines = Join-Path $reference 'core/server/engines'
$worker = Join-Path $PSScriptRoot '../src/SpeechWorker'
$output = [System.IO.Path]::GetFullPath($OutputPath)
$stage = "$output.stage-$([guid]::NewGuid().ToString('N'))"
$backup = "$stage.previous"
$pythonUrl = 'https://www.python.org/ftp/python/3.13.11/python-3.13.11-embed-amd64.zip'
$pythonHash = '1EC066FB61BA5E8C73E29E048CD07C26850F74585E3A116005135B31B8004890'

if (-not (Test-Path -LiteralPath (Join-Path $engines 'qwen_asr_gguf/asr_engine.py') -PathType Leaf)) {
    throw "CapsWriter-Offline 2.6 engine source was not found at $reference."
}
if ((Get-Item -LiteralPath (Join-Path $internal 'python313.dll')).VersionInfo.FileVersion -ne '3.13.11') {
    throw 'The CapsWriter-Offline runtime must use CPython 3.13.11 x64.'
}

if (-not $PythonArchive) {
    $cache = Join-Path $PSScriptRoot '../artifacts/speech-runtime-dependencies'
    New-Item -ItemType Directory -Force -Path $cache | Out-Null
    $PythonArchive = Join-Path $cache 'python-3.13.11-embed-amd64.zip'
    if (-not (Test-Path -LiteralPath $PythonArchive -PathType Leaf)) {
        Invoke-WebRequest -Uri $pythonUrl -OutFile $PythonArchive
    }
}
if ((Get-FileHash -LiteralPath $PythonArchive -Algorithm SHA256).Hash -ne $pythonHash) {
    throw "Unexpected SHA256 for the CPython archive: $PythonArchive"
}

try {
    Expand-Archive -LiteralPath $PythonArchive -DestinationPath $stage
    @('python313.zip', '.', 'packages') | Set-Content -LiteralPath (Join-Path $stage 'python313._pth') -Encoding ascii
    Remove-Item -LiteralPath (Join-Path $stage 'pythonw.exe')
    Copy-Item -LiteralPath (Join-Path $worker 'worker.py') -Destination $stage
    $packages = Join-Path $stage 'packages'
    $engineTarget = Join-Path $stage 'core/server/engines'
    $notices = Join-Path $stage 'licenses'
    New-Item -ItemType Directory -Path $packages, $engineTarget, $notices -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $worker 'core.py') -Destination (Join-Path $stage 'core/__init__.py')
    Copy-Item -LiteralPath (Join-Path $worker 'server.py') -Destination (Join-Path $stage 'core/server/__init__.py')
    Move-Item -LiteralPath (Join-Path $stage 'LICENSE.txt') -Destination (Join-Path $notices 'CPython.txt')
    Copy-Item -LiteralPath (Join-Path $reference 'LICENSE') -Destination (Join-Path $notices 'CapsWriter-Offline.txt')
    $licenseSource = Join-Path $worker 'licenses'
    if (Test-Path -LiteralPath $licenseSource -PathType Container) {
        Copy-Item -Path "$licenseSource/*" -Destination $notices
    }

    $pythonPackages = @(
        'gguf', 'numpy', 'numpy.libs', 'numpy-2.3.5.dist-info',
        'onnxruntime', 'sherpa_onnx', 'sentencepiece', 'pypinyin', 'rapidfuzz',
        'packaging', 'cffi', '_cffi_backend.cp313-win_amd64.pyd',
        '_soundfile_data', '_soundfile.pyc', 'soundfile.pyc', 'srt.pyc', 'rich', 'markdown_it', 'mdurl',
        'pygments', 'yaml'
    )
    foreach ($package in $pythonPackages) {
        Copy-Item -LiteralPath (Join-Path $internal $package) -Destination $packages -Recurse
    }
    Copy-Item -Path (Join-Path $internal 'msvcp140*.dll') -Destination $stage
    Copy-Item -Path (Join-Path $engines '__init__.py'), (Join-Path $engines 'base.py'), (Join-Path $engines 'language.py') -Destination $engineTarget
    foreach ($name in @('qwen_asr_gguf', 'force_aligner_gguf', 'fun_asr_gguf', 'sensevoice_onnx', 'paraformer_onnx', 'ct_transformer', 'llama')) {
        $source = Join-Path $engines $name
        $destination = Join-Path $engineTarget $name
        New-Item -ItemType Directory -Path $destination | Out-Null
        Get-ChildItem -LiteralPath $source -File -Filter '*.py' | Copy-Item -Destination $destination
        if (Test-Path -LiteralPath (Join-Path $source 'inference') -PathType Container) {
            Copy-Item -LiteralPath (Join-Path $source 'inference') -Destination $destination -Recurse
        }
    }
    $llamaBin = Join-Path $engineTarget 'llama/bin'
    New-Item -ItemType Directory -Path $llamaBin | Out-Null
    Get-ChildItem -LiteralPath (Join-Path $engines 'llama/bin') -File |
        Where-Object Name -Match '^(llama|ggml|ggml-base|ggml-cpu-.+|ggml-vulkan|libomp140\.x86_64)\.dll$' |
        Copy-Item -Destination $llamaBin

    $stagePrefix = "$(Resolve-Path -LiteralPath $stage)$([System.IO.Path]::DirectorySeparatorChar)"
    Get-ChildItem -LiteralPath $stage -Recurse -Directory -Filter '__pycache__' |
        Where-Object { (Resolve-Path -LiteralPath $_.FullName).Path.StartsWith($stagePrefix, [StringComparison]::OrdinalIgnoreCase) } |
        Remove-Item -Recurse -Force

    & (Join-Path $stage 'python.exe') -B -c 'import numpy, onnxruntime, sherpa_onnx, worker; print(onnxruntime.get_available_providers())'
    if ($LASTEXITCODE -ne 0) {
        throw "Portable speech runtime import check failed with exit code $LASTEXITCODE."
    }

    if (Test-Path -LiteralPath $output) {
        Move-Item -LiteralPath $output -Destination $backup
    }
    Move-Item -LiteralPath $stage -Destination $output
    Get-Item -LiteralPath $output
}
finally {
    if (-not (Test-Path -LiteralPath $output) -and (Test-Path -LiteralPath $backup)) {
        Move-Item -LiteralPath $backup -Destination $output
    }
    foreach ($temporary in $stage, $backup) {
        if ((Test-Path -LiteralPath $temporary) -and (Resolve-Path -LiteralPath $temporary).Path -eq $temporary) {
            Remove-Item -LiteralPath $temporary -Recurse -Force
        }
    }
}
