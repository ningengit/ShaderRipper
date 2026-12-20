using System.Buffers.Binary;
using ShaderRipper.Core.Configuration;
using ShaderRipper.Core.Conversion;
using ShaderRipper.Core.Decoding;
using ShaderRipper.Core.Loading;
using ShaderRipper.Core.Models;
using Xunit;

namespace ShaderRipper.Tests;

public sealed class SmolVDecoderTests
{
    [Fact]
    public void TryDecode_RejectsShortPayloadAndInvalidMagic()
    {
        Assert.False(SmolVDecoder.TryDecode(new byte[10], out _, out string? shortErr));
        Assert.Contains("too short", shortErr, StringComparison.OrdinalIgnoreCase);

        byte[] badMagic = new byte[24];
        BinaryPrimitives.WriteUInt32LittleEndian(badMagic, 0x12345678u);
        Assert.False(SmolVDecoder.TryDecode(badMagic, out _, out string? magicErr));
        Assert.Contains("magic", magicErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryDecode_RejectsUnsupportedSmolVersionAndSpirvVersion()
    {
        byte[] hdr = BuildSmolHeader(smolVersion: 9, spirvVersion: 0x00010000u, bound: 4, decodedBytes: 20);
        Assert.False(SmolVDecoder.TryDecode(hdr, out _, out string? verErr));
        Assert.Contains("SMOL-V encoding version", verErr, StringComparison.OrdinalIgnoreCase);

        byte[] badSpv = BuildSmolHeader(smolVersion: 1, spirvVersion: 0x00020000u, bound: 4, decodedBytes: 20);
        Assert.False(SmolVDecoder.TryDecode(badSpv, out _, out string? spvErr));
        Assert.Contains("SPIR-V version", spvErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryDecode_DecodesMinimalInstructionsToSpirvMagic()
    {
        // Instruction 1: OpCapability (17), len=2, operand=1 (Shader)
        // Instruction 2: OpMemoryModel (14), len=3, operands=0 (Logical), 1 (GLSL450)
        byte[] stream =
        [
            0x91, 0x02, 0x01,       // OpCapability Shader
            0xA0, 0x04, 0x00, 0x01  // OpMemoryModel Logical GLSL450
        ];

        byte[] smolv = BuildSmolHeader(smolVersion: 1, spirvVersion: 0x00010000u, bound: 4, decodedBytes: 40, stream);

        bool ok = SmolVDecoder.TryDecode(smolv, out byte[] spirv, out string? error);
        Assert.True(ok, error);
        Assert.Equal(40, spirv.Length);

        Assert.Equal(SmolVDecoder.SpirvMagic, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(0, 4)));
        Assert.Equal(0x00010000u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(4, 4)));
        Assert.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(12, 4)));

        // Word 5: OpCapability (len=2, op=17) + Shader(1)
        Assert.Equal((2u << 16) | 17u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(20, 4)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(24, 4)));

