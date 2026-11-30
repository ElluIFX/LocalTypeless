﻿#Requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateSet('python', 'native')]
    [string] $Backend = 'python',

    [string] $RuntimeDir = 'C:\Code\git\LocalTypeless\artifacts\baseline-python-v2026.11.30.1\Resources\SpeechRuntime',

    [string] $NativeDll = 'C:\Code\git\LocalTypeless\artifacts\.build\bin\LocalTypeless\release_win-x64\LocalTypeless.dll',

    [string] $ModelsDir = 'C:\Code\git\LocalTypeless\artifacts\LocalTypeless\Resources\Models',

    [string] $OutputJson = 'C:\Code\git\LocalTypeless\artifacts\benchmark\baseline_python_results.json',

    [string[]] $Engines = @('paraformer', 'qwen_asr', 'sensevoice', 'fun_asr_nano'),

    [switch] $ForceCpu
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$Engines = @($Engines | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })

$benchDir = 'C:\Code\git\LocalTypeless\artifacts\benchmark'
New-Item -ItemType Directory -Path $benchDir -Force | Out-Null

$shortWav = Join-Path $benchDir 'short_zh_en.wav'
$mediumWav = Join-Path $benchDir 'medium_subtitle.wav'

function Read-WavFloat32([string]$path) {
    $bytes = [System.IO.File]::ReadAllBytes($path)
    $offset = 12
    while ($offset + 8 -le $bytes.Length) {
        $chunkId = [System.Text.Encoding]::ASCII.GetString($bytes, $offset, 4)
        $chunkSize = [BitConverter]::ToInt32($bytes, $offset + 4)
        $offset += 8
        if ($chunkId -eq 'data') {
            $sampleCount = [int]($chunkSize / 2)
            $floats = New-Object float[] $sampleCount
            for ($i = 0; $i -lt $sampleCount; $i++) {
                $s = [BitConverter]::ToInt16($bytes, $offset + $i * 2)
                $floats[$i] = $s / 32768.0
            }
            return $floats
        }
        $offset += $chunkSize
    }
    throw "WAV data chunk not found in $path"
}

function FloatArrayToBase64([float[]]$samples) {
    $raw = New-Object byte[] ($samples.Length * 4)
    [Buffer]::BlockCopy($samples, 0, $raw, 0, $raw.Length)
    return [Convert]::ToBase64String($raw)
}

$shortSamples = Read-WavFloat32 $shortWav
$mediumSamples = Read-WavFloat32 $mediumWav
$shortDur = [Math]::Round($shortSamples.Length / 16000.0, 2)
$mediumDur = [Math]::Round($mediumSamples.Length / 16000.0, 2)
Write-Host "Audio ready: short=${shortDur}s ($($shortSamples.Length) samples), medium=${mediumDur}s ($($mediumSamples.Length) samples)"

$shortB64 = FloatArrayToBase64 $shortSamples
$mediumB64 = FloatArrayToBase64 $mediumSamples

$engineSpecs = @{
    paraformer = @{
        engine = 'paraformer'
        onnxProvider = 'CPU'
        useGpu = $false
        language = 'auto'
        options = @{
            paraformerThreads = 4
            punctuationModelDirectory = (Join-Path $ModelsDir 'Punct-CT-Transformer\sherpa-onnx-punct-ct-transformer-zh-en-vocab272727-2024-04-12')
        }
    }
    qwen_asr = @{
        engine = 'qwen_asr'
        onnxProvider = 'DirectML'
        useGpu = $true
        language = 'auto'
        options = @{
            nCtx = 2048
            chunkSize = 80
            dmlPadTo = 30
            temperature = 0.0
            alignerModelDirectory = (Join-Path $ModelsDir 'Qwen3-ForcedAligner\Qwen3-ForcedAligner-0.6B')
            alignerOnnxProvider = 'DirectML'
            alignerUseGpu = $true
            alignerNCtx = 2048
            alignerDmlPadTo = 30
            alignerIdleSeconds = 10
        }
    }
    sensevoice = @{
        engine = 'sensevoice'
        onnxProvider = 'DirectML'
        useGpu = $false
        language = 'auto'
        options = @{
            inverseTextNormalization = $true
            senseCandidates = 20
        }
    }
    fun_asr_nano = @{
        engine = 'fun_asr_nano'
        onnxProvider = 'DirectML'
        useGpu = $true
        language = 'auto'
        options = @{
            enableCtc = $true
            nPredict = 512
            dmlPadTo = 30
        }
    }
}

$results = [ordered]@{
    backend = $Backend
    timestampUtc = (Get-Date).ToUniversalTime().ToString('o')
    shortDurationSec = $shortDur
    mediumDurationSec = $mediumDur
    engines = [ordered]@{}
}

$pythonExe = Join-Path $RuntimeDir 'python.exe'
$workerPy = Join-Path $RuntimeDir 'worker.py'

