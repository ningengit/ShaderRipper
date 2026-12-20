using DXDecompiler;
using DXDecompiler.Chunks.Rdef;
using ShaderRipper.Core.Conversion;
using ShaderRipper.Core.Conversion.Spike;
using ShaderRipper.Core.Models;
using Xunit;
using UnityVersion = ShaderRipper.Core.Models.UnityVersion;

namespace ShaderRipper.Tests;

public sealed class Stage5bTests
{
    [Fact]
    public void NonDxbcSemanticRestorer_RestoresHlslccInputsAndInterpolators()
    {
        const string vsHlsl = """
            struct SPIRV_Cross_Input
            {
                float4 in_POSITION0 : TEXCOORD0;
                float4 in_COLOR0 : TEXCOORD1;
                float2 in_TEXCOORD0 : TEXCOORD2;
                float3 in_NORMAL0 : TEXCOORD3;
                float4 in_TANGENT0 : TEXCOORD4;
            };
            struct SPIRV_Cross_Output
            {
                float4 vs_COLOR0 : TEXCOORD0;
                float2 vs_TEXCOORD0 : TEXCOORD1;
                float4 gl_Position : SV_Position;
            };
            """;

        var res = HlslNonDxbcSemanticRestorer.RestoreSemantics(vsHlsl, ShaderStage.Vertex);
        Assert.Equal(0, res.UnresolvedCount);
        Assert.True(res.ResolvedCount >= 7);

        var inputs = HlslStructSemanticParser.ParseInputFields(res.Hlsl, isVertex: true);
        Assert.Equal("POSITION:0", inputs.Single(f => f.FieldName == "in_POSITION0").SemanticKey);
        Assert.Equal("COLOR:0", inputs.Single(f => f.FieldName == "in_COLOR0").SemanticKey);
        Assert.Equal("TEXCOORD:0", inputs.Single(f => f.FieldName == "in_TEXCOORD0").SemanticKey);
        Assert.Equal("NORMAL:0", inputs.Single(f => f.FieldName == "in_NORMAL0").SemanticKey);
        Assert.Equal("TANGENT:0", inputs.Single(f => f.FieldName == "in_TANGENT0").SemanticKey);

        var outputs = HlslStructSemanticParser.ParseOutputFields(res.Hlsl, isVertex: true);
        Assert.Equal("COLOR:0", outputs.Single(f => f.FieldName == "vs_COLOR0").SemanticKey);
        Assert.Equal("TEXCOORD:0", outputs.Single(f => f.FieldName == "vs_TEXCOORD0").SemanticKey);
        Assert.Equal("SV_POSITION:0", outputs.Single(f => f.FieldName == "gl_Position").SemanticKey);
    }

    [Fact]
    public void NonDxbcSemanticRestorer_RestoresBuiltins_AndFlagsUnresolvedSpirvFields()
    {
        const string fsHlsl = """
            struct SPIRV_Cross_Input
            {
                float4 gl_FragCoord : SV_Position;
                bool gl_FrontFacing : SV_IsFrontFace;
                uint gl_VertexID : TEXCOORD0;
                uint gl_InstanceID : TEXCOORD1;
                float4 _11 : TEXCOORD2;
            };
            struct SPIRV_Cross_Output
            {
                float gl_FragDepth : SV_Depth;
                float4 SV_Target0 : SV_Target0;
            };
            """;

        var res = HlslNonDxbcSemanticRestorer.RestoreSemantics(fsHlsl, ShaderStage.Fragment);
        Assert.Equal(1, res.UnresolvedCount);
        Assert.Contains("float4 _11 : TEXCOORD2; // semantics unresolved", res.Hlsl);

        var inputs = HlslStructSemanticParser.ParseInputFields(res.Hlsl, isVertex: false);
        Assert.Equal("SV_POSITION:0", inputs.Single(f => f.FieldName == "gl_FragCoord").SemanticKey);
        Assert.Equal("SV_ISFRONTFACE:0", inputs.Single(f => f.FieldName == "gl_FrontFacing").SemanticKey);
        Assert.Equal("SV_VERTEXID:0", inputs.Single(f => f.FieldName == "gl_VertexID").SemanticKey);
        Assert.Equal("SV_INSTANCEID:0", inputs.Single(f => f.FieldName == "gl_InstanceID").SemanticKey);
        Assert.True(inputs.Single(f => f.FieldName == "_11").IsUnresolved);

        var outputs = HlslStructSemanticParser.ParseOutputFields(res.Hlsl, isVertex: false);
        Assert.Equal("SV_DEPTH:0", outputs.Single(f => f.FieldName == "gl_FragDepth").SemanticKey);
        Assert.Equal("SV_TARGET:0", outputs.Single(f => f.FieldName == "SV_Target0").SemanticKey);
    }

