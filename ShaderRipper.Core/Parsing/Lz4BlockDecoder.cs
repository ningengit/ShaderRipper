namespace ShaderRipper.Core.Parsing;

/// <summary>
/// Strict raw LZ4 block decompressor matching Unity's compressed shader blob segments.
/// </summary>
public static class Lz4BlockDecoder
{
    public static byte[] Decompress(ReadOnlySpan<byte> compressed, int decompressedLength)
    {
        if (decompressedLength < 0)
        {
            throw new InvalidDataException($"Decompressed length cannot be negative ({decompressedLength}).");
        }

        if (decompressedLength == 0)
        {
            return Array.Empty<byte>();
        }

        if (compressed.Length == 0)
        {
            throw new InvalidDataException($"Compressed LZ4 block is empty, expected {decompressedLength} decompressed bytes.");
        }

        byte[] output = new byte[decompressedLength];
        int srcPos = 0;
        int dstPos = 0;

        while (srcPos < compressed.Length)
        {
            byte token = compressed[srcPos++];
            int literalLength = token >> 4;
            if (literalLength == 15)
            {
                literalLength += ReadExtendedLength(compressed, ref srcPos);
            }

            if (literalLength > compressed.Length - srcPos)
            {
                throw new InvalidDataException(
                    $"LZ4 literal length {literalLength} exceeds remaining input {compressed.Length - srcPos}.");
            }

            if (literalLength > decompressedLength - dstPos)
            {
                throw new InvalidDataException(
                    $"LZ4 literal length {literalLength} exceeds remaining output buffer {decompressedLength - dstPos}.");
            }

            if (literalLength > 0)
            {
                compressed.Slice(srcPos, literalLength).CopyTo(output.AsSpan(dstPos, literalLength));
                srcPos += literalLength;
                dstPos += literalLength;
            }

            if (srcPos >= compressed.Length)
            {
                break;
            }

            if (compressed.Length - srcPos < 2)
            {
                throw new InvalidDataException("Truncated LZ4 match offset.");
            }

            int matchOffset = compressed[srcPos] | (compressed[srcPos + 1] << 8);
            srcPos += 2;

            if (matchOffset <= 0 || matchOffset > dstPos)
            {
                throw new InvalidDataException(
                    $"Invalid LZ4 match offset {matchOffset} at output position {dstPos}.");
            }

            int matchLength = (token & 0x0F) + 4;
            if ((token & 0x0F) == 15)
            {
                matchLength += ReadExtendedLength(compressed, ref srcPos);
            }

            if (matchLength > decompressedLength - dstPos)
            {
                throw new InvalidDataException(
                    $"LZ4 match length {matchLength} exceeds remaining output buffer {decompressedLength - dstPos}.");
            }

            int matchPos = dstPos - matchOffset;
            for (int i = 0; i < matchLength; i++)
            {
                output[dstPos++] = output[matchPos++];
            }
        }

        if (dstPos != decompressedLength)
        {
            throw new InvalidDataException(
                $"LZ4 decompressed byte count mismatch: produced {dstPos} bytes, expected {decompressedLength} bytes.");
        }

        return output;
    }

    private static int ReadExtendedLength(ReadOnlySpan<byte> src, ref int srcPos)
    {
        int total = 0;
        while (true)
        {
            if (srcPos >= src.Length)
            {
                throw new InvalidDataException("Truncated LZ4 extended length byte.");
            }

            byte b = src[srcPos++];
            total += b;
            if (b != 255)
            {
                return total;
            }
        }
    }
}
