using System.Text;

namespace LocalTypeless.Speech.Native;

/// <summary>
/// Minimal zero-dependency protobuf wire reader for SentencePiece tokenizer.bpe.model.
/// Extracts the piece table (ModelProto.pieces = field 1, SentencePiece.piece = field 1).
/// </summary>
internal sealed class SentencePieceVocab
{
    private readonly string[] _pieces;

    public int Count => _pieces.Length;

    public SentencePieceVocab(string modelPath)
    {
        var data = File.ReadAllBytes(modelPath);
        var pieces = new List<string>(25055);
        var pos = 0;

        while (pos < data.Length)
        {
            var tag = ReadVarint(data, ref pos);
            var fieldNumber = (int)(tag >> 3);
            var wireType = (int)(tag & 7);

            if (fieldNumber == 1 && wireType == 2)
            {
                var len = (int)ReadVarint(data, ref pos);
                pieces.Add(ParseSentencePiece(data.AsSpan(pos, len)));
                pos += len;
            }
            else
            {
                SkipField(data, ref pos, wireType);
            }
        }

        _pieces = pieces.ToArray();
    }

    public string IdToPiece(int id) => (uint)id < (uint)_pieces.Length ? _pieces[id] : "";

    private static string ParseSentencePiece(ReadOnlySpan<byte> msg)
    {
        var pos = 0;
        var piece = "";
        while (pos < msg.Length)
        {
            var tag = ReadVarint(msg, ref pos);
            var fieldNumber = (int)(tag >> 3);
            var wireType = (int)(tag & 7);
            if (fieldNumber == 1 && wireType == 2)
            {
                var len = (int)ReadVarint(msg, ref pos);
                piece = Encoding.UTF8.GetString(msg.Slice(pos, len));
                pos += len;
            }
            else
            {
                SkipField(msg, ref pos, wireType);
            }
        }
        return piece;
    }

    private static ulong ReadVarint(ReadOnlySpan<byte> data, ref int pos)
    {
        ulong result = 0;
        var shift = 0;
        while (pos < data.Length)
        {
            var b = data[pos++];
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return result;
            shift += 7;
        }
        return result;
    }

    private static void SkipField(ReadOnlySpan<byte> data, ref int pos, int wireType)
    {
        switch (wireType)
        {
            case 0: _ = ReadVarint(data, ref pos); break;
            case 1: pos += 8; break;
            case 2: pos += (int)ReadVarint(data, ref pos); break;
            case 5: pos += 4; break;
            default: pos = data.Length; break;
        }
    }
}