    [Fact]
    public void NonDxbcSemanticRestorer_GuardsAgainstDuplicateNonTexcoordSemantics()
    {
        const string vsHlsl = """
            struct SPIRV_Cross_Input
            {
                float4 in_POSITION0 : POSITION0;
                float4 in_POSITION0_alt : TEXCOORD0;
            };
            """;

        // Second field encodes POSITION0 via prefix stripping only if exact match; ensure duplicate POSITION0 is never emitted.
        const string dupHlsl = """
            struct SPIRV_Cross_Input
            {
                float4 a : POSITION0;
                float4 in_POSITION0 : TEXCOORD0;
            };
            """;

        var res = HlslNonDxbcSemanticRestorer.RestoreSemantics(dupHlsl, ShaderStage.Vertex);
        var inputs = HlslStructSemanticParser.ParseInputFields(res.Hlsl, isVertex: true);
        Assert.Single(inputs, f => f.SemanticKey == "POSITION:0");
        Assert.Equal("TEXCOORD:0", inputs.Single(f => f.FieldName == "in_POSITION0").SemanticKey);

        // Ensure unused fixture does not fail
        Assert.NotNull(HlslNonDxbcSemanticRestorer.RestoreSemantics(vsHlsl, ShaderStage.Vertex));
    }

    [Fact]
    public void DxbcNameRestorer_PreservesNamedCbuffer_AndEmitsGlobalsAsLooseUniformsWithArrayCursorAndPadSuffix()
    {
        const string hlsl = """
            cbuffer _10_12 : register(b0)
            {
                float4 cb0_m0 : packoffset(c0);
                float cb0_m1 : packoffset(c1);
                float cb0_m2[2] : packoffset(c2);
                float4 cb0_m4 : packoffset(c4);
                float4 cb0_m5 : packoffset(c5);
                float4 cb0_m6 : packoffset(c6);
                float4 cb0_m7 : packoffset(c7);
                float4 cb0_m8 : packoffset(c8);
            };
            cbuffer _20_22 : register(b1)
            {
                float4 cb1_m0 : packoffset(c0);
                float4 cb1_m1 : packoffset(c1);
            };
            Texture2D<float4> _t0 : register(t0);
            SamplerState _s0 : register(s0);
            float4 main() : SV_Target0
            {
                float4 a = mul(cb0_m4, cb0_m0) + cb0_m5 + cb0_m6 + cb0_m7;
                float4 b = cb0_m8 + cb0_m1 + cb0_m2[1] + cb1_m0 + cb1_m1;
                return a + b + _t0.Sample(_s0, float2(0.0, 0.0));
            }
            """;

        var globals = new ShaderConstantBuffer(
            "$Globals", 0, 144, false,
            MatrixParams: [new ShaderMatrixParam("_MyMatrix", 0, 64, 1, 0, 4)],
            VectorParams:
            [
                new ShaderVectorParam("_Tint", 0, 0, 1, 0, 4),
                new ShaderVectorParam("_Scale", 0, 16, 1, 0, 1),
                new ShaderVectorParam("_Offsets", 0, 32, 2, 0, 1),
                // byte 128 intentionally has wrong dim (2 instead of 4) -> must NOT rename
                new ShaderVectorParam("_Mismatched", 0, 128, 1, 0, 2)
            ],
            StructParams: []);

        var perMat = new ShaderConstantBuffer(
            "UnityPerMaterial", 0, 32, false,
            MatrixParams: [],
            VectorParams:
            [
                new ShaderVectorParam("_BaseColor", 0, 0, 1, 0, 4),
                new ShaderVectorParam("_SplitHalf", 0, 16, 1, 0, 2)
            ],
            StructParams: []);

        var parameters = new ShaderProgramParameters(
            VectorParams: [],
            MatrixParams: [],
            TextureParams: [new ShaderTextureParam("_MainTex", 0, 0, 0, false, 2)],
            BufferParams: [],
            ConstantBuffers: [globals, perMat],
            ConstantBufferBindings:
            [
                new ShaderConstantBufferBinding("$Globals", 0, 0, 1),
                new ShaderConstantBufferBinding("UnityPerMaterial", 0, 1, 1)
            ],
            UavParams: [],
            Samplers: []);

        var res = DxbcNameRestorer.RestoreNames(hlsl, parameters);
        Assert.Equal(2, res.CbuffersRenamed);
        Assert.Equal(1, res.MatricesRenamed);
        Assert.Equal(1, res.TexturesRenamed);
        Assert.Equal(1, res.SamplersRenamed);

        // $Globals must NOT be emitted as "cbuffer $Globals"
        Assert.DoesNotContain("cbuffer $Globals", res.Hlsl);
        Assert.Contains("float4 _Tint;", res.Hlsl);
        Assert.Contains("float _Scale;", res.Hlsl);
        Assert.Contains("float _Offsets[2];", res.Hlsl);
        // Array of 2 floats uses 16-byte stride -> cursor moves from 32 + 16 + 4 = 52 -> pad uint3 (12 bytes) to 64
        Assert.Contains("_sr_pad_0_52_u3", res.Hlsl);
        Assert.Contains("row_major float4x4 _MyMatrix;", res.Hlsl);
        Assert.Contains("_MyMatrix[0]", res.Hlsl);
        Assert.Contains("_MyMatrix[3]", res.Hlsl);
        // Mismatched dim kept generic with comment
        Assert.Contains("float4 cb0_m8;", res.Hlsl);
        Assert.Contains("// cb0_m8 = _Mismatched (float2 @ byte 128)", res.Hlsl);

        // UnityPerMaterial preserves exact cbuffer name and packoffset
        Assert.Contains("cbuffer UnityPerMaterial : register(b1)", res.Hlsl);
        Assert.Contains("float4 _BaseColor : packoffset(c0);", res.Hlsl);
        Assert.Contains("float4 cb1_m1 : packoffset(c1);", res.Hlsl);
        Assert.Contains("// cb1_m1 = _SplitHalf (float2 @ byte 16)", res.Hlsl);

        // Texture & linked sampler renamed
        Assert.Contains("Texture2D<float4> _MainTex : register(t0);", res.Hlsl);
        Assert.Contains("SamplerState sampler_MainTex : register(s0);", res.Hlsl);
    }

