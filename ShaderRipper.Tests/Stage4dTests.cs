using ShaderRipper.Core.Conversion.Spike;
using Xunit;

namespace ShaderRipper.Tests;

public sealed class Stage4dTests
{
    [Fact]
    public void HlslReadabilityTransforms_Measure_CountsLinesTempsAndNestingDepth()
    {
        const string hlsl = """
            void main()
            {
                float _10 = (a + (b * c));
                float _11 = _10 + 1.0f;
            }
            """;

        HlslReadabilityTransforms.ReadabilityMetrics m = HlslReadabilityTransforms.Measure(hlsl);

        Assert.Equal(5, m.LineCount);
        Assert.Equal(2, m.TempCount);
        Assert.Equal(2, m.MaxExprNestingDepth);
    }

    [Fact]
    public void HlslReadabilityTransforms_StripPrecise_RemovesQualifierOnly()
    {
        const string hlsl = "    precise float _10 = a * b;\n    float _11 = _10;";
        string result = HlslReadabilityTransforms.StripPrecise(hlsl);

        Assert.Equal("    float _10 = a * b;\n    float _11 = _10;", result);
    }

    [Fact]
    public void HlslReadabilityTransforms_InlineSingleUseTemps_InlinesSafeStraightLineChain()
    {
        const string hlsl = """
            void main()
            {
                float _10 = a * b;
                float _11 = _10 + c;
                outVal = _11;
            }
            """;

        string result = HlslReadabilityTransforms.InlineSingleUseTemps(hlsl);

        Assert.DoesNotContain("_10", result, StringComparison.Ordinal);
        Assert.DoesNotContain("_11", result, StringComparison.Ordinal);
        Assert.Contains("outVal = ((a * b) + c);", result, StringComparison.Ordinal);
    }

    [Fact]
    public void HlslReadabilityTransforms_InlineSingleUseTemps_RefusesUnsafeCases()
    {
        // Multi-use temp
        const string multiUse = """
            void main()
            {
                float _10 = a * b;
                outA = _10 + 1.0f;
                outB = _10 + 2.0f;
            }
            """;
        Assert.Contains("float _10 = a * b;", HlslReadabilityTransforms.InlineSingleUseTemps(multiUse), StringComparison.Ordinal);

        // Texture sample / derivative side effect
        const string sampleExpr = """
            void main()
            {
                float4 _10 = t0.Sample(s0, uv);
                outA = _10;
            }
            """;
        Assert.Contains("float4 _10 = t0.Sample(s0, uv);", HlslReadabilityTransforms.InlineSingleUseTemps(sampleExpr), StringComparison.Ordinal);

        const string derivExpr = """
            void main()
            {
                float _10 = ddx(uv.x);
                outA = _10;
            }
            """;
        Assert.Contains("float _10 = ddx(uv.x);", HlslReadabilityTransforms.InlineSingleUseTemps(derivExpr), StringComparison.Ordinal);

        // Intervening write to read variable
        const string writeBetween = """
            void main()
            {
                float _10 = a + 1.0f;
                a = 2.0f;
                outA = _10;
            }
            """;
        Assert.Contains("float _10 = a + 1.0f;", HlslReadabilityTransforms.InlineSingleUseTemps(writeBetween), StringComparison.Ordinal);

        // Control-flow boundary between declaration and use
        const string controlFlow = """
            void main()
            {
                float _10 = a + 1.0f;
                if (flag)
                {
                    outA = _10;
                }
            }
            """;
        Assert.Contains("float _10 = a + 1.0f;", HlslReadabilityTransforms.InlineSingleUseTemps(controlFlow), StringComparison.Ordinal);
    }

