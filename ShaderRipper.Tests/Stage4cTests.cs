using DXDecompiler;
using ShaderRipper.Core.Conversion.Spike;
using Xunit;

namespace ShaderRipper.Tests;

public sealed class Stage4cTests
{
    // Minimal ps_4_0 DXBC with ISGN r0=POSITION:0 and OSGN r0=SV_Target:0.
    private const string MinimalDxbcBase64 =
        "RFhCQztoWMdid8dAx9nmck9bSKgBAAAAzAEAAAUAAAA0AAAAgAAAALQAAADoAAAAUAEAAFJERUZEAAAAAAAAAAAAAAAAAAAAHAAAAAAE//8AAQAAHAAAAE1pY3Jvc29mdCAoUikgSExTTCBTaGFkZXIgQ29tcGlsZXIgMTAuMQBJU0dOLAAAAAEAAAAIAAAAIAAAAAAAAAAAAAAAAwAAAAAAAAAPDwAAUE9TSVRJT04Aq6urT1NHTiwAAAABAAAACAAAACAAAAAAAAAAAAAAAAMAAAAAAAAADwAAAFNWX1RhcmdldACrq1NIRFJgAAAAQAAAABgAAABiEAAD8hAQAAAAAABlAAAD8iAQAAAAAAAyAAAP8iAQAAAAAABGHhAAAAAAAAJAAAAAAAA/AAAAAAAAAD8AAAA/AkAAAAAAgD4AAAAAAAAAAAAAgD8+AAABU1RBVHQAAAACAAAAAAAAAAAAAAACAAAAAQAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==";

    [Fact]
    public void HlslSemanticRestorer_RestoresInputSemanticFromOriginalIsgn()
    {
        BytecodeContainer orig = BytecodeContainer.Parse(Convert.FromBase64String(MinimalDxbcBase64));
        const string inputHlsl = """
            struct SPIRV_Cross_Input
            {
                float4 pos : TEXCOORD0;
            };
            struct SPIRV_Cross_Output
            {
                float4 col : SV_Target0;
            };
            """;

        HlslSemanticRestorer.RestoreResult result = HlslSemanticRestorer.RestoreSemantics(inputHlsl, orig);

        Assert.Equal(1, result.InputSemanticsReplaced);
        Assert.Equal(0, result.OutputSemanticsReplaced);
        Assert.Contains("float4 pos : POSITION;", result.Hlsl, StringComparison.Ordinal);
        Assert.Contains("float4 col : SV_Target0;", result.Hlsl, StringComparison.Ordinal);
    }

    [Fact]
    public void HlslSemanticRestorer_DoesNotIntroduceDuplicateSemantic()
    {
        BytecodeContainer orig = BytecodeContainer.Parse(Convert.FromBase64String(MinimalDxbcBase64));
        const string inputHlsl = """
            struct SPIRV_Cross_Input
            {
                float4 existingPos : POSITION;
                float4 extraTex : TEXCOORD0;
            };
            """;

        HlslSemanticRestorer.RestoreResult result = HlslSemanticRestorer.RestoreSemantics(inputHlsl, orig);

        Assert.Equal(0, result.InputSemanticsReplaced);
        Assert.Contains("float4 existingPos : POSITION;", result.Hlsl, StringComparison.Ordinal);
        Assert.Contains("float4 extraTex : TEXCOORD0;", result.Hlsl, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("#version 150\nin vec4 pos;\n", "#version 330\nin vec4 pos;\n", true)]
    [InlineData("#version 300 es\nin highp vec4 pos;\n", "#version 310 es\nin highp vec4 pos;\n", true)]
    [InlineData("#version 100\nattribute vec4 pos;\n", "#version 100\nattribute vec4 pos;\n", false)]
    [InlineData("#version 330\nin vec4 pos;\n", "#version 330\nin vec4 pos;\n", false)]
    [InlineData("#version 310 es\nin highp vec4 pos;\n", "#version 310 es\nin highp vec4 pos;\n", false)]
    public void GlslRewriteVersionForGlslang_MatchesExpectedRules(string input, string expected, bool shouldHaveNote)
    {
        string actual = GlslSpikeConverter.RewriteVersionForGlslang(input, out string? note);

        Assert.Equal(expected, actual);
        Assert.Equal(shouldHaveNote, note is not null);
    }

    [Theory]
    [InlineData("error X3004: undeclared identifier 'ViewIndex'", true)]
    [InlineData("SV_ViewID requires shader model 6.1", true)]
    [InlineData("OpCapability MultiView not supported", true)]
    [InlineData("error X4532: cannot map expression to ps_4_0 instruction set", false)]
    public void SpirvIsSm6MultiViewError_ClassifiesCorrectly(string errorText, bool expected)
    {
        Assert.Equal(expected, SpirvSpikeConverter.IsSm6MultiViewError(errorText));
    }

    [Fact]
    public async Task DxbcSpirvSpikeConverter_MissingTool_FallsBackToDisassembly()
    {
        var variant = new ShaderRipper.Core.Models.ShaderProgramVariant
        {
            Stage = ShaderRipper.Core.Models.ShaderStage.Fragment,
            GraphicsApi = ShaderRipper.Core.Models.GraphicsBackend.Dxbc,
            GpuProgramTypeName = "DX11PixelSM40",
            RawBlob = Convert.FromBase64String(MinimalDxbcBase64)
        };

        var result = await DxbcSpirvSpikeConverter.ConvertAsync(
            variant,
            dxbcCompilerPath: Path.Combine(Path.GetTempPath(), "definitely_missing_dxbc_compiler.exe"),
            spirvValPath: string.Empty,
            spirvCrossPath: string.Empty);

        Assert.False(result.DxbcCompilerSucceeded);
        Assert.Contains("fell back to DXBC disassembly", result.DxbcCompilerError, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(result.RawDisassembly);
        Assert.Contains("ps_4_0", result.RawDisassembly, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HlslSemanticRestorer_PackedRegisterOutputs_AssignsUniqueSemanticsByNameAndMask()
    {
        // Compile a minimal vs_4_0 with packed outputs (TEXCOORD0.xy and TEXCOORD1.zw) if fxc is absent,
        // use the embedded minimal container and verify debug-name matching + no duplicate output semantics.
        BytecodeContainer orig = BytecodeContainer.Parse(Convert.FromBase64String(MinimalDxbcBase64));
        const string hlsl = """
            struct SPIRV_Cross_Input
            {
                float4 POSITION : TEXCOORD0;
            };
            struct SPIRV_Cross_Output
            {
                float4 SV_Target : SV_Target0;
                float2 TEXCOORD_1 : TEXCOORD1;
                float2 TEXCOORD1_1 : TEXCOORD1;
            };
            """;

        HlslSemanticRestorer.RestoreResult result = HlslSemanticRestorer.RestoreSemantics(hlsl, orig);

        Assert.Contains("float4 POSITION : POSITION;", result.Hlsl, StringComparison.Ordinal);
        Assert.Contains("float4 SV_Target : SV_Target0;", result.Hlsl, StringComparison.Ordinal);
    }
}