    [Fact]
    public void DxbcNameRestorer_MatrixSplit_FallsBackToGenericWithComment()
    {
        const string hlsl = """
            cbuffer _10_12 : register(b0)
            {
                float4 cb0_m0 : packoffset(c0);
                float2 cb0_m1 : packoffset(c1);
                float4 cb0_m2 : packoffset(c2);
                float4 cb0_m3 : packoffset(c3);
            };
            float4 main() : SV_Target0
            {
                return cb0_m0 + float4(cb0_m1, 0, 0) + cb0_m2 + cb0_m3;
            }
            """;

        var parameters = new ShaderProgramParameters(
            [], [], [], [],
            [new ShaderConstantBuffer("UnityPerDraw", 0, 64, false, [new ShaderMatrixParam("_ObjToWorld", 0, 0, 1, 0, 4)], [], [])],
            [new ShaderConstantBufferBinding("UnityPerDraw", 0, 0, 1)],
            [], []);

        var res = DxbcNameRestorer.RestoreNames(hlsl, parameters);
        Assert.Equal(0, res.MatricesRenamed);
        Assert.Contains("cb0_m0..cb0_m3 = _ObjToWorld (float4x4 @ byte 0; layout mismatch/split)", res.Hlsl);
        Assert.Contains("float4 cb0_m0 : packoffset(c0);", res.Hlsl);
    }

