namespace X1XPortalClient.YouTube.Sabr;

/// <summary>
/// UMP framing reader for SABR responses (port of ExoPlayer's UMPDecoder.readVarInt).
/// Unlike protobuf varints, the first byte's high bits give the total byte count:
///   &lt;0x80 → 1 byte (7 payload bits)
///   &lt;0xC0 → 2 bytes (6 bits + 8)
///   &lt;0xE0 → 3 bytes (5 bits + 16)
///   &lt;0xF0 → 4 bytes (4 bits + 24)
///   ≥0xF0 → 5 bytes: first byte is a pure marker, value in the next 4 bytes little-endian.
/// Returns false at clean EOF (no bytes left).
/// </summary>
public sealed class UmpReader
{
    private readonly ReadOnlyMemory<byte> _data;
    private int _pos;

    public UmpReader(byte[] data) { _data = data; }
    public UmpReader(ReadOnlyMemory<byte> data) { _data = data; }

    public int Position => _pos;
    public bool Eof => _pos >= _data.Length;

    private static int VarIntSize(byte first) =>
        first < 128 ? 1 : first < 192 ? 2 : first < 224 ? 3 : first < 240 ? 4 : 5;

    /// <summary>Reads one UMP varint; false at clean EOF.</summary>
    public bool TryReadVarInt(out long value)
    {
        value = 0;
        if (_pos >= _data.Length) return false;
        var first = _data.Span[_pos++];
        var size = VarIntSize(first);
        if (_pos + size - 1 > _data.Length) return false;
        var shift = size == 5 ? 0 : 8 - size;
        if (size != 5)
        {
            var mask = (1 << shift) - 1;
            value |= (long)(uint)(first & mask);
        }
        for (var i = 1; i < size; i++)
        {
            value |= (long)((uint)_data.Span[_pos] << shift);
            shift += 8;
            _pos++;
        }
        return true;
    }

    /// <summary>Reads one part: varint partId, varint size, then `size` payload bytes.
    /// False at clean EOF.</summary>
    public bool TryReadPart(out int partId, out ReadOnlyMemory<byte> payload)
    {
        partId = 0;
        payload = default;
        if (!TryReadVarInt(out var id)) return false;
        if (!TryReadVarInt(out var size)) throw new InvalidDataException("UMP: EOF while reading part size");
        if (size < 0 || _pos + size > _data.Length)
            throw new InvalidDataException($"UMP: bad part size {size} at {_pos}");
        partId = (int)id;
        payload = _data.Slice(_pos, (int)size);
        _pos += (int)size;
        return true;
    }
}