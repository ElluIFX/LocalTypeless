using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;

namespace LocalTypeless.Speech.Native;

internal sealed unsafe class GgufEmbeddingTable : IDisposable
{
    private const uint GgmlTypeF32 = 0;
    private const uint GgmlTypeF16 = 1;
    private const uint GgmlTypeQ4_0 = 2;
    private const uint GgmlTypeQ8_0 = 8;
    private const uint GgmlTypeQ4_K = 12;
    private const uint GgmlTypeQ5_K = 13;
    private const uint GgmlTypeQ6_K = 14;

    private readonly MemoryMappedFile _mmf;
    private readonly MemoryMappedViewAccessor _accessor;
    private byte* _basePtr;
    private readonly long _tensorDataOffset;
    private readonly uint _qtype;
    private readonly int _bytesPerRow;

    public int EmbeddingDim { get; }
    public int VocabSize { get; }

    public GgufEmbeddingTable(string ggufPath, string targetTensor = "token_embd.weight")
    {
        var fileLen = new FileInfo(ggufPath).Length;
        _mmf = MemoryMappedFile.CreateFromFile(ggufPath, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        _accessor = _mmf.CreateViewAccessor(0, fileLen, MemoryMappedFileAccess.Read);
        _accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref _basePtr);

        try
        {
            var span = new ReadOnlySpan<byte>(_basePtr, (int)Math.Min(fileLen, 64 * 1024 * 1024));
            var offs = 0;
            if (span.Length < 24 || span[0] != (byte)'G' || span[1] != (byte)'G' || span[2] != (byte)'U' || span[3] != (byte)'F')
                throw new InvalidDataException($"Invalid GGUF file: {ggufPath}");

            var tensorCount = BinaryPrimitives.ReadUInt64LittleEndian(span[8..16]);
            var kvCount = BinaryPrimitives.ReadUInt64LittleEndian(span[16..24]);
            offs = 24;
            ulong alignment = 32;

            for (ulong i = 0; i < kvCount; i++)
            {
                var keyLen = (int)BinaryPrimitives.ReadUInt64LittleEndian(span[offs..(offs + 8)]);
                offs += 8;
                var keySpan = span[offs..(offs + keyLen)];
                offs += keyLen;
                var vType = BinaryPrimitives.ReadUInt32LittleEndian(span[offs..(offs + 4)]);
                offs += 4;

                if (keyLen == 17 && Encoding.ASCII.GetString(keySpan) == "general.alignment" && vType == 4)
                {
                    alignment = BinaryPrimitives.ReadUInt32LittleEndian(span[offs..(offs + 4)]);
                    offs += 4;
                    continue;
                }

                offs = SkipGgufValue(span, offs, vType);
            }

            ulong? relOffset = null;
            uint? qtype = null;
            ulong dim0 = 0, dim1 = 0;

            for (ulong i = 0; i < tensorCount; i++)
            {
                var nameLen = (int)BinaryPrimitives.ReadUInt64LittleEndian(span[offs..(offs + 8)]);
                offs += 8;
                var name = Encoding.UTF8.GetString(span[offs..(offs + nameLen)]);
                offs += nameLen;

                var nDims = BinaryPrimitives.ReadUInt32LittleEndian(span[offs..(offs + 4)]);
                offs += 4;
                var dims = new ulong[nDims];
                for (var d = 0; d < nDims; d++)
                {
                    dims[d] = BinaryPrimitives.ReadUInt64LittleEndian(span[offs..(offs + 8)]);
                    offs += 8;
                }

                var tType = BinaryPrimitives.ReadUInt32LittleEndian(span[offs..(offs + 4)]);
                offs += 4;
                var rOff = BinaryPrimitives.ReadUInt64LittleEndian(span[offs..(offs + 8)]);
                offs += 8;

                if (name == targetTensor && nDims >= 2)
                {
                    dim0 = dims[0];
                    dim1 = dims[1];
                    qtype = tType;
                    relOffset = rOff;
                }
            }

            if (relOffset is null || qtype is null)
                throw new InvalidDataException($"Tensor '{targetTensor}' not found in {ggufPath}.");

            var padding = (ulong)offs % alignment;
            if (padding != 0)
                offs += (int)(alignment - padding);

            _tensorDataOffset = offs + (long)relOffset.Value;
            EmbeddingDim = (int)dim0;
            VocabSize = (int)dim1;
            _qtype = qtype.Value;
            _bytesPerRow = ComputeBytesPerRow(_qtype, EmbeddingDim);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void CopyRow(int tokenId, Span<float> destination)
    {
        if ((uint)tokenId >= (uint)VocabSize)
            throw new ArgumentOutOfRangeException(nameof(tokenId));
        if (destination.Length < EmbeddingDim)
            throw new ArgumentException("Destination span is smaller than EmbeddingDim.", nameof(destination));

        var rowPtr = _basePtr + _tensorDataOffset + (long)tokenId * _bytesPerRow;
        switch (_qtype)
        {
            case GgmlTypeF32:
                new ReadOnlySpan<float>(rowPtr, EmbeddingDim).CopyTo(destination);
                break;
            case GgmlTypeF16:
                DequantizeF16(rowPtr, destination, EmbeddingDim);
                break;
            case GgmlTypeQ4_0:
                DequantizeQ4_0(rowPtr, destination, EmbeddingDim);
                break;
            case GgmlTypeQ8_0:
                DequantizeQ8_0(rowPtr, destination, EmbeddingDim);
                break;
            case GgmlTypeQ4_K:
                DequantizeQ4_K(rowPtr, destination, EmbeddingDim);
                break;
            case GgmlTypeQ5_K:
                DequantizeQ5_K(rowPtr, destination, EmbeddingDim);
                break;
            case GgmlTypeQ6_K:
                DequantizeQ6_K(rowPtr, destination, EmbeddingDim);
                break;
            default:
                throw new NotSupportedException($"Unsupported GGUF embedding quantization type: {_qtype}");
        }
    }

    private static int ComputeBytesPerRow(uint qtype, int nEmbd) => qtype switch
    {
        GgmlTypeF32 => nEmbd * 4,
        GgmlTypeF16 => nEmbd * 2,
        GgmlTypeQ4_0 => (nEmbd / 32) * 18,
        GgmlTypeQ8_0 => (nEmbd / 32) * 34,
        GgmlTypeQ4_K => (nEmbd / 256) * 144,
        GgmlTypeQ5_K => (nEmbd / 256) * 176,
        GgmlTypeQ6_K => (nEmbd / 256) * 210,
        _ => throw new NotSupportedException($"Unsupported GGUF embedding quantization type: {qtype}")
    };

    private static float ReadF16(byte* p) => (float)BitConverter.UInt16BitsToHalf(*(ushort*)p);

    private static void DequantizeF16(byte* src, Span<float> dst, int n)
    {
        var p = (ushort*)src;
        for (var i = 0; i < n; i++)
            dst[i] = (float)BitConverter.UInt16BitsToHalf(p[i]);
    }

    private static void DequantizeQ4_0(byte* src, Span<float> dst, int n)
    {
        var nb = n / 32;
        for (var b = 0; b < nb; b++)
        {
            var bp = src + b * 18;
            var d = ReadF16(bp);
            var qs = bp + 2;
            var outOff = b * 32;
            for (var j = 0; j < 16; j++)
            {
                var x0 = (qs[j] & 0x0F) - 8;
                var x1 = (qs[j] >> 4) - 8;
                dst[outOff + j] = x0 * d;
                dst[outOff + j + 16] = x1 * d;
            }
        }
    }

    private static void DequantizeQ8_0(byte* src, Span<float> dst, int n)
    {
        var nb = n / 32;
        for (var b = 0; b < nb; b++)
        {
            var bp = src + b * 34;
            var d = ReadF16(bp);
            var qs = (sbyte*)(bp + 2);
            var outOff = b * 32;
            for (var j = 0; j < 32; j++)
                dst[outOff + j] = qs[j] * d;
        }
    }

    private static void GetScaleMinK4(int j, byte* q, out byte sc, out byte m)
    {
        if (j < 4)
        {
            sc = (byte)(q[j] & 63);
            m = (byte)(q[j + 4] & 63);
        }
        else
        {
            sc = (byte)((q[j + 4] & 0xF) | ((q[j - 4] >> 6) << 4));
            m = (byte)((q[j + 4] >> 4) | ((q[j] >> 6) << 4));
        }
    }

    private static void DequantizeQ4_K(byte* src, Span<float> dst, int n)
    {
        var nb = n / 256;
        for (var b = 0; b < nb; b++)
        {
            var bp = src + b * 144;
            var d = ReadF16(bp);
            var dmin = ReadF16(bp + 2);
            var scales = bp + 4;
            var q = bp + 16;
            var outIdx = b * 256;
            var isIdx = 0;

            for (var j = 0; j < 256; j += 64)
            {
                GetScaleMinK4(isIdx, scales, out var sc1, out var m1);
                var d1 = d * sc1;
                var min1 = dmin * m1;
                GetScaleMinK4(isIdx + 1, scales, out var sc2, out var m2);
                var d2 = d * sc2;
                var min2 = dmin * m2;

                for (var l = 0; l < 32; l++)
                    dst[outIdx++] = d1 * (q[l] & 0xF) - min1;
                for (var l = 0; l < 32; l++)
                    dst[outIdx++] = d2 * (q[l] >> 4) - min2;

                q += 32;
                isIdx += 2;
            }
        }
    }

    private static void DequantizeQ5_K(byte* src, Span<float> dst, int n)
    {
        var nb = n / 256;
        for (var b = 0; b < nb; b++)
        {
            var bp = src + b * 176;
            var d = ReadF16(bp);
            var dmin = ReadF16(bp + 2);
            var scales = bp + 4;
            var qh = bp + 16;
            var ql = bp + 48;
            var outIdx = b * 256;
            var isIdx = 0;
            byte u1 = 1, u2 = 2;

            for (var j = 0; j < 256; j += 64)
            {
                GetScaleMinK4(isIdx, scales, out var sc1, out var m1);
                var d1 = d * sc1;
                var min1 = dmin * m1;
                GetScaleMinK4(isIdx + 1, scales, out var sc2, out var m2);
                var d2 = d * sc2;
                var min2 = dmin * m2;

                for (var l = 0; l < 32; l++)
                    dst[outIdx++] = d1 * ((ql[l] & 0xF) + ((qh[l] & u1) != 0 ? 16 : 0)) - min1;
                for (var l = 0; l < 32; l++)
                    dst[outIdx++] = d2 * ((ql[l] >> 4) + ((qh[l] & u2) != 0 ? 16 : 0)) - min2;

                ql += 32;
                isIdx += 2;
                u1 <<= 2;
                u2 <<= 2;
            }
        }
    }

    private static void DequantizeQ6_K(byte* src, Span<float> dst, int n)
    {
        var nb = n / 256;
        for (var b = 0; b < nb; b++)
        {
            var bp = src + b * 210;
            var ql = bp;
            var qh = bp + 128;
            var sc = (sbyte*)(bp + 192);
            var d = ReadF16(bp + 208);
            var outBase = b * 256;

            for (var nOff = 0; nOff < 256; nOff += 128)
            {
                for (var l = 0; l < 32; l++)
                {
                    var isIdx = l / 16;
                    var q1 = (sbyte)(((ql[l + 0] & 0xF) | (((qh[l] >> 0) & 3) << 4)) - 32);
                    var q2 = (sbyte)(((ql[l + 32] & 0xF) | (((qh[l] >> 2) & 3) << 4)) - 32);
                    var q3 = (sbyte)(((ql[l + 0] >> 4) | (((qh[l] >> 4) & 3) << 4)) - 32);
                    var q4 = (sbyte)(((ql[l + 32] >> 4) | (((qh[l] >> 6) & 3) << 4)) - 32);
                    dst[outBase + nOff + l + 0] = d * sc[isIdx + 0] * q1;
                    dst[outBase + nOff + l + 32] = d * sc[isIdx + 2] * q2;
                    dst[outBase + nOff + l + 64] = d * sc[isIdx + 4] * q3;
                    dst[outBase + nOff + l + 96] = d * sc[isIdx + 6] * q4;
                }
                ql += 64;
                qh += 32;
                sc += 8;
            }
        }
    }

    private static int SkipGgufValue(ReadOnlySpan<byte> span, int offs, uint vType) => vType switch
    {
        0 or 1 or 7 => offs + 1,
        2 or 3 => offs + 2,
        4 or 5 or 6 => offs + 4,
        10 or 11 or 12 => offs + 8,
        8 => offs + 8 + (int)BinaryPrimitives.ReadUInt64LittleEndian(span[offs..(offs + 8)]),
        9 => SkipGgufArray(span, offs),
        _ => throw new InvalidDataException($"Unknown GGUF value type: {vType}")
    };

    private static int SkipGgufArray(ReadOnlySpan<byte> span, int offs)
    {
        var elemType = BinaryPrimitives.ReadUInt32LittleEndian(span[offs..(offs + 4)]);
        var count = BinaryPrimitives.ReadUInt64LittleEndian(span[(offs + 4)..(offs + 12)]);
        offs += 12;
        for (ulong i = 0; i < count; i++)
            offs = SkipGgufValue(span, offs, elemType);
        return offs;
    }

    public void Dispose()
    {
        if (_basePtr != null)
        {
            _accessor.SafeMemoryMappedViewHandle.ReleasePointer();
            _basePtr = null;
        }
        _accessor.Dispose();
        _mmf.Dispose();
    }
}
