using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LocalTypeless.Speech.Native;

public sealed record NativeWorkerRequest(
    string Operation,
    string Engine,
    string ModelRoot,
    string OnnxProvider,
    bool UseGpu,
    string Language,
    string[] Hotwords,
    string Task,
    Dictionary<string, JsonElement>? Options);

public sealed record NativeWorkerToken(double Start, double End, string Text);

public sealed record NativeWorkerSegment(double Start, double End, string Text, NativeWorkerToken[]? Tokens);

public sealed record NativeInferenceTrace(
    string RequestedBackend,
    string ActualBackend,
    bool FallbackOccurred,
    string? FallbackReason,
    long EncodeMs,
    long DecodeMs,
    long AlignMs = 0,
    string? AlignerRequestedBackend = null,
    string? AlignerActualBackend = null,
    string? AlignerFallbackReason = null);

public sealed record NativeWorkerResponse(
    string? Backend,
    NativeWorkerSegment[]? Segments,
    string? Error,
    string? AlignerBackend = null,
    NativeInferenceTrace? Trace = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(NativeWorkerRequest))]
[JsonSerializable(typeof(NativeWorkerResponse))]
[JsonSerializable(typeof(NativeWorkerSegment))]
[JsonSerializable(typeof(NativeWorkerToken))]
[JsonSerializable(typeof(NativeInferenceTrace))]
[JsonSerializable(typeof(Dictionary<string, JsonElement>))]
internal sealed partial class NativeWorkerJsonContext : JsonSerializerContext;

public static class NativeWorkerProtocol
{
    private const int MaxHeaderBytes = 16 * 1024 * 1024;
    private const int MaxAudioSamples = 16000 * 60 * 15; // 15 minutes max per chunk

    public static async Task WriteRequestAsync(
        Stream stream,
        NativeWorkerRequest request,
        ReadOnlyMemory<float> audio,
        CancellationToken cancellationToken = default)
    {
        var headerBytes = JsonSerializer.SerializeToUtf8Bytes(request, NativeWorkerJsonContext.Default.NativeWorkerRequest);
        var lenBuf = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lenBuf, headerBytes.Length);
        await stream.WriteAsync(lenBuf, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(headerBytes, cancellationToken).ConfigureAwait(false);

        BinaryPrimitives.WriteInt32LittleEndian(lenBuf, audio.Length);
        await stream.WriteAsync(lenBuf, cancellationToken).ConfigureAwait(false);
        if (audio.Length > 0)
        {
            var byteCount = audio.Length * sizeof(float);
            var pcmBytes = new byte[byteCount];
            MemoryMarshal.AsBytes(audio.Span).CopyTo(pcmBytes);
            await stream.WriteAsync(pcmBytes, cancellationToken).ConfigureAwait(false);
        }
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static (NativeWorkerRequest Request, float[] Audio)? ReadRequest(Stream stream)
    {
        Span<byte> lenBuf = stackalloc byte[4];
        if (!ReadExact(stream, lenBuf))
            return null;

        var headerLen = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        if (headerLen <= 0 || headerLen > MaxHeaderBytes)
            throw new InvalidDataException($"Invalid native worker header length: {headerLen}");

        var headerBytes = new byte[headerLen];
        if (!ReadExact(stream, headerBytes))
            return null;

        var request = JsonSerializer.Deserialize(headerBytes, NativeWorkerJsonContext.Default.NativeWorkerRequest)
            ?? throw new InvalidDataException("Empty native worker request.");

        if (!ReadExact(stream, lenBuf))
            return null;

        var sampleCount = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        if (sampleCount < 0 || sampleCount > MaxAudioSamples)
            throw new InvalidDataException($"Invalid native worker audio sample count: {sampleCount}");

        var audio = sampleCount > 0 ? new float[sampleCount] : [];
        if (sampleCount > 0)
        {
            var audioBytes = MemoryMarshal.AsBytes(audio.AsSpan());
            if (!ReadExact(stream, audioBytes))
                return null;
        }

        return (request, audio);
    }

    public static void WriteResponse(Stream stream, NativeWorkerResponse response)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(response, NativeWorkerJsonContext.Default.NativeWorkerResponse);
        Span<byte> lenBuf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lenBuf, bytes.Length);
        stream.Write(lenBuf);
        stream.Write(bytes);
        stream.Flush();
    }

    public static async Task<NativeWorkerResponse> ReadResponseAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        var lenBuf = new byte[4];
        await ReadExactAsync(stream, lenBuf, cancellationToken).ConfigureAwait(false);
        var payloadLen = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        if (payloadLen <= 0 || payloadLen > MaxHeaderBytes)
            throw new InvalidDataException($"Invalid native worker response length: {payloadLen}");

        var payload = new byte[payloadLen];
        await ReadExactAsync(stream, payload, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize(payload, NativeWorkerJsonContext.Default.NativeWorkerResponse)
            ?? throw new InvalidDataException("Empty native worker response.");
    }

    private static bool ReadExact(Stream stream, Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer[total..]);
            if (read == 0) return false;
            total += read;
        }
        return true;
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException("Native speech worker closed the pipe.");
            total += read;
        }
    }
}
