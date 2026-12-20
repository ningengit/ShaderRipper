using System.Buffers.Binary;
using System.Text;

namespace ShaderRipper.Core.Parsing;

public sealed class ShaderBinaryParseException : Exception
{
    public string FieldName { get; }
    public long Offset { get; }
    public long ExpectedSize { get; }

    public ShaderBinaryParseException(string fieldName, long offset, long expectedSize, string message)
        : base(message)
    {
        FieldName = fieldName;
        Offset = offset;
        ExpectedSize = expectedSize;
    }
}

/// <summary>
/// Bounds-checked little-endian binary reader tracking the current field name and byte offset
/// for exact Shader object byte-size verification.
/// </summary>
internal sealed class BinaryParseReader
{
    private readonly byte[] _data;

    public int Position { get; private set; }
    public int Length => _data.Length;
    public string CurrentField { get; private set; } = "<start>";

    public BinaryParseReader(byte[] data)
    {
        _data = data;
    }

    public byte ReadByte(string field)
    {
        CurrentField = field;
        EnsureAvailable(1, field);
        return _data[Position++];
    }

    public sbyte ReadSByte(string field) => unchecked((sbyte)ReadByte(field));

    public bool ReadBool(string field) => ReadByte(field) != 0;

    public ushort ReadUInt16(string field)
    {
        CurrentField = field;
        EnsureAvailable(2, field);
        ushort v = BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(Position, 2));
        Position += 2;
        return v;
    }

    public short ReadInt16(string field) => unchecked((short)ReadUInt16(field));

    public int ReadInt32(string field)
    {
        CurrentField = field;
        EnsureAvailable(4, field);
        int v = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(Position, 4));
        Position += 4;
        return v;
    }

    public uint ReadUInt32(string field) => unchecked((uint)ReadInt32(field));

    public long ReadInt64(string field)
    {
        CurrentField = field;
        EnsureAvailable(8, field);
        long v = BinaryPrimitives.ReadInt64LittleEndian(_data.AsSpan(Position, 8));
        Position += 8;
        return v;
    }

    public float ReadSingle(string field)
    {
        CurrentField = field;
        EnsureAvailable(4, field);
        float v = BinaryPrimitives.ReadSingleLittleEndian(_data.AsSpan(Position, 4));
        Position += 4;
        return v;
    }

    public int ReadCount(string field, int maxCount = 200_000)
    {
        int count = ReadInt32(field);
        if (count < 0 || count > maxCount)
        {
            throw new ShaderBinaryParseException(
                field,
                Position - 4,
                Length,
                $"Invalid count {count} for '{field}' at offset {Position - 4} (object size {Length}).");
        }

        return count;
    }

    public byte[] ReadBytes(int count, string field)
    {
        CurrentField = field;
        if (count < 0)
        {
            throw new ShaderBinaryParseException(field, Position, Length, $"Negative byte length {count} for '{field}'.");
        }

        EnsureAvailable(count, field);
        if (count == 0)
        {
            return Array.Empty<byte>();
        }

        byte[] result = new byte[count];
        Buffer.BlockCopy(_data, Position, result, 0, count);
        Position += count;
        return result;
    }

    public void Skip(int count, string field)
    {
        CurrentField = field;
        if (count < 0)
        {
            throw new ShaderBinaryParseException(field, Position, Length, $"Negative skip {count} for '{field}'.");
        }

        EnsureAvailable(count, field);
        Position += count;
    }

    public string ReadAlignedString(string field)
    {
        CurrentField = field;
        int len = ReadInt32($"{field}.Length");
        if (len < 0 || len > Length - Position)
        {
            throw new ShaderBinaryParseException(
                field,
                Position - 4,
                Length,
                $"Invalid string length {len} for '{field}' at offset {Position - 4} (remaining {Length - Position}).");
        }

        string value = len == 0 ? string.Empty : Encoding.UTF8.GetString(_data, Position, len);
        Position += len;
        Align4(field);
        return value;
    }

    public void Align4(string field)
    {
        CurrentField = $"{field}.Align4";
        int rem = Position & 3;
        if (rem != 0)
        {
            int pad = 4 - rem;
            EnsureAvailable(pad, CurrentField);
            Position += pad;
        }
    }

    private void EnsureAvailable(int bytesNeeded, string field)
    {
        if (bytesNeeded > Length - Position)
        {
            throw new ShaderBinaryParseException(
                field,
                Position,
                Length,
                $"Unexpected end of Shader object reading '{field}' at offset {Position}/{Length} (needed {bytesNeeded} bytes).");
        }
    }
}
