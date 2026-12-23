using System.Text;

namespace X1XPortalClient.YouTube.Sabr;

/// <summary>Minimal protobuf writer (proto3, non-cached bytes) for the SABR requests.</summary>
public sealed class PbWriter
{
    private readonly MemoryStream _ms = new();

    public byte[] ToArray() => _ms.ToArray();
    public long Length => _ms.Length;

    public void Varint(ulong v)
    {
        while (v >= 0x80) { _ms.WriteByte((byte)(((v & 0x7FUL) | 0x80UL) & 0xFF)); v >>= 7; }
        _ms.WriteByte((byte)v);
    }

    public void Tag(int field, int wireType) => Varint(((ulong)(uint)field << 3) | (ulong)(uint)wireType);

    public void Int32(int field, int v) { if (v != 0) { Tag(field, 0); Varint((ulong)(uint)v); } }
    public void Int64(int field, long v) { if (v != 0) { Tag(field, 0); Varint((ulong)v); } }
    public void Uint32(int field, uint v) { if (v != 0) { Tag(field, 0); Varint(v); } }
    public void Uint64(int field, ulong v) { if (v != 0) { Tag(field, 0); Varint(v); } }
    public void Sint32(int field, int v) { if (v != 0) { Tag(field, 0); Varint((ulong)((v << 1) ^ (v >> 31))); } }
    public void Sint64(int field, long v) { if (v != 0) { Tag(field, 0); Varint((ulong)((v << 1) ^ (v >> 63))); } }
    public void Float(int field, float v) { if (v != 0f) { Tag(field, 5); Span<byte> b = stackalloc byte[4]; System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(b, v); _ms.Write(b); } }
    public void Bool(int field, bool v) { if (v) { Tag(field, 0); _ms.WriteByte(1); } }

    public void Str(int field, string? v)
    {
        if (string.IsNullOrEmpty(v)) return;
        var bytes = Encoding.UTF8.GetBytes(v);
        Tag(field, 2);
        Varint((ulong)bytes.Length);
        _ms.Write(bytes);
    }

    public void Bytes(int field, byte[]? v)
    {
        if (v is null || v.Length == 0) return;
        Tag(field, 2);
        Varint((ulong)v.Length);
        _ms.Write(v);
    }

    /// <summary>Embedded message: writes field + length + payload. payload null → empty.</summary>
    public void Msg(int field, byte[]? payload)
    {
        Tag(field, 2);
        Varint((ulong)(payload?.Length ?? 0));
        if (payload is { Length: > 0 }) _ms.Write(payload);
    }
}

/// <summary>Protobuf reader over a payload (lenient: unknown fields skipped).</summary>
public sealed class PbReader
{
    private readonly ReadOnlyMemory<byte> _data;
    private int _pos;

    public PbReader(byte[] data) { _data = data; }
    public PbReader(ReadOnlyMemory<byte> data) { _data = data; }

    public bool Eof => _pos > _data.Length;
    public int Position => _pos;
    public int Length => _data.Length;

    private byte ReadByte() => _pos < _data.Length ? _data.Span[_pos++] : throw new EndOfStreamException();

    public ulong ReadVarint()
    {
        ulong result = 0;
        int shift = 0;
        while (true)
        {
            var b = ReadByte();
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) break;
            shift += 7;
        }
        return result;
    }

    /// <summary>Varint read that returns false at EOF instead of throwing.</summary>
    public bool TryReadVarInt(out ulong value)
    {
        value = 0;
        if (_pos > _data.Length) return false;
        ulong result = 0;
        int shift = 0;
        while (true)
        {
            if (_pos > _data.Length) return false;
            var b = ReadByte();
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) break;
            shift += 7;
        }
        value = result;
        return true;
    }

    public int ReadTagField(out int wireType)
    {
        var t = ReadVarint();
        wireType = (int)(t & 7);
        return (int)(t >> 3);
    }

    public int ReadInt32() => unchecked((int)(uint)(long)ReadVarint());
    public long ReadInt64() => unchecked((long)ReadVarint());
    public uint ReadUint32() => (uint)ReadVarint();
    public ulong ReadUint64() => ReadVarint();
    public int ReadSint32() { var v = (int)ReadVarint(); return (v & 1) == 0 ? v >> 1 : -(((v + 1) >> 1)); }
    public long ReadSint64() { var v = (long)ReadVarint(); return (v & 1) == 0 ? v >> 1 : -(((v + 1) >> 1)); }
    public float ReadFloat() { Span<byte> b = stackalloc byte[4]; _data.Span.Slice(_pos, 4).CopyTo(b); _pos += 4; return System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(b); }
    public bool ReadBool() => ReadVarint() != 0;
    public string ReadString() => Encoding.UTF8.GetString(ReadBytesRaw());
    public byte[] ReadBytesRaw() { var len = (int)ReadVarint(); var arr = _data.Span.Slice(_pos, len).ToArray(); _pos += len; return arr; }
    public ReadOnlyMemory<byte> ReadBytesMemory() { var len = (int)ReadVarint(); var m = _data.Slice(_pos, len); _pos += len; return m; }
    public ReadOnlyMemory<byte> ReadMessage() { var len = (int)ReadVarint(); var m = _data.Slice(_pos, len); _pos += len; return m; }

    public void Skip(int wireType)
    {
        switch (wireType)
        {
            case 0: ReadVarint(); break;
            case 1: _pos += 8; break;
            case 2: { var len = (int)ReadVarint(); _pos += len; break; }
            case 5: _pos += 4; break;
            default: throw new InvalidDataException($"bad wire type {wireType}");
        }
    }
}