using System.Buffers.Binary;
using System.Text;
using ShaderRipper.Core.Parsing;
using Xunit;

namespace ShaderRipper.Tests;

public sealed class ShaderSubProgramBlobParserTests
{
    [Fact]
    public void ParseDirectory_Pre2019_3_Reads8ByteEntries()
    {
        byte[] dir = new byte[4 + 2 * 8];
        BinaryPrimitives.WriteUInt32LittleEndian(dir.AsSpan(0), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(dir.AsSpan(4), 100);
        BinaryPrimitives.WriteUInt32LittleEndian(dir.AsSpan(8), 250);
        BinaryPrimitives.WriteUInt32LittleEndian(dir.AsSpan(12), 350);
        BinaryPrimitives.WriteUInt32LittleEndian(dir.AsSpan(16), 400);

        IReadOnlyList<BlobDirectoryEntry> entries = ShaderSubProgramBlobParser.ParseDirectory(dir, hasSegmentField: false);

        Assert.Equal(2, entries.Count);
        Assert.Equal(new BlobDirectoryEntry(100, 250, 0), entries[0]);
        Assert.Equal(new BlobDirectoryEntry(350, 400, 0), entries[1]);
    }

    [Fact]
    public void ParseDirectory_2019_3Plus_Reads12ByteEntriesWithSegment()
    {
        byte[] dir = new byte[4 + 12];
        BinaryPrimitives.WriteUInt32LittleEndian(dir.AsSpan(0), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(dir.AsSpan(4), 48);
        BinaryPrimitives.WriteUInt32LittleEndian(dir.AsSpan(8), 512);
        BinaryPrimitives.WriteUInt32LittleEndian(dir.AsSpan(12), 2);

        IReadOnlyList<BlobDirectoryEntry> entries = ShaderSubProgramBlobParser.ParseDirectory(dir, hasSegmentField: true);

        Assert.Single(entries);
        Assert.Equal(new BlobDirectoryEntry(48, 512, 2), entries[0]);
    }

    [Fact]
    public void ParseSubProgram_ReadsVersionStatsKeywordsAndCode()
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8);

        bw.Write(201806140); // spVer (2019.1-2021.1)
        bw.Write(15);        // DX11VertexSM40
        bw.Write(10u);       // ALU
        bw.Write(2u);        // TEX
        bw.Write(1u);        // Flow
        bw.Write(3u);        // TempRegister
        bw.Write(1);         // 1 global keyword
        WriteAlignedString(bw, "FOG_LINEAR");
        bw.Write(1);         // 1 local keyword
        WriteAlignedString(bw, "_NORMALMAP");

        byte[] payload = [0x44, 0x58, 0x42, 0x43, 0x01, 0x02];
        bw.Write(payload.Length);
        bw.Write(payload);

        ParsedSubProgramBlob sp = ShaderSubProgramBlobParser.ParseSubProgram(ms.ToArray());

        Assert.Equal(201806140, sp.Version);
        Assert.Equal(15, sp.RawProgramType);
        Assert.Equal(10u, sp.StatsAlu);
        Assert.Equal(["FOG_LINEAR"], sp.GlobalKeywords);
        Assert.Equal(["_NORMALMAP"], sp.LocalKeywords);
        Assert.Equal(payload, sp.ProgramCode);
    }

    [Fact]
    public void ParseDirectory_OutOfBoundsCount_ThrowsInvalidDataException()
    {
        byte[] dir = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(dir.AsSpan(0), 50);

        Assert.Throws<InvalidDataException>(() => ShaderSubProgramBlobParser.ParseDirectory(dir, hasSegmentField: false));
    }

    [Fact]
    public void LooksLikeParameterBlob_IdentifiesUnityPerDrawParameterBlobAndRejectsSubProgram()
    {
        // Exact first 64 bytes from 6000.3.29f1 Hidden/InternalErrorShader Platform 4 dir[0]
        byte[] paramBlob =
        [
            0xBA, 0x75, 0x0A, 0x0C, 0x03, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x0C, 0x00, 0x00, 0x00, 0x55, 0x6E, 0x69, 0x74,
            0x79, 0x50, 0x65, 0x72, 0x44, 0x72, 0x61, 0x77,
            0xB0, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00,
            0x13, 0x00, 0x00, 0x00, 0x75, 0x6E, 0x69, 0x74,
            0x79, 0x5F, 0x4F, 0x62, 0x6A, 0x65, 0x63, 0x74
        ];

        using var spMs = new MemoryStream();
        using var spBw = new BinaryWriter(spMs, Encoding.UTF8);
        spBw.Write(202012090);
        spBw.Write(15); // DX11VertexSM40
        spBw.Write(2u);
        spBw.Write(0u);
        spBw.Write(0u);
        spBw.Write(1u);
        spBw.Write(0);
        spBw.Write(0);

        Assert.True(ShaderSubProgramBlobParser.LooksLikeParameterBlob(paramBlob));
        Assert.False(ShaderSubProgramBlobParser.LooksLikeParameterBlob(spMs.ToArray()));
    }

    private static void WriteAlignedString(BinaryWriter bw, string value)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        bw.Write(utf8.Length);
        bw.Write(utf8);
        int rem = utf8.Length & 3;
        if (rem != 0)
        {
            bw.Write(new byte[4 - rem]);
        }
    }
}