foreach ($eng in $Engines) {
    Write-Host "`n=== Benchmarking [$Backend] $eng$(if ($ForceCpu) { ' (CPU)' }) ==="
    $cfg = $engineSpecs[$eng]
    if ($ForceCpu) {
        $cfg = $cfg.Clone()
        $cfg.onnxProvider = 'CPU'
        $cfg.useGpu = $false
        if ($cfg.options) {
            $opts = $cfg.options.Clone()
            if ($opts.ContainsKey('alignerOnnxProvider')) { $opts.alignerOnnxProvider = 'CPU' }
            if ($opts.ContainsKey('alignerUseGpu')) { $opts.alignerUseGpu = $false }
            $cfg.options = $opts
        }
    }

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    if ($Backend -eq 'python') {
        $psi.FileName = $pythonExe
        $psi.WorkingDirectory = $RuntimeDir
        $psi.StandardInputEncoding = [System.Text.UTF8Encoding]::new($false)
        $psi.StandardOutputEncoding = [System.Text.UTF8Encoding]::new($false)
        $psi.ArgumentList.Add('-u')
        $psi.ArgumentList.Add($workerPy)
    } else {
        if ($NativeDll.EndsWith('.exe', [System.StringComparison]::OrdinalIgnoreCase)) {
            $psi.FileName = $NativeDll
            $psi.WorkingDirectory = (Split-Path -Parent $NativeDll)
            $psi.ArgumentList.Add('--speech-worker')
            if ($RuntimeDir -and $RuntimeDir -ne (Split-Path -Parent $NativeDll)) {
                $psi.ArgumentList.Add('--runtime-dir')
                $psi.ArgumentList.Add($RuntimeDir)
            }
        } else {
            $psi.FileName = 'dotnet.exe'
            $psi.WorkingDirectory = (Split-Path -Parent $NativeDll)
            $psi.ArgumentList.Add($NativeDll)
            $psi.ArgumentList.Add('--speech-worker')
            $psi.ArgumentList.Add('--runtime-dir')
            $psi.ArgumentList.Add($RuntimeDir)
        }
    }
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true

    $swSpawn = [System.Diagnostics.Stopwatch]::StartNew()
    $proc = [System.Diagnostics.Process]::Start($psi)
    $errTask = $proc.StandardError.ReadToEndAsync()

    function Invoke-Worker([string]$operation, [string]$task, [float[]]$samples, [string]$audioB64, [string[]]$hotwords) {
        if ($Backend -eq 'python') {
            $req = [ordered]@{
                operation = $operation
                engine = $cfg.engine
                modelRoot = $ModelsDir
                onnxProvider = $cfg.onnxProvider
                useGpu = $cfg.useGpu
                language = $cfg.language
                hotwords = $hotwords
                task = $task
                audio = $audioB64
                options = $cfg.options
            }
            $json = $req | ConvertTo-Json -Compress -Depth 6
            $proc.StandardInput.WriteLine($json)
            $proc.StandardInput.Flush()
            $line = $proc.StandardOutput.ReadLine()
            if (-not $line) {
                $err = $errTask.GetAwaiter().GetResult()
                throw "Worker exited unexpectedly for ${eng} (${operation}): $err"
            }
            $reply = $line | ConvertFrom-Json
        } else {
            $req = [ordered]@{
                operation = $operation
                engine = $cfg.engine
                modelRoot = $ModelsDir
                onnxProvider = $cfg.onnxProvider
                useGpu = $cfg.useGpu
                language = $cfg.language
                hotwords = $hotwords
                task = $task
                options = $cfg.options
            }
            $headerBytes = [System.Text.Encoding]::UTF8.GetBytes(($req | ConvertTo-Json -Compress -Depth 6))
            $inStream = $proc.StandardInput.BaseStream
            $inStream.Write([BitConverter]::GetBytes([int]$headerBytes.Length), 0, 4)
            $inStream.Write($headerBytes, 0, $headerBytes.Length)
            $sampleCount = if ($samples) { $samples.Length } else { 0 }
            $inStream.Write([BitConverter]::GetBytes([int]$sampleCount), 0, 4)
            if ($sampleCount -gt 0) {
                $pcmBytes = New-Object byte[] ($sampleCount * 4)
                [Buffer]::BlockCopy($samples, 0, $pcmBytes, 0, $pcmBytes.Length)
                $inStream.Write($pcmBytes, 0, $pcmBytes.Length)
            }
            $inStream.Flush()

            $outStream = $proc.StandardOutput.BaseStream
            $lenBuf = New-Object byte[] 4
            $read = 0
            while ($read -lt 4) {
                $n = $outStream.Read($lenBuf, $read, 4 - $read)
                if ($n -eq 0) {
                    $err = $errTask.GetAwaiter().GetResult()
                    throw "Native worker exited unexpectedly for ${eng} (${operation}): $err"
                }
                $read += $n
            }
            $respLen = [BitConverter]::ToInt32($lenBuf, 0)
            if ($respLen -lt 0 -or $respLen -gt 16777216) {
                $ascii = [System.Text.Encoding]::ASCII.GetString($lenBuf)
                throw "Invalid native response length $respLen (bytes='$ascii' / $([BitConverter]::ToString($lenBuf)))"
            }
            $respBuf = New-Object byte[] $respLen
            $read = 0
            while ($read -lt $respLen) {
                $n = $outStream.Read($respBuf, $read, $respLen - $read)
                if ($n -eq 0) { throw "Native worker truncated response." }
                $read += $n
            }
            $reply = [System.Text.Encoding]::UTF8.GetString($respBuf) | ConvertFrom-Json
        }

        if ($reply.PSObject.Properties['error'] -and $reply.error) {
            try { $proc.Kill() } catch {}
            $errOut = try { $errTask.GetAwaiter().GetResult() } catch { '' }
            throw "Worker error for ${eng} (${operation}): $($reply.error)`nSTDERR: $errOut"
        }
        return $reply
    }

    # Prepare (cold start + model load)
    $prepReply = Invoke-Worker 'prepare' 'dictation' $null $null @()
    $swSpawn.Stop()
    $loadMs = $swSpawn.ElapsedMilliseconds
    Write-Host "  Load+Init: ${loadMs} ms | Backend: $($prepReply.backend)"
    if ($prepReply.PSObject.Properties['trace'] -and $prepReply.trace) {
        $t = $prepReply.trace
        Write-Host "    PrepTrace: req=$($t.requestedBackend) act=$($t.actualBackend) fallback=$($t.fallbackOccurred) reason=$($t.fallbackReason) enc=$($t.encodeMs)ms dec=$($t.decodeMs)ms"
    }

    # Short dictation (warm)
    $swShort = [System.Diagnostics.Stopwatch]::StartNew()
    $shortReply = Invoke-Worker 'recognize' 'dictation' $shortSamples $shortB64 @('LocalTypeless', 'DirectML', 'Vulkan')
    $swShort.Stop()
    $shortMs = $swShort.ElapsedMilliseconds
    $shortText = ($shortReply.segments | ForEach-Object { $_.text }) -join ' '
    $shortRtf = [Math]::Round(($shortMs / 1000.0) / $shortDur, 4)
    Write-Host "  Short dictation: ${shortMs} ms (RTF=$shortRtf) | Text: $shortText"
    if ($shortReply.PSObject.Properties['trace'] -and $shortReply.trace) {
        $t = $shortReply.trace
        Write-Host "    ShortTrace: req=$($t.requestedBackend) act=$($t.actualBackend) fallback=$($t.fallbackOccurred) reason=$($t.fallbackReason) enc=$($t.encodeMs)ms dec=$($t.decodeMs)ms"
    }

    # Medium subtitle (file task with timestamps / ForcedAligner)
    $swMed = [System.Diagnostics.Stopwatch]::StartNew()
    $medReply = Invoke-Worker 'recognize' 'file' $mediumSamples $mediumB64 @('LocalTypeless')
    $swMed.Stop()
    $medMs = $swMed.ElapsedMilliseconds
    $medText = ($medReply.segments | ForEach-Object { $_.text }) -join ' '
    $medRtf = [Math]::Round(($medMs / 1000.0) / $mediumDur, 4)
    $tokenCount = ($medReply.segments | ForEach-Object { if ($_.tokens) { $_.tokens.Count } else { 0 } } | Measure-Object -Sum).Sum
    Write-Host "  Medium subtitle: ${medMs} ms (RTF=$medRtf, tokens=$tokenCount) | Text: $medText"
    if ($medReply.PSObject.Properties['trace'] -and $medReply.trace) {
        $t = $medReply.trace
        Write-Host "    MedTrace: req=$($t.requestedBackend) act=$($t.actualBackend) fallback=$($t.fallbackOccurred) reason=$($t.fallbackReason) enc=$($t.encodeMs)ms dec=$($t.decodeMs)ms align=$($t.alignMs)ms alignAct=$($t.alignerActualBackend) alignReason=$($t.alignerFallbackReason)"
    }

    $proc.Refresh()
    $peakWsMb = [Math]::Round($proc.PeakWorkingSet64 / 1MB, 1)
    $privMb = [Math]::Round($proc.PrivateMemorySize64 / 1MB, 1)
    Write-Host "  Memory: PeakWS=${peakWsMb} MB, Private=${privMb} MB"

    try { $proc.StandardInput.Close() } catch {}
    if (-not $proc.WaitForExit(3000)) { $proc.Kill($true) }
    $proc.Dispose()

    $results.engines[$eng] = [ordered]@{
        backend = $prepReply.backend
        loadAndInitMs = $loadMs
        shortDictationMs = $shortMs
        shortRtf = $shortRtf
        shortText = $shortText
        mediumSubtitleMs = $medMs
        mediumRtf = $medRtf
        mediumTokenCount = $tokenCount
        mediumText = $medText
        peakWorkingSetMb = $peakWsMb
        privateMemoryMb = $privMb
    }
}

$results | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $OutputJson -Encoding utf8NoBOM
Write-Host "`nSaved benchmark results to $OutputJson"
