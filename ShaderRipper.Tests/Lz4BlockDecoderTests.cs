using System.Text;
using ShaderRipper.Core.Parsing;
using Xunit;

namespace ShaderRipper.Tests;

public sealed class Lz4BlockDecoderTests
{
    [Fact]
    public void Decompress_LiteralsOnly_ReturnsExactBytes()
    {
        byte[] literals = Encoding.ASCII.GetBytes("Hello");
        // Token 0x50 = 5 literals, 0 match
        byte[] compressed = [0x50, .. literals];

        byte[] result = Lz4BlockDecoder.Decompress(compressed, literals.Length);

        Assert.Equal(literals, result);
    }

    [Fact]
    public void Decompress_WithBackReferenceAndOverlappingRle_ReturnsExpectedBytes()
    {
        // Target: "ABABABAB" (8 bytes)
        // Literal "AB" (len=2 -> token high nibble 2), match offset = 2, match len = 6 (low nibble = 6 - 4 = 2) -> token = 0x22
        byte[] compressed = [0x22, (byte)'A', (byte)'B', 0x02, 0x00];

        byte[] result = Lz4BlockDecoder.Decompress(compressed, 8);

        Assert.Equal("ABABABAB", Encoding.ASCII.GetString(result));
    }

    [Fact]
    public void Decompress_ExtendedLiteralLength_HandlesMultiByteLength()
    {
        byte[] expected = Enumerable.Range(0, 20).Select(i => (byte)(i + 1)).ToArray();
        // Token 0xF0 => litLen = 15 + 5 = 20
        byte[] compressed = [0xF0, 0x05, .. expected];

        byte[] result = Lz4BlockDecoder.Decompress(compressed, expected.Length);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void Decompress_WrongDecompressedSize_ThrowsInvalidDataException()
    {
        byte[] compressed = [0x40, (byte)'T', (byte)'e', (byte)'s', (byte)'t'];

        Assert.Throws<InvalidDataException>(() => Lz4BlockDecoder.Decompress(compressed, 10));
    }

    [Fact]
    public void Decompress_InvalidMatchOffset_ThrowsInvalidDataException()
    {
        byte[] compressed = [0x10, (byte)'A', 0x05, 0x00];

        Assert.Throws<InvalidDataException>(() => Lz4BlockDecoder.Decompress(compressed, 5));
    }
}
