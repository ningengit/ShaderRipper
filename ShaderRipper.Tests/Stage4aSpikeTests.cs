using System.Buffers.Binary;
using System.Text;
using ShaderRipper.Core.Configuration;
using ShaderRipper.Core.Conversion.Spike;
using ShaderRipper.Core.Models;
using Xunit;

namespace ShaderRipper.Tests;

public sealed class Stage4aSpikeTests
{
    [Fact]
    public void DxbcSpikeConverter_FindsMagicInFirst64BytesAndLogsPrefix()
    {
        byte[] blobV1 = new byte[70];
        blobV1[0] = 0x01;
        blobV1[1] = 0x00;
        Encoding.ASCII.GetBytes("DXBC").CopyTo(blobV1, 6);
        Assert.Equal(6, DxbcSpikeConverter.FindDxbcOffset(blobV1));

        byte[] blobV2 = new byte[80];
        blobV2[0] = 0x02;
        Encoding.ASCII.GetBytes("DXBC").CopyTo(blobV2, 38);
        Assert.Equal(38, DxbcSpikeConverter.FindDxbcOffset(blobV2));

        byte[] noMagic = new byte[128];
        Encoding.ASCII.GetBytes("DXBC").CopyTo(noMagic, 70);
        Assert.Equal(-1, DxbcSpikeConverter.FindDxbcOffset(noMagic));

        SpikePathResult missing = DxbcSpikeConverter.Convert(new ShaderProgramVariant
        {
            Stage = ShaderStage.Vertex,
            GraphicsApi = GraphicsBackend.Dxbc,
            RawBlob = noMagic,
            RawDisassembly = "// fallback"
        });
        Assert.False(missing.ConversionSucceeded);
        Assert.Contains("64 bytes", missing.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("// fallback", missing.RawDisassembly);
    }

    [Fact]
    public void GlslSpikeConverter_SplitsGles20VersionBeforeIfdef()
    {
        const string combined = """
            #version 100

            #ifdef VERTEX
            uniform vec4 u_Scale;
            #ifdef USE_FEATURE
            attribute vec4 in_POSITION0;
            #endif
            void main() { gl_Position = u_Scale; }
            #endif

            #ifdef FRAGMENT
            precision mediump float;
            void main() { gl_FragColor = vec4(1.0); }
            #endif
            """;

        Assert.True(GlslSpikeConverter.TrySplitStageGlsl(combined, ShaderStage.Vertex, out string vs, out string? vsErr), vsErr);
        string[] vsLines = vs.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("#version 100", vsLines[0]);
        Assert.Contains("#ifdef USE_FEATURE", vs);
        Assert.Contains("gl_Position = u_Scale;", vs);
        Assert.DoesNotContain("gl_FragColor", vs);

        Assert.True(GlslSpikeConverter.TrySplitStageGlsl(combined, ShaderStage.Fragment, out string fs, out string? fsErr), fsErr);
        string[] fsLines = fs.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("#version 100", fsLines[0]);
        Assert.Contains("gl_FragColor", fs);
        Assert.DoesNotContain("gl_Position", fs);
    }

    [Fact]
    public void GlslSpikeConverter_SplitsGles30AndGlCoreVersionInsideIfdef()
    {
        const string combined = """
            #ifdef VERTEX
            #version 300 es
            in vec4 in_POSITION0;
            void main() { gl_Position = in_POSITION0; }
            #endif

            #ifdef FRAGMENT
            #version 300 es
            precision highp float;
            layout(location = 0) out vec4 SV_Target0;
            void main() { SV_Target0 = vec4(1.0); }
            #endif
            """;

        Assert.True(GlslSpikeConverter.TrySplitStageGlsl(combined, ShaderStage.Fragment, out string fs, out string? err), err);
        string[] lines = fs.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("#version 300 es", lines[0]);
        Assert.Single(lines, l => l.StartsWith("#version", StringComparison.Ordinal));
        Assert.Contains("SV_Target0 = vec4(1.0);", fs);
        Assert.DoesNotContain("in_POSITION0", fs);
    }

    [Fact]
    public void SpirvSpikeConverter_SplitsFsBeforeVsContainerAndChecksBounds()
    {
        byte[] container = new byte[100];
        BinaryPrimitives.WriteUInt32LittleEndian(container.AsSpan(0, 4), 0x00000020u);
        // VS at offset 76, length 24; FS at offset 52, length 24 (matches real Unity ordering)
        BinaryPrimitives.WriteInt32LittleEndian(container.AsSpan(4, 4), 76);
        BinaryPrimitives.WriteInt32LittleEndian(container.AsSpan(8, 4), 24);
        BinaryPrimitives.WriteInt32LittleEndian(container.AsSpan(12, 4), 52);
        BinaryPrimitives.WriteInt32LittleEndian(container.AsSpan(16, 4), 24);
        container[52] = 0xAA;
        container[76] = 0xBB;

        Assert.True(SpirvSpikeConverter.TrySplitContainer(container, ShaderStage.Fragment, out byte[] fsSlice, out string dbg, out string? err), err);
        Assert.Equal(24, fsSlice.Length);
        Assert.Equal(0xAA, fsSlice[0]);
        Assert.Contains("flags=0x00000020", dbg);

        Assert.True(SpirvSpikeConverter.TrySplitContainer(container, ShaderStage.Vertex, out byte[] vsSlice, out _, out err), err);
        Assert.Equal(24, vsSlice.Length);
        Assert.Equal(0xBB, vsSlice[0]);

        Assert.False(SpirvSpikeConverter.TrySplitContainer(container, ShaderStage.Geometry, out _, out _, out _));
    }

    [Fact]
    public void FxcVerifier_ClassifiesErrorCodesCleanly()
    {
        Assert.Equal("X3004: undeclared identifier 'temp0'",
            FxcVerifier.ClassifyFxcError("foo.hlsl(12,5): error X3004: undeclared identifier 'temp0'"));
        Assert.Equal("timeout", FxcVerifier.ClassifyFxcError("", timedOut: true));
    }

    [SkippableFact]
    public void ToolchainExecutables_AreResolvableWhenConfigured()
    {
        TestDataConfig cfg = TestDataConfig.Load();
        string spirvCross = AppSettings.ResolvePath(AppSettings.DefaultSpirvCrossPath);
        string glslang = AppSettings.ResolvePath(AppSettings.DefaultGlslangValidatorPath);
        string spirvVal = AppSettings.ResolvePath(cfg.SpirvValPath);
        Skip.If(!OperatingSystem.IsWindows(), "fxc.exe verification is Windows-only.");
        string fxc = AppSettings.ResolveFxcPath(cfg.FxcPath);

        Skip.If(string.IsNullOrEmpty(fxc) || !File.Exists(fxc), "fxc.exe not found on this machine.");
        Assert.True(File.Exists(spirvCross), $"Missing spirv-cross at '{spirvCross}'");
        Assert.True(File.Exists(glslang), $"Missing glslangValidator at '{glslang}'");
        Assert.True(File.Exists(spirvVal), $"Missing spirv-val at '{spirvVal}'");
    }
}