    [SkippableFact]
    public async Task DxbcNameRestorer_FxcRdefMatchesExpectedLayout_WhenFxcAvailable()
    {
        Skip.If(!OperatingSystem.IsWindows(), "fxc.exe verification is Windows-only.");
        var cfg = TestDataConfig.Load();
        string? fxcPath = cfg?.FxcPath;
        Skip.If(string.IsNullOrWhiteSpace(fxcPath) || !File.Exists(fxcPath), "fxc.exe not found on this machine.");

        const string hlsl = """
            cbuffer _10_12 : register(b0)
            {
                float4 cb0_m0 : packoffset(c0);
                float4 cb0_m1 : packoffset(c1);
                float4 cb0_m2 : packoffset(c2);
                float4 cb0_m3 : packoffset(c3);
                float4 cb0_m4 : packoffset(c4);
            };
            cbuffer _20_22 : register(b1)
            {
                float4 cb1_m0 : packoffset(c0);
            };
            Texture2D<float4> _t0 : register(t0);
            SamplerState _s0 : register(s0);
            float4 main() : SV_Target0
            {
                float4 p = cb0_m0 + cb0_m1 + cb0_m2 + cb0_m3 + cb0_m4 + cb1_m0;
                return p + _t0.Sample(_s0, float2(0.5, 0.5));
            }
            """;

        var parameters = new ShaderProgramParameters(
            [], [],
            [new ShaderTextureParam("_MainTex", 0, 0, 0, false, 2)],
            [],
            [
                new ShaderConstantBuffer("$Globals", 0, 80, false,
                    [new ShaderMatrixParam("_TestMat", 0, 0, 1, 0, 4)],
                    [new ShaderVectorParam("_Color", 0, 64, 1, 0, 4)],
                    []),
                new ShaderConstantBuffer("UnityPerMaterial", 0, 16, false, [],
                    [new ShaderVectorParam("_BaseColor", 0, 0, 1, 0, 4)],
                    [])
            ],
            [
                new ShaderConstantBufferBinding("$Globals", 0, 0, 1),
                new ShaderConstantBufferBinding("UnityPerMaterial", 0, 1, 1)
            ],
            [], []);

        var restored = DxbcNameRestorer.RestoreNames(hlsl, parameters);
        FxcCompileResult fxc = await FxcVerifier.CompileAsync(fxcPath, restored.Hlsl, "ps_5_0", "main");
        Assert.True(fxc.Succeeded, fxc.StdErr);
        Assert.NotNull(fxc.CompiledDxbc);

        var rdef = BytecodeContainer.Parse(fxc.CompiledDxbc!).ResourceDefinition!;
        var globalsCb = rdef.ConstantBuffers.Single(c => c.Name == "$Globals");
        var matVar = globalsCb.Variables.Single(v => v.Name == "_TestMat");
        Assert.Equal(0u, matVar.StartOffset);
        Assert.Equal(64u, matVar.Size);
        var colVar = globalsCb.Variables.Single(v => v.Name == "_Color");
        Assert.Equal(64u, colVar.StartOffset);
        Assert.Equal(16u, colVar.Size);

        var perMatCb = rdef.ConstantBuffers.Single(c => c.Name == "UnityPerMaterial");
        Assert.Equal(16u, perMatCb.Variables.Single(v => v.Name == "_BaseColor").Size);

        Assert.Equal("_MainTex", rdef.ResourceBindings.Single(b => b.Type == ShaderInputType.Texture && b.BindPoint == 0).Name);
        Assert.Equal("sampler_MainTex", rdef.ResourceBindings.Single(b => b.Type == ShaderInputType.Sampler && b.BindPoint == 0).Name);
    }

    [Fact]
    public void ReadabilityTransforms_OffConservativeReadable_RespectDepthCap()
    {
        const string hlsl = """
            float4 main(float4 a : TEXCOORD0) : SV_Target0
            {
                precise float4 _1 = a + float4(1, 1, 1, 1);
                precise float4 _2 = _1 * float4(2, 2, 2, 2);
                precise float4 _3 = sin(_2);
                precise float4 _4 = cos(_3);
                precise float4 _5 = abs(_4);
                precise float4 _6 = sqrt(_5);
                return _6;
            }
            """;

        var (off, offNote) = ShaderRipper.Core.Conversion.HlslReadabilityTransforms.Apply(hlsl, ReadabilityMode.Off);
        Assert.Null(offNote);
        Assert.Contains("precise ", off);

        var (cons, consNote) = ShaderRipper.Core.Conversion.HlslReadabilityTransforms.Apply(hlsl, ReadabilityMode.Conservative);
        Assert.NotNull(consNote);
        Assert.DoesNotContain("precise ", cons);
        Assert.Contains("_1 =", cons);

        var (read, readNote) = ShaderRipper.Core.Conversion.HlslReadabilityTransforms.Apply(hlsl, ReadabilityMode.Readable, maxExpressionDepth: 4);
        Assert.NotNull(readNote);
        Assert.DoesNotContain("precise ", read);
        var mOff = ShaderRipper.Core.Conversion.HlslReadabilityTransforms.Measure(off);
        var mRead = ShaderRipper.Core.Conversion.HlslReadabilityTransforms.Measure(read);
        Assert.True(mRead.TempCount < mOff.TempCount, $"Expected fewer temps in Readable mode ({mRead.TempCount} vs {mOff.TempCount})");
        Assert.True(mRead.MaxExprNestingDepth <= 4, $"Expected nesting depth <= 4, got {mRead.MaxExprNestingDepth}");
    }