        // Word 7: OpMemoryModel (len=3, op=14) + Logical(0) + GLSL450(1)
        Assert.Equal((3u << 16) | 14u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(28, 4)));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(32, 4)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(36, 4)));
    }

    [Fact]
    public void TryDecode_DecodesVectorShuffleCompactAndMemberDecorateOffset()
    {
        // Build SMOL-V containing:
        // 1) OpTypeVoid (op=19, len=2, res=1): EncodeLen=1, Remap=19 -> oplen=0x113=[0x93,0x02], resDelta=zigEncode(+1)=2
        // 2) OpTypePointer (op=32, len=4, res=3, storage=2, type=1): EncodeLen=3, Remap(32)=14 -> oplen=0x03E=[0x3E], resDelta=zigEncode(+2)=4, storage=2, type=1
        // 3) OpVectorShuffleCompact (op=13, len=7, type=1, res=6, vec1=5(prev-1), vec2=4(prev-2), swizzle={1,2}):
        //    EncodeLen(13,7)=2, Remap=13 -> oplen=0x02D=[0x2D], type=1, resDelta=zigEncode(+3)=6,
        //    rel1=zigEncode(prevResult(6)-5=+1)=2, rel2=zigEncode(6-4=+2)=4, swizzleByte=(1<<6)|(2<<4)=0x60
        // 4) OpMemberDecorate (op=72, structId=3, 2 members):
        //    m=0: member 0 Offset(35) = 0 -> len=5
        //    m=1: member 1 Offset(35) = 16 -> len=5
        //    EncodeLen(72,5)=4, Remap(72)=7 -> oplen=0x047=[0x47], targetDelta=zigEncode(3-0=+3)=6,
        //    count=2, m0: idxDelta=0, dec=35, offsetDelta=0; m1: idxDelta=1, dec=35, offsetDelta=16
        byte[] stream =
        [
            0x93, 0x02, 0x02,
            0x3E, 0x04, 0x02, 0x01,
            0x2D, 0x01, 0x06, 0x02, 0x04, 0x60,
            0x47, 0x06, 0x02, 0x00, 0x23, 0x00, 0x01, 0x23, 0x10
        ];

        // Decoded bytes: 20 (header) + 4*(2 + 4 + 7 + 5 + 5) = 20 + 92 = 112
        byte[] smolv = BuildSmolHeader(1, 0x00010000u, 8, 112, stream);

        bool ok = SmolVDecoder.TryDecode(smolv, out byte[] spirv, out string? error);
        Assert.True(ok, error);
        Assert.Equal(112, spirv.Length);

        // Verify OpVectorShuffle (op=79, len=7) starting at byte 20 + 4*(2+4) = 44
        Assert.Equal((7u << 16) | 79u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(44, 4)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(48, 4))); // type
        Assert.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(52, 4))); // result
        Assert.Equal(5u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(56, 4))); // vec1
        Assert.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(60, 4))); // vec2
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(64, 4))); // swizzle[0]
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(68, 4))); // swizzle[1]

        // Verify 2nd OpMemberDecorate (len=5, op=72) starting at byte 44 + 28 + 20 = 92
        Assert.Equal((5u << 16) | 72u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(92, 4)));
        Assert.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(96, 4)));  // struct target id
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(100, 4))); // member 1
        Assert.Equal(35u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(104, 4))); // Offset
        Assert.Equal(16u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(108, 4))); // byte offset 16
    }

    [Fact]
    public void TryDecode_LegacyVersion0_UsesUnsignedDecorateAndLoadDeltas()
    {
        // Regression test for Unity 5.6.7f1 / 2019.4.41f2 SMOL-V v0 modules (pre-2016-08-31):
        // OpDecorate %9 RelaxedPrecision (encoded with raw delta 9 instead of zigzag 18)
        // OpDecorate %13 DescriptorSet 0 (raw delta 4 -> 9+4=13)
        // OpLoad %10 %12 (result=13, prevResult=13, raw delta 1 -> 13-1=12, not zigzag 14)
        byte[] stream =
        [
            // OpDecorate (op=71->remap 0, len=3->0): targetDelta=9 (raw), dec=0 (RelaxedPrecision)
            0x00, 0x09, 0x00,
            // OpDecorate (op=71->remap 0, len=4->1): targetDelta=4 (raw -> 13), dec=34 (DescriptorSet), val=0
            0x10, 0x04, 0x22, 0x00,
            // OpTypeVoid (op=19, len=2->1): resultDelta=zig(+13)=26
            0x93, 0x02, 0x1A,
            // OpLoad (op=61->remap 1, len=4->0): type=10, resultDelta=zig(0)=0 (->13), ptrDelta=1 (raw -> 13-1=12)
            0x01, 0x0A, 0x00, 0x01
        ];

        // Decoded bytes: 20 (hdr) + 4*(3 + 4 + 2 + 4) = 20 + 52 = 72
        byte[] smolv = BuildSmolHeader(smolVersion: 0, spirvVersion: 0x00010000u, bound: 20, decodedBytes: 72, stream);

        bool ok = SmolVDecoder.TryDecode(smolv, out byte[] spirv, out string? error);
        Assert.True(ok, error);
        Assert.Equal(72, spirv.Length);

        // OpDecorate %9 RelaxedPrecision
        Assert.Equal(9u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(24, 4)));
        // OpDecorate %13 DescriptorSet 0
        Assert.Equal(13u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(36, 4)));
        // OpLoad %10 %12 (ptr operand at byte 20 + 4*(3+4+2+3) = 68)
        Assert.Equal(12u, BinaryPrimitives.ReadUInt32LittleEndian(spirv.AsSpan(68, 4)));
    }

    [SkippableFact]
    public async Task RealVulkanShaders_DecodeAndValidateWithSpirvVal()
    {
        TestDataConfig cfg = TestDataConfig.Load();
        Skip.If(string.IsNullOrWhiteSpace(cfg.SampleBuildsPath) || !Directory.Exists(cfg.SampleBuildsPath),
            "sampleBuildsPath not configured or missing.");

        string linux2022 = Path.Combine(cfg.SampleBuildsPath, "2022362f3", "linux", "64");
        Skip.If(!Directory.Exists(linux2022), $"Missing {linux2022}");

        string spirvVal = AppSettings.ResolvePath(cfg.SpirvValPath);
        Skip.If(string.IsNullOrEmpty(spirvVal) || !File.Exists(spirvVal), $"spirv-val.exe not found at '{spirvVal}'.");

        string tpk = AppSettings.ResolvePath(cfg.ClassDataTpkPath);
        var loader = new BundleLoader(null, tpk);
        IReadOnlyList<ParsedShader> shaders = await loader.LoadAsync([linux2022]);

        var spirvVariants = shaders
            .Where(s => s.Status is ShaderStatus.Ok or ShaderStatus.Partial)
            .SelectMany(s => s.Variants)
            .Where(v => v.GraphicsApi == GraphicsBackend.Spirv && v.RawBlob.Length > 0)
            .GroupBy(v => (v.Stage, v.ProgramHash))
            .Select(g => g.First())
            .Take(20)
            .ToList();

        Assert.NotEmpty(spirvVariants);

        int validated = 0;
        foreach (ShaderProgramVariant v in spirvVariants)
        {
            Assert.True(TryExtractStageSmolvSlice(v.RawBlob, v.Stage, out ReadOnlyMemory<byte> slice, out string? extractErr), extractErr);
            Assert.True(SmolVDecoder.TryDecode(slice.Span, out byte[] spirvBytes, out string? decodeErr), decodeErr);
            Assert.True(spirvBytes.Length >= 20);
            Assert.Equal(SmolVDecoder.SpirvMagic, BinaryPrimitives.ReadUInt32LittleEndian(spirvBytes.AsSpan(0, 4)));

            string tmpFile = Path.Combine(Path.GetTempPath(), $"sr_smolv_{Guid.NewGuid():N}.spv");
            try
            {
                await File.WriteAllBytesAsync(tmpFile, spirvBytes);
                ExternalProcessResult valRes = await ExternalProcessRunner.RunAsync(spirvVal, [tmpFile]);
                Assert.True(valRes.Succeeded, $"spirv-val failed ({v.Stage}): {valRes.StdErr} {valRes.ExceptionMessage}");
                validated++;
            }
            finally
            {
                if (File.Exists(tmpFile))
                {
                    File.Delete(tmpFile);
                }
            }
        }

        Assert.True(validated > 0);
    }

    private static bool TryExtractStageSmolvSlice(byte[] rawBlob, ShaderStage stage, out ReadOnlyMemory<byte> slice, out string? error)
    {
        slice = ReadOnlyMemory<byte>.Empty;
        int pairOffset = stage switch
        {
            ShaderStage.Vertex => 4,
            ShaderStage.Fragment => 12,
            ShaderStage.Geometry => 20,
            ShaderStage.Hull => 28,
            ShaderStage.Domain => 36,
            _ => -1
        };

        if (pairOffset < 0 || rawBlob.Length < pairOffset + 8)
        {
            error = $"Vulkan container too short ({rawBlob.Length} bytes) for stage {stage}.";
            return false;
        }

        int offset = BinaryPrimitives.ReadInt32LittleEndian(rawBlob.AsSpan(pairOffset, 4));
        int length = BinaryPrimitives.ReadInt32LittleEndian(rawBlob.AsSpan(pairOffset + 4, 4));
        if (length <= 0 || offset < 0 || (long)offset + length > rawBlob.Length)
        {
            error = $"Invalid stage slice for {stage}: offset={offset}, length={length}, total={rawBlob.Length}.";
            return false;
        }

        slice = rawBlob.AsMemory(offset, length);
        error = null;
        return true;
    }

    private static byte[] BuildSmolHeader(int smolVersion, uint spirvVersion, uint bound, uint decodedBytes, byte[]? stream = null)
    {
        int totalLen = 24 + (stream?.Length ?? 0);
        byte[] buf = new byte[totalLen];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), SmolVDecoder.SmolVMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), ((uint)smolVersion << 24) | (spirvVersion & 0x00FFFFFFu));
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12, 4), bound);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(16, 4), 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(20, 4), decodedBytes);
        if (stream is { Length: > 0 })
        {
            Buffer.BlockCopy(stream, 0, buf, 24, stream.Length);
        }
        return buf;
    }
}
