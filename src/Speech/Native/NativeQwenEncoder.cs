using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace LocalTypeless.Speech.Native;

internal sealed class NativeQwenEncoder : IDisposable
{
    private readonly InferenceSession _feSession;
    private readonly InferenceSession _beSession;
    private readonly WhisperMelExtractor _mel = new();
    private readonly bool _useFloat16;
    private readonly bool _feVariantMel;
    private readonly bool _beVariantFeatIn;
    private readonly int _hTargetLen;

    public bool ActiveDirectMl { get; }
    public string RequestedProviderLabel { get; }
    public string ProviderLabel => ActiveDirectMl ? "DirectML" : "CPU";
    public string? FallbackReason { get; }

    public NativeQwenEncoder(string frontendPath, string backendPath, string onnxProvider, int dmlPadTo = 30)
    {
        NativeRuntimeLoader.Initialize();

        var wantDml = onnxProvider.Equals("DirectML", StringComparison.OrdinalIgnoreCase)
            || onnxProvider.Equals("DML", StringComparison.OrdinalIgnoreCase);
        RequestedProviderLabel = wantDml ? "DirectML" : "CPU";

        (_feSession, _beSession, ActiveDirectMl, FallbackReason) = CreateSessions(frontendPath, backendPath, wantDml);
        _hTargetLen = Math.Max(0, dmlPadTo) * 13;

        var feInput = _feSession.InputMetadata.First();
        _useFloat16 = feInput.Value.ElementDataType == TensorElementType.Float16;
        _feVariantMel = feInput.Key == "mel" && feInput.Value.Dimensions.Length > 0 && feInput.Value.Dimensions[^1] == 128;

        _beVariantFeatIn = _beSession.InputMetadata.Count == 1 && _beSession.InputMetadata.ContainsKey("feat_in");

        // Warmup so DirectML shaders compile once at load time
        var warmupSec = ActiveDirectMl && dmlPadTo > 0 ? dmlPadTo : 2;
        var dummy = new float[16000 * warmupSec];
        _ = Encode(dummy);
    }

    private static (InferenceSession Fe, InferenceSession Be, bool IsDml, string? FallbackReason) CreateSessions(
        string frontendPath, string backendPath, bool wantDml)
    {
        string? fallbackReason = null;
        if (wantDml)
        {
            try
            {
                using var opts = BuildSessionOptions(useDml: true);
                var fe = new InferenceSession(frontendPath, opts);
                try
                {
                    var be = new InferenceSession(backendPath, opts);
                    return (fe, be, true, null);
                }
                catch
                {
                    fe.Dispose();
                    throw;
                }
            }
            catch (Exception ex)
            {
                fallbackReason = $"DirectML init failed ({ex.GetType().Name})";
            }
        }

        using var cpuFeOpts = BuildSessionOptions(useDml: false);
        var cpuFe = new InferenceSession(frontendPath, cpuFeOpts);
        try
        {
            using var cpuBeOpts = BuildSessionOptions(useDml: false);
            var cpuBe = new InferenceSession(backendPath, cpuBeOpts);
            return (cpuFe, cpuBe, false, fallbackReason);
        }
        catch
        {
            cpuFe.Dispose();
            throw;
        }
    }

    private static SessionOptions BuildSessionOptions(bool useDml)
    {
        var opts = new SessionOptions
        {
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
        };
        opts.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        opts.AddSessionConfigEntry("session.inter_op.allow_spinning", "0");
        if (useDml)
        {
            opts.EnableMemoryPattern = false;
            opts.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
            opts.AppendExecutionProvider_DML(0);
        }
        return opts;
    }

    public (float[] Embeddings, int Frames, int Dim) Encode(ReadOnlySpan<float> audio)
    {
        var (melData, melFrames) = _mel.Extract(audio);
        if (melFrames <= 0)
            return ([], 0, 0);

        var (hiddenData, hiddenFrames, hiddenDim) = RunFrontend(melData, melFrames);
        return RunBackend(hiddenData, hiddenFrames, hiddenDim);
    }