    [Fact]
    public void StageAssembler_HoistsSpirvCrossSpecConstantAboveCbuffer()
    {
        const string vsHlsl = """
            #ifndef SPIRV_CROSS_CONSTANT_ID_0
            #define SPIRV_CROSS_CONSTANT_ID_0 1
            #endif
            static const int _36 = SPIRV_CROSS_CONSTANT_ID_0;
            cbuffer _38_40 : register(b0)
            {
                float4 _40_m0[_36] : packoffset(c0);
            };
            struct SPIRV_Cross_Input { float4 pos : POSITION0; };
            struct SPIRV_Cross_Output { float4 gl_Position : SV_Position; };
            SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
            {
                SPIRV_Cross_Output o;
                o.gl_Position = stage_input.pos + _40_m0[0];
                return o;
            }
            """;

        var vs = new ConversionResult(vsHlsl, true, [], "", SourceBackend: GraphicsBackend.Spirv,
            Stage: ShaderStage.Vertex, ShaderProfile: "vs_5_0", Keywords: [], ConverterId: "spirv-cross", EntryPoint: "main");

        AssembledPassResult assembled = HlslStageAssembler.Assemble(
            vs, null, [], new UnityVersion(2022, 3, 62, 'f', 3, "2022.3.62f3"), "<default>", 1);

        int guardIdx = assembled.HlslProgramBody.IndexOf("SPIRV_CROSS_CONSTANT_ID_0", StringComparison.Ordinal);
        int constIdx = assembled.HlslProgramBody.IndexOf("static const int _36", StringComparison.Ordinal);
        int cbIdx = assembled.HlslProgramBody.IndexOf("cbuffer _38_40", StringComparison.Ordinal);

        Assert.True(guardIdx >= 0, "Expected spec constant guard in assembled HLSL.");
        Assert.True(constIdx > guardIdx, "Expected static const after guard.");
        Assert.True(cbIdx > constIdx, "Expected cbuffer after hoisted spec constant declaration.");
    }

    [Fact]
    public void GlslConverter_RewriteVersionForGlslang_InsertsPrecisionOnlyForEsFragmentMissingIt()
    {
        const string esFragMissing = """
            #version 300 es
            out vec4 color;
            void main() { color = vec4(1.0); }
            """;
        string r1 = GlslConverter.RewriteVersionForGlslang(esFragMissing, ShaderStage.Fragment, out string? n1);
        Assert.StartsWith("#version 310 es\nprecision highp float;\n", r1);
        Assert.NotNull(n1);
        Assert.Contains("precision highp float", n1);

        const string esFragMediump = """
            #version 300 es
            precision mediump float;
            out vec4 color;
            void main() { color = vec4(1.0); }
            """;
        string r2 = GlslConverter.RewriteVersionForGlslang(esFragMediump, ShaderStage.Fragment, out _);
        Assert.DoesNotContain("precision highp float;", r2);
        Assert.Contains("precision mediump float;", r2);

        const string esVert = """
            #version 300 es
            in vec4 pos;
            void main() { gl_Position = pos; }
            """;
        string r3 = GlslConverter.RewriteVersionForGlslang(esVert, ShaderStage.Vertex, out _);
        Assert.DoesNotContain("precision highp float;", r3);
    }

