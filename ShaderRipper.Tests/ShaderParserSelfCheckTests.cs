using System.Text;
using ShaderRipper.Core.Loading;
using ShaderRipper.Core.Models;
using ShaderRipper.Core.Parsing;
using Xunit;

namespace ShaderRipper.Tests;

public sealed class ShaderParserSelfCheckTests
{
    [Fact]
    public void ParseFromBinary_ValidUnity53Fixture_PassesSelfCheckAndDecompressesBlob()
    {
        byte[] raw = BuildMinimalUnity53ShaderObject();
        UnityVersion.TryParse("5.3.1f1", out UnityVersion ver);

        var parser = new ShaderParser();
        ParsedShader result = parser.ParseFromBinary(raw, ver, "test.assets");

        Assert.Equal(ShaderStatus.Ok, result.Status);
        Assert.Equal("Custom/HandFixture", result.Name);
        Assert.Equal("BinaryFallback", result.ParseMode);
        Assert.Single(result.Variants);
        Assert.Equal(GraphicsBackend.Gles, result.Variants[0].GraphicsApi);
        Assert.Equal(["DIRECTIONAL"], result.Variants[0].Keywords);
        Assert.Contains("#version 100", Encoding.ASCII.GetString(result.Variants[0].RawBlob));
    }

    [Fact]
    public void ParseFromBinary_WithTrailingUnconsumedBytes_FailsByteSizeSelfCheck()
    {
        byte[] valid = BuildMinimalUnity53ShaderObject();
        byte[] padded = [.. valid, 0xDE, 0xAD, 0xBE, 0xEF];
        UnityVersion.TryParse("5.3.1f1", out UnityVersion ver);

        var parser = new ShaderParser();
        ParsedShader result = parser.ParseFromBinary(padded, ver, "test.assets");

        Assert.Equal(ShaderStatus.Failed, result.Status);
        Assert.Equal("Shader.EndOfObject", result.FailingField);
        Assert.Equal(valid.Length, result.FailingOffset);
        Assert.Equal(padded.Length, result.ExpectedByteSize);
        Assert.Contains("self-check failed", result.FailureReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ParseFromBinary_TruncatedObject_FailsWithFailingFieldAndOffset()
    {
        byte[] valid = BuildMinimalUnity53ShaderObject();
        byte[] truncated = valid[..(valid.Length - 8)];
        UnityVersion.TryParse("5.3.1f1", out UnityVersion ver);

        var parser = new ShaderParser();
        ParsedShader result = parser.ParseFromBinary(truncated, ver, "test.assets");

        Assert.Equal(ShaderStatus.Failed, result.Status);
        Assert.False(string.IsNullOrEmpty(result.FailingField));
        Assert.Equal(truncated.Length, result.ExpectedByteSize);
    }

    [Fact]
    public void ParseFromBinary_Pre53Version_ReturnsClearUnsupportedError()
    {
        UnityVersion.TryParse("4.7.2f1", out UnityVersion ver);
        var parser = new ShaderParser();

        ParsedShader result = parser.ParseFromBinary([0x00, 0x00, 0x00, 0x00], ver, "legacy.assets");

        Assert.Equal(ShaderStatus.Unsupported, result.Status);
        Assert.Contains("Unsupported Unity version", result.FailureReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ParseFromBinary_CombinedGlslVertexOnly_SynthesizesCombinedFragmentVariant()
    {
        const string combinedGlsl = "#version 100\n#ifdef VERTEX\nvoid main(){}\n#endif\n#ifdef FRAGMENT\nvoid main(){}\n#endif";
        byte[] raw = BuildMinimalUnity53ShaderObject(combinedGlsl);
        UnityVersion.TryParse("5.3.1f1", out UnityVersion ver);

        var parser = new ShaderParser();
        ParsedShader result = parser.ParseFromBinary(raw, ver, "combined.assets");

        Assert.Equal(ShaderStatus.Ok, result.Status);
        Assert.Equal(2, result.Variants.Count);
        Assert.Contains(result.Variants, v => v.Stage == ShaderStage.Vertex && v.IsCombinedStagePayload && v.RawBlob.Length > 0);
        Assert.Contains(result.Variants, v => v.Stage == ShaderStage.Fragment && v.IsCombinedStagePayload && v.RawBlob.Length > 0);
    }

    [Fact]
    public void ParseFromBinary_EmptyObjectBytes_ReturnsSkippedEmptyObject()
    {
        UnityVersion.TryParse("2018.4.36f1", out UnityVersion ver);
        var parser = new ShaderParser();

        ParsedShader result = parser.ParseFromBinary(Array.Empty<byte>(), ver, "empty.assets");

        Assert.Equal(ShaderStatus.Skipped, result.Status);
        Assert.Equal("Skipped (empty object)", result.FailureReason);
    }

    [Fact]
    public void ParseFromBinary_Unity53EmptyCompressedBlob_ReturnsOkWithNoCodeNote()
    {
        byte[] raw = BuildUnity53EmptyCompressedBlobShaderObject();
        UnityVersion.TryParse("5.3.1f1", out UnityVersion ver);
        var parser = new ShaderParser();

        ParsedShader result = parser.ParseFromBinary(raw, ver, "nocode.assets");

        Assert.Equal(ShaderStatus.Ok, result.Status);
        Assert.Contains(result.Warnings, w => w.Contains("No code in this entry", StringComparison.Ordinal));
    }

    [Fact]
    public void ParseFromBinary_Unity6000_3_With24ByteTrailer_ReturnsOkWithUnparsedTrailerAndWarning()
    {
        byte[] baseObj = BuildMinimalUnity6000ShaderObject();
        byte[] trailer = Enumerable.Range(0, 24).Select(i => (byte)(0xA0 + i)).ToArray();
        byte[] with24 = [.. baseObj, .. trailer];
        byte[] with28 = [.. baseObj, .. trailer, 0x01, 0x02, 0x03, 0x04];
        UnityVersion.TryParse("6000.3.29f1", out UnityVersion ver);
        var parser = new ShaderParser();

        ParsedShader okResult = parser.ParseFromBinary(with24, ver, "u6.assets");
        Assert.Equal(ShaderStatus.Ok, okResult.Status);
        Assert.Equal(trailer, okResult.UnparsedTrailer);
        Assert.Contains(okResult.Warnings, w => w.Contains("24-byte trailer", StringComparison.OrdinalIgnoreCase));

        ParsedShader failResult = parser.ParseFromBinary(with28, ver, "u6.assets");
        Assert.Equal(ShaderStatus.Failed, failResult.Status);
        Assert.Equal("Shader.EndOfObject", failResult.FailingField);
    }

    [Theory]
    [InlineData("6000.6.12f1")]
    [InlineData("6000.7.0f1")]
    [InlineData("7000.0.0a23")]
    public void ParseFromBinary_Unity6000_6_And_7000_ReturnsUnsupportedPreRelease(string verStr)
    {
        UnityVersion.TryParse(verStr, out UnityVersion ver);
        var parser = new ShaderParser();

        ParsedShader result = parser.ParseFromBinary([0x01, 0x02, 0x03, 0x04], ver, "prerelease.assets");

        Assert.Equal(ShaderStatus.Unsupported, result.Status);
        Assert.Contains("Unsupported Unity version (pre-release)", result.FailureReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BundleLoader_UnsupportedContainers_ReportsUnsupportedContainerReason()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"sr_unsup_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string webGlFile = Path.Combine(tempDir, "build.data.unityweb");
            await File.WriteAllBytesAsync(webGlFile, Encoding.ASCII.GetBytes("UnityWebData1.0\0dummy"));

            string webPlayerFile = Path.Combine(tempDir, "webplayer.unity3d");
            await File.WriteAllBytesAsync(webPlayerFile, Encoding.ASCII.GetBytes("UnityWeb\0\0\0\x03" + "3.x.x\0"));

            var loader = new BundleLoader(classDataTpkPath: string.Empty);
            IReadOnlyList<LoadedFileReport> reports = await loader.LoadDetailedAsync([tempDir]);

            Assert.Equal(2, reports.Count);
            Assert.All(reports, r =>
            {
                Assert.Null(r.Error);
                Assert.Contains("Unsupported container", r.UnsupportedContainerReason, StringComparison.Ordinal);
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    internal static byte[] BuildMinimalUnity53ShaderObject(string glslSource = "#version 100\nvoid main(){}")
    {
        // Build one SubProgram entry inside a decompressed ShaderSubProgramBlob
        byte[] glslCode = Encoding.ASCII.GetBytes(glslSource);
        byte[] subProgBytes;
        using (var spMs = new MemoryStream())
        using (var spBw = new BinaryWriter(spMs, Encoding.UTF8))
        {
            spBw.Write(201509030); // spVer 5.3
            spBw.Write(5);         // ShaderGpuProgramType53.GLES
            spBw.Write(1u);        // ALU
            spBw.Write(0u);        // TEX
            spBw.Write(0u);        // Flow
            spBw.Write(1);         // 1 global keyword
            WriteAlignedString(spBw, "DIRECTIONAL");
            spBw.Write(glslCode.Length);
            spBw.Write(glslCode);
            Align4(spBw);
            subProgBytes = spMs.ToArray();
        }

        // Directory (4 + 8 bytes) + SubProgram entry
        byte[] decompressedBlob;
        using (var blobMs = new MemoryStream())
        using (var blobBw = new BinaryWriter(blobMs))
        {
            blobBw.Write(1u);                 // entryCount
            blobBw.Write(12u);                // offset
            blobBw.Write((uint)subProgBytes.Length); // length
            blobBw.Write(subProgBytes);
            decompressedBlob = blobMs.ToArray();
        }

        // Encode as raw LZ4 literals-only block (len < 255 -> 0xF0 + (len - 15) + literals)
        byte[] compressedBlob = EncodeLz4LiteralsOnly(decompressedBlob);

        using var objMs = new MemoryStream();
        using var objBw = new BinaryWriter(objMs, Encoding.UTF8);
        WriteAlignedString(objBw, "HandFixture");
        WriteAlignedString(objBw, "Shader \"Custom/HandFixture\" { SubShader { Pass { Program \"vp\" { SubProgram \"gles \" { } } } } }");
        WriteAlignedString(objBw, string.Empty); // m_PathName
        objBw.Write((uint)decompressedBlob.Length);
        objBw.Write(compressedBlob.Length);
        objBw.Write(compressedBlob);
        Align4(objBw);
        objBw.Write(0); // m_Dependencies.Count
        objBw.Write((byte)1); // m_ShaderIsBaked
        Align4(objBw);
        return objMs.ToArray();
    }

    private static byte[] BuildUnity53EmptyCompressedBlobShaderObject()
    {
        using var objMs = new MemoryStream();
        using var objBw = new BinaryWriter(objMs, Encoding.UTF8);
        WriteAlignedString(objBw, "EmptyBlobFixture");
        WriteAlignedString(objBw, "Shader \"Custom/EmptyBlob\" { SubShader { Pass { Program \"vp\" { SubProgram \"gles \" { } } } } }");
        WriteAlignedString(objBw, string.Empty);
        objBw.Write(4u); // decompressedSize = 4, but compressedBlob length = 0
        objBw.Write(0);
        Align4(objBw);
        objBw.Write(0); // m_Dependencies.Count
        objBw.Write((byte)1); // m_ShaderIsBaked
        Align4(objBw);
        return objMs.ToArray();
    }

    private static byte[] BuildMinimalUnity6000ShaderObject()
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8);

        WriteAlignedString(bw, "Unity6TrailerFixture"); // Shader.m_Name

        // m_ParsedForm (SerializedShader for Unity 2021.2+ / 6000.0..6000.5)
        bw.Write(0); // m_PropInfo.m_Props.Count
        bw.Write(0); // m_SubShaders.Count
        bw.Write(0); // m_KeywordNames.Count
        bw.Write(0); // m_KeywordFlags.Count
        WriteAlignedString(bw, "Custom/Unity6TrailerFixture");
        WriteAlignedString(bw, string.Empty); // m_CustomEditorName
        WriteAlignedString(bw, string.Empty); // m_FallbackName
        bw.Write(0); // m_Dependencies.Count
        bw.Write(0); // m_CustomEditorForRenderPipelines.Count
        bw.Write((byte)0); // m_DisableNoSubshadersMessage
        Align4(bw);

        // Top-level Shader tables
        bw.Write(0); // platforms.Count
        bw.Write(0); // offsets.Count
        bw.Write(0); // compressedLengths.Count
        bw.Write(0); // decompressedLengths.Count
        bw.Write(0); // compressedBlob.Length
        bw.Write(0); // stageCounts.Count (2021.3+)
        bw.Write(0); // Shader.m_Dependencies.Count
        bw.Write(0); // Shader.m_NonModifiableTextures.Count (2017.1+)
        bw.Write((byte)1); // m_ShaderIsBaked
        Align4(bw);
        return ms.ToArray();
    }

    private static byte[] EncodeLz4LiteralsOnly(byte[] literals)
    {
        using var ms = new MemoryStream();
        if (literals.Length < 15)
        {
            ms.WriteByte((byte)(literals.Length << 4));
        }
        else
        {
            ms.WriteByte(0xF0);
            int rem = literals.Length - 15;
            while (rem >= 255)
            {
                ms.WriteByte(255);
                rem -= 255;
            }
            ms.WriteByte((byte)rem);
        }
        ms.Write(literals, 0, literals.Length);
        return ms.ToArray();
    }

    private static void WriteAlignedString(BinaryWriter bw, string value)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        bw.Write(utf8.Length);
        bw.Write(utf8);
        Align4(bw);
    }

    private static void Align4(BinaryWriter bw)
    {
        long rem = bw.BaseStream.Position & 3;
        if (rem != 0)
        {
            bw.Write(new byte[4 - rem]);
        }
    }
}