    private (float[] Data, int Frames, int Dim) RunFrontend(float[] melData, int melFrames)
    {
        if (_feVariantMel)
        {
            // Variant export: input "mel" has shape [1, T, 128]
            var transposed = new float[melFrames * 128];
            for (var m = 0; m < 128; m++)
            {
                var srcRow = m * melFrames;
                for (var t = 0; t < melFrames; t++)
                    transposed[t * 128 + m] = melData[srcRow + t];
            }
            var inputVal = CreateNamedTensor("mel", transposed, [1, melFrames, 128], _useFloat16);
            using var results = _feSession.Run([inputVal]);
            return ExtractFloat3D(results.First());
        }

        // Standard export: pad T to multiple of 100, run [1, 128, 100] chunks, slice to exact output length
        var padLen = (100 - (melFrames % 100)) % 100;
        var paddedFrames = melFrames + padLen;
        var numChunks = paddedFrames / 100;
        var tOut = GetFeatExtractOutputLengths(melFrames);

        float[]? combined = null;
        var hiddenDim = 0;
        var chunkBuf = new float[128 * 100];

        for (var c = 0; c < numChunks; c++)
        {
            Array.Clear(chunkBuf);
            var tStart = c * 100;
            var copyCols = Math.Min(100, melFrames - tStart);
            if (copyCols > 0)
            {
                for (var m = 0; m < 128; m++)
                    Array.Copy(melData, m * melFrames + tStart, chunkBuf, m * 100, copyCols);
            }

            var inputVal = CreateNamedTensor("chunk_mel", chunkBuf, [1, 128, 100], _useFloat16);
            using var results = _feSession.Run([inputVal]);
            var (chunkOut, chunkFrames, dim) = ExtractFloat3D(results.First());

            if (combined is null)
            {
                hiddenDim = dim;
                combined = new float[numChunks * chunkFrames * hiddenDim];
            }
            Array.Copy(chunkOut, 0, combined, c * chunkFrames * hiddenDim, chunkFrames * hiddenDim);
        }

        if (combined is null || hiddenDim == 0)
            return ([], 0, 0);

        var totalFrames = combined.Length / hiddenDim;
        var keepFrames = Math.Min(tOut, totalFrames);
        if (keepFrames == totalFrames)
            return (combined, keepFrames, hiddenDim);

        var sliced = new float[keepFrames * hiddenDim];
        Array.Copy(combined, 0, sliced, 0, sliced.Length);
        return (sliced, keepFrames, hiddenDim);
    }

    private (float[] Data, int Frames, int Dim) RunBackend(float[] hiddenData, int seqLen, int dim)
    {
        if (_beVariantFeatIn)
        {
            var inputVal = CreateNamedTensor("feat_in", hiddenData, [1, seqLen, dim], _useFloat16);
            using var results = _beSession.Run([inputVal]);
            return ExtractFloat3D(results.First());
        }

        var targetLen = ActiveDirectMl && _hTargetLen > 0 && seqLen < _hTargetLen ? _hTargetLen : seqLen;
        float[] hiddenInput;
        if (targetLen > seqLen)
        {
            hiddenInput = new float[targetLen * dim];
            Array.Copy(hiddenData, 0, hiddenInput, 0, hiddenData.Length);
        }
        else
        {
            hiddenInput = hiddenData;
        }

        var mask = new float[targetLen * targetLen];
        if (targetLen > seqLen)
        {
            for (var r = 0; r < targetLen; r++)
            {
                var rowOff = r * targetLen;
                for (var c = seqLen; c < targetLen; c++)
                    mask[rowOff + c] = -10000.0f;
            }
        }

        var hiddenVal = CreateNamedTensor("hidden_states", hiddenInput, [1, targetLen, dim], _useFloat16);
        var maskVal = CreateNamedTensor("attention_mask", mask, [1, 1, targetLen, targetLen], _useFloat16);
        using var resultsBe = _beSession.Run([hiddenVal, maskVal]);
        var (outData, outFrames, outDim) = ExtractFloat3D(resultsBe.First());

        if (outFrames > seqLen)
        {
            var trimmed = new float[seqLen * outDim];
            Array.Copy(outData, 0, trimmed, 0, trimmed.Length);
            return (trimmed, seqLen, outDim);
        }
        return (outData, outFrames, outDim);
    }

    private static NamedOnnxValue CreateNamedTensor(string name, float[] data, int[] dims, bool asFloat16)
    {
        if (!asFloat16)
            return NamedOnnxValue.CreateFromTensor(name, new DenseTensor<float>(data, dims));

        var f16 = new Float16[data.Length];
        for (var i = 0; i < data.Length; i++)
            f16[i] = (Float16)data[i];
        return NamedOnnxValue.CreateFromTensor(name, new DenseTensor<Float16>(f16, dims));
    }

    private static (float[] Data, int Frames, int Dim) ExtractFloat3D(DisposableNamedOnnxValue output)
    {
        if (output.ElementType == TensorElementType.Float16)
        {
            var tensor = output.AsTensor<Float16>();
            var dims = tensor.Dimensions;
            var frames = dims.Length == 3 ? dims[1] : dims[0];
            var dim = dims[^1];
            var raw = tensor.ToArray();
            var floats = new float[raw.Length];
            for (var i = 0; i < raw.Length; i++)
                floats[i] = (float)raw[i];
            return (floats, frames, dim);
        }
        else
        {
            var tensor = output.AsTensor<float>();
            var dims = tensor.Dimensions;
            var frames = dims.Length == 3 ? dims[1] : dims[0];
            var dim = dims[^1];
            return (tensor.ToArray(), frames, dim);
        }
    }

    private static int GetFeatExtractOutputLengths(int inputLengths)
    {
        var leave = inputLengths % 100;
        var feat = (leave - 1) / 2 + 1;
        return ((feat - 1) / 2 + 1 - 1) / 2 + 1 + (inputLengths / 100) * 13;
    }

    public void Dispose()
    {
        _beSession.Dispose();
        _feSession.Dispose();
    }
}