    [Fact]
    public void ParameterBlobParser_ParsesVerified2021_2ConstantBuffersAndBindings()
    {
        // Minimal fixture matching verified Unity 2022.3 ParameterBlob layout (magic 202012090):
        // 1 CB ("UnityPerDraw", size 0xB0, 1 matrix member "unity_ObjectToWorld" at offset 0, 0 structs)
        // 2 bindings: CB "UnityPerDraw" (kind=1, slot=1, arr=0) and Texture "_MainTex" (kind=0, slot=0, samp=0, dim=2)
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        void WriteStr(string s)
        {
            byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(s);
            bw.Write(utf8.Length);
            bw.Write(utf8);
            int rem = utf8.Length & 3;
            if (rem != 0) bw.Write(new byte[4 - rem]);
        }

        bw.Write(202012090); // magic
        bw.Write(2u);        // cbCountPlusOne (1 CB)
        bw.Write(0u); bw.Write(0u); bw.Write(0u); bw.Write(0u); // 4 zero header words
        WriteStr("UnityPerDraw");
        bw.Write(0xB0);      // size
        bw.Write(1);         // memberCount
        WriteStr("unity_ObjectToWorld");
        bw.Write(0); bw.Write(4); bw.Write(4); bw.Write(1); bw.Write(0); bw.Write(0); // matrix 4x4 @ offset 0
        bw.Write(0);         // structCount
        bw.Write(2);         // bindingCount
        WriteStr("UnityPerDraw");
        bw.Write(1); bw.Write(1); bw.Write(0);
        WriteStr("_MainTex");
        bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(2);

        bool ok = ShaderRipper.Core.Parsing.ShaderSubProgramBlobParser.TryParseParameterBlob(
            ms.ToArray(), out var parsed, out string? note);

        Assert.True(ok, note);
        Assert.NotNull(parsed);
        var cb = Assert.Single(parsed!.ConstantBuffers);
        Assert.Equal("UnityPerDraw", cb.Name);
        Assert.Equal(0xB0, cb.SizeBytes);
        var mat = Assert.Single(cb.MatrixParams);
        Assert.Equal("unity_ObjectToWorld", mat.Name);
        Assert.Equal(0, mat.ByteOffset);
        var cbb = Assert.Single(parsed.ConstantBufferBindings);
        Assert.Equal("UnityPerDraw", cbb.Name);
        Assert.Equal(1, cbb.BindIndex);
        var tex = Assert.Single(parsed.TextureParams);
        Assert.Equal("_MainTex", tex.Name);
        Assert.Equal(0, tex.BindIndex);
    }

    [Fact]
    public void GlslRewriteVersionForGlslang_UpgradesTo430WhenUniformLocationLayoutPresent()
    {
        const string input = "#version 150\nlayout(location = 0) uniform vec4 _Color;\nvoid main() {}\n";
        string output = GlslSpikeConverter.RewriteVersionForGlslang(input, out string? note);

        Assert.StartsWith("#version 430\n", output, StringComparison.Ordinal);
        Assert.NotNull(note);
        Assert.Contains("430", note, StringComparison.Ordinal);
    }

    [Fact]
    public void MetalSpikeConverter_PreservesMslTextAsCommentAndRejectsBinaryMtlb()
    {
        const string msl = "#include <metal_stdlib>\nusing namespace metal;\nfragment float4 xlatMtlMain() { /* inner */ return float4(1.0); }";
        var textVar = new ShaderRipper.Core.Models.ShaderProgramVariant
        {
            Stage = ShaderRipper.Core.Models.ShaderStage.Fragment,
            GraphicsApi = ShaderRipper.Core.Models.GraphicsBackend.Metal,
            RawBlob = System.Text.Encoding.UTF8.GetBytes(msl)
        };

        SpikePathResult textRes = MetalSpikeConverter.Convert(textVar);
        Assert.True(textRes.ConversionSucceeded);
        Assert.StartsWith("// Metal Shading Language", textRes.Hlsl, StringComparison.Ordinal);
        Assert.Contains("/*", textRes.Hlsl, StringComparison.Ordinal);
        Assert.Contains("xlatMtlMain", textRes.Hlsl, StringComparison.Ordinal);

        var binVar = new ShaderRipper.Core.Models.ShaderProgramVariant
        {
            Stage = ShaderRipper.Core.Models.ShaderStage.Fragment,
            GraphicsApi = ShaderRipper.Core.Models.GraphicsBackend.Metal,
            RawBlob = [ (byte)'M', (byte)'T', (byte)'L', (byte)'B', 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08 ]
        };

        SpikePathResult binRes = MetalSpikeConverter.Convert(binVar);
        Assert.False(binRes.ConversionSucceeded);
        Assert.Contains("unsupported", binRes.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }
}