    [Fact]
    public void NonDxbcSemanticRestorer_UnresolvedTexcoord0_PreventsDuplicateFromRenamedField()
    {
        const string hlsl = """
            struct SPIRV_Cross_Output
            {
                float4 _11 : TEXCOORD0;
                float2 vs_TEXCOORD0 : TEXCOORD1;
                float4 gl_Position : SV_Position;
            };
            """;

        var res = HlslNonDxbcSemanticRestorer.RestoreSemantics(hlsl, ShaderStage.Vertex);
        var outputs = HlslStructSemanticParser.ParseOutputFields(res.Hlsl, isVertex: true);

        Assert.Single(outputs, f => f.SemanticKey == "TEXCOORD:0");
        Assert.Single(outputs, f => f.SemanticKey == "TEXCOORD:1");
        Assert.True(outputs.Single(f => f.FieldName == "_11").IsUnresolved);
        Assert.True(outputs.Single(f => f.FieldName == "vs_TEXCOORD0").IsUnresolved);
        Assert.Equal(2, res.UnresolvedCount);
    }

    [Fact]
    public void StageAssembler_DisambiguatesCollidingCbufferMembersAndDuplicateTextureNamesAcrossRegisters()
    {
        const string vsHlsl = """
            cbuffer UnityPerDraw : register(b1)
            {
                float4 cb1_m0 : packoffset(c0);
                float4 _VsUnique : packoffset(c1);
            };
            Texture2D<float4> _ShaderInfoTex : register(t0);
            struct SPIRV_Cross_Input { float4 pos : POSITION; };
            struct SPIRV_Cross_Output { float4 gl_Position : SV_Position; };
            SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
            {
                SPIRV_Cross_Output o;
                o.gl_Position = stage_input.pos + cb1_m0 + _VsUnique + _ShaderInfoTex.Load(int3(0, 0, 0));
                return o;
            }
            """;

        const string fsHlsl = """
            cbuffer UnityPerCamera : register(b1)
            {
                float4 cb1_m0 : packoffset(c0);
                float4 _FsUnique : packoffset(c1);
            };
            Texture2D<float4> _MainTex : register(t0);
            Texture2D<float4> _ShaderInfoTex : register(t1);
            struct SPIRV_Cross_Input { float4 pos : SV_Position; };
            struct SPIRV_Cross_Output { float4 col : SV_Target0; };
            SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
            {
                SPIRV_Cross_Output o;
                o.col = cb1_m0 + _FsUnique + _MainTex.Load(int3(0, 0, 0)) + _ShaderInfoTex.Load(int3(0, 0, 0));
                return o;
            }
            """;

        var vs = new ConversionResult(vsHlsl, true, [], "", SourceBackend: GraphicsBackend.Dxbc,
            Stage: ShaderStage.Vertex, ShaderProfile: "vs_4_0", Keywords: [], ConverterId: "dxbc-spirv", EntryPoint: "main");
        var fs = new ConversionResult(fsHlsl, true, [], "", SourceBackend: GraphicsBackend.Dxbc,
            Stage: ShaderStage.Fragment, ShaderProfile: "ps_4_0", Keywords: [], ConverterId: "dxbc-spirv", EntryPoint: "main");

        AssembledPassResult assembled = HlslStageAssembler.Assemble(
            vs, fs, [], new UnityVersion(2022, 3, 62, 'f', 3, "2022.3.62f3"), "<default>", 1);

        Assert.Contains("cbuffer UnityPerDraw : register(b1)", assembled.HlslProgramBody);
        Assert.Contains("cbuffer UnityPerCamera : register(b1)", assembled.HlslProgramBody);
        Assert.Contains("float4 vs_cb1_m0 : packoffset(c0);", assembled.HlslProgramBody);
        Assert.Contains("float4 fs_cb1_m0 : packoffset(c0);", assembled.HlslProgramBody);
        Assert.Contains("float4 _VsUnique : packoffset(c1);", assembled.HlslProgramBody);
        Assert.Contains("float4 _FsUnique : packoffset(c1);", assembled.HlslProgramBody);
        Assert.Contains("Texture2D<float4> _ShaderInfoTex : register(t0);", assembled.HlslProgramBody);
        Assert.Contains("Texture2D<float4> fs__ShaderInfoTex : register(t1);", assembled.HlslProgramBody);
        Assert.Contains("fs__ShaderInfoTex.Load", assembled.HlslProgramBody);
    }
}
