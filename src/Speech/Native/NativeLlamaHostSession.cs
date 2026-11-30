using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace LocalTypeless.Speech.Native;

internal sealed class NativeLlamaHostSession : IDisposable
{
    private readonly Process _process;
    private readonly Stream _inStream;
    private readonly Stream _outStream;
    private int _disposed;

    public int EmbeddingDim { get; }
    public int EosToken { get; }
    public int VocabSize { get; }
    public bool RequestedGpu { get; }
    public bool UsingGpu { get; private set; }
    public string? FallbackReason { get; private set; }

    public NativeLlamaHostSession(
        string ggufPath,
        bool useGpu,
        int nCtx,
        int nBatch,
        int nUbatch = 512,
        int? nThreads = null,
        string? runtimeDir = null)
    {
        RequestedGpu = useGpu;
        var exePath = ResolveHostExecutable(runtimeDir);
        var effectiveRuntime = ResolveRuntimeDir(runtimeDir, exePath);

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = effectiveRuntime,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("--runtime-dir");
        psi.ArgumentList.Add(effectiveRuntime);

        _process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to launch {exePath}.");
        _process.BeginErrorReadLine();
        _inStream = _process.StandardInput.BaseStream;
        _outStream = _process.StandardOutput.BaseStream;

        try
        {
            WriteByte(1); // INIT
            WriteString(ggufPath);
            WriteByte(useGpu ? (byte)1 : (byte)0);
            WriteInt32(nCtx);
            WriteInt32(nBatch);
            WriteInt32(nUbatch);
            WriteInt32(nThreads ?? 0);
            _inStream.Flush();

            var ok = ReadByte() != 0;
            UsingGpu = ReadByte() != 0;
            EmbeddingDim = ReadInt32();
            EosToken = ReadInt32();
            VocabSize = ReadInt32();
            var fallback = ReadString();
            var err = ReadString();
            if (!string.IsNullOrWhiteSpace(fallback))
                FallbackReason = fallback;
            if (!ok)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(err) ? $"LlamaHost failed to load {ggufPath}" : err);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public int[] Tokenize(string text, bool addSpecial = false, bool parseSpecial = true)
    {
        if (string.IsNullOrEmpty(text)) return [];
        WriteByte(2); // TOKENIZE
        WriteString(text);
        WriteByte(addSpecial ? (byte)1 : (byte)0);
        WriteByte(parseSpecial ? (byte)1 : (byte)0);
        _inStream.Flush();

        _ = ReadByte();
        var count = ReadInt32();
        if (count <= 0) return [];
        var tokens = new int[count];
        ReadExact(MemoryMarshal.AsBytes(tokens.AsSpan()));
        return tokens;
    }

    public int TokenToId(string token)
    {
        var ids = Tokenize(token, addSpecial: false, parseSpecial: true);
        return ids.Length > 0 ? ids[0] : -1;
    }

    public (string Text, bool Aborted) Generate(
        float[] fullEmbd,
        int nTokens,
        int[]? posArr,
        float temperature,
        int topK,
        float topP,
        uint seed,
        int maxNewTokens,
        int[] stopTokens,
        int repeatWindow,
        bool checkPuncAt30)
    {
        WriteByte(3); // GENERATE
        WriteInt32(nTokens);
        WriteFloatArray(fullEmbd, nTokens * EmbeddingDim);
        WriteInt32(posArr?.Length ?? 0);
        if (posArr is { Length: > 0 })
            WriteInt32Array(posArr, posArr.Length);
        WriteSingle(temperature);
        WriteInt32(topK);
        WriteSingle(topP);
        WriteUInt32(seed);
        WriteInt32(maxNewTokens);
        WriteInt32(stopTokens.Length);
        if (stopTokens.Length > 0)
            WriteInt32Array(stopTokens, stopTokens.Length);
        WriteInt32(repeatWindow);
        WriteByte(checkPuncAt30 ? (byte)1 : (byte)0);
        _inStream.Flush();

        var ok = ReadByte() != 0;
        UsingGpu = ReadByte() != 0;
        var aborted = ReadByte() != 0;
        var text = ReadString();
        var fallback = ReadString();
        var err = ReadString();
        if (!string.IsNullOrWhiteSpace(fallback))
            FallbackReason = fallback;
        if (!ok)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(err) ? "LlamaHost generate failed." : err);

        return (text, aborted);
    }

    public int[] AlignArgmax(float[] fullEmbd, int nTokens, int[] posArr, int[] tsPositions, int maxClass = 4000)
    {
        WriteByte(4); // ALIGN_LOGITS
        WriteInt32(nTokens);
        WriteFloatArray(fullEmbd, nTokens * EmbeddingDim);
        WriteInt32(posArr.Length);
        WriteInt32Array(posArr, posArr.Length);
        WriteInt32(tsPositions.Length);
        WriteInt32Array(tsPositions, tsPositions.Length);
        WriteInt32(maxClass);
        _inStream.Flush();

        var ok = ReadByte() != 0;
        UsingGpu = ReadByte() != 0;
        var count = ReadInt32();
        var bestIds = count > 0 ? new int[count] : [];
        if (count > 0)
            ReadExact(MemoryMarshal.AsBytes(bestIds.AsSpan()));
        var fallback = ReadString();
        var err = ReadString();
        if (!string.IsNullOrWhiteSpace(fallback))
            FallbackReason = fallback;
        if (!ok)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(err) ? "LlamaHost align failed." : err);

        return bestIds;
    }

    private static string ResolveHostExecutable(string? runtimeDir)
    {
        if (!string.IsNullOrWhiteSpace(runtimeDir))
        {
            var candidate = Path.Combine(runtimeDir, "LocalTypeless.LlamaHost.exe");
            if (File.Exists(candidate)) return candidate;
        }
        var appCandidate = Path.Combine(AppContext.BaseDirectory, "LocalTypeless.LlamaHost.exe");
        if (File.Exists(appCandidate)) return appCandidate;
        var llamaPath = NativeRuntimeLoader.FindLibrary("llama.dll");
        if (llamaPath is not null)
        {
            var nearLlama = Path.Combine(Path.GetDirectoryName(llamaPath)!, "LocalTypeless.LlamaHost.exe");
            if (File.Exists(nearLlama)) return nearLlama;
        }
        throw new FileNotFoundException("LocalTypeless.LlamaHost.exe not found.");
    }

    private static string ResolveRuntimeDir(string? runtimeDir, string exePath)
    {
        if (!string.IsNullOrWhiteSpace(runtimeDir) && File.Exists(Path.Combine(runtimeDir, "llama.dll")))
            return Path.GetFullPath(runtimeDir);
        var exeDir = Path.GetDirectoryName(exePath);
        if (!string.IsNullOrWhiteSpace(exeDir) && File.Exists(Path.Combine(exeDir, "llama.dll")))
            return exeDir;
        var llamaPath = NativeRuntimeLoader.FindLibrary("llama.dll");
        return llamaPath is not null ? Path.GetDirectoryName(llamaPath)! : AppContext.BaseDirectory;
    }

    private void WriteByte(byte v) => _inStream.WriteByte(v);

    private void WriteInt32(int v)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buf, v);
        _inStream.Write(buf);
    }

    private void WriteUInt32(uint v)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buf, v);
        _inStream.Write(buf);
    }

    private void WriteSingle(float v)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(buf, v);
        _inStream.Write(buf);
    }

    private void WriteString(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        WriteInt32(bytes.Length);
        if (bytes.Length > 0) _inStream.Write(bytes);
    }

    private void WriteFloatArray(float[] data, int count)
    {
        if (count <= 0) return;
        _inStream.Write(MemoryMarshal.AsBytes(data.AsSpan(0, count)));
    }

    private void WriteInt32Array(int[] data, int count)
    {
        if (count <= 0) return;
        _inStream.Write(MemoryMarshal.AsBytes(data.AsSpan(0, count)));
    }

    private byte ReadByte()
    {
        var b = _outStream.ReadByte();
        if (b < 0) throw new EndOfStreamException("LlamaHost exited unexpectedly.");
        return (byte)b;
    }

    private int ReadInt32()
    {
        Span<byte> buf = stackalloc byte[4];
        ReadExact(buf);
        return BinaryPrimitives.ReadInt32LittleEndian(buf);
    }

    private string ReadString()
    {
        var len = ReadInt32();
        if (len <= 0) return "";
        var bytes = new byte[len];
        ReadExact(bytes);
        return Encoding.UTF8.GetString(bytes);
    }

    private void ReadExact(Span<byte> dest)
    {
        var offset = 0;
        while (offset < dest.Length)
        {
            var n = _outStream.Read(dest[offset..]);
            if (n == 0) throw new EndOfStreamException("LlamaHost exited unexpectedly.");
            offset += n;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            if (!_process.HasExited)
            {
                WriteByte(5); // SHUTDOWN
                _inStream.Flush();
                _process.StandardInput.Close();
                if (!_process.WaitForExit(2000))
                    _process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { }
        }
        finally
        {
            _process.Dispose();
        }
    }
}
