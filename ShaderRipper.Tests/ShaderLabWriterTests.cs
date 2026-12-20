using ShaderRipper.Core.Export;
using ShaderRipper.Core.Models;
using ShaderRipper.Core.Parsing;
using Xunit;

namespace ShaderRipper.Tests;

public sealed class ShaderLabWriterTests
{
    private readonly ShaderLabWriter _writer = new();

    [Fact]
    public void Write_Properties_CoversAllTypesAndSerializedPropertyFlags_Golden()
    {
        var shader = new ParsedShader
        {
            Name = "Tests/AllProperties",
            Status = ShaderStatus.Ok,
            Properties =
            [
                new ShaderProperty("_Color", "Main Color", "Color", "(1,0.5,0.25,1)", [],
                    (uint)(SerializedPropertyFlags.HDR | SerializedPropertyFlags.MainColor)),
                new ShaderProperty("_Vec", "Offset Vector", "Vector", "(0,1,2,3)", [],
                    (uint)SerializedPropertyFlags.HideInInspector),
                new ShaderProperty("_ToggleVal", "Enable Fancy", "Float", "0", ["Toggle(ENABLE_FANCY)", "HideInInspector"]),
                new ShaderProperty("_Cutoff", "Alpha Cutoff", "Range(0, 1)", "0.5", ["Header(Tuning)"]),
                new ShaderProperty("_Mode", "Blend Mode", "Int", "2", []),
                new ShaderProperty("_MainTex", "Albedo", "2D", "\"white\" {}", ["HDR"],
                    (uint)(SerializedPropertyFlags.NoScaleOffset | SerializedPropertyFlags.MainTexture | SerializedPropertyFlags.HDR)),
                new ShaderProperty("_BumpMap", "Normal Map", "3D", "\"bump\" {}", [],
                    (uint)SerializedPropertyFlags.Normal),
                new ShaderProperty("_CubeMap", "Reflection", "Cube", "\"\" {}", [],
                    (uint)SerializedPropertyFlags.Gamma),
                new ShaderProperty("_TexArr", "Array", "2DArray", "\"\" {}", [],
                    (uint)SerializedPropertyFlags.PerRendererData),
                new ShaderProperty("_CubeArr", "Cube Array", "CubeArray", "\"\" {}", [],
                    (uint)SerializedPropertyFlags.NonModifiableTextureData),
                new ShaderProperty("_AnyTex", "Any Tex", "any", "\"gray\" {}", [])
            ]
        };

        string result = _writer.Write(shader);

        const string expected = """
            // Reconstructed by ShaderRipper - functionally equivalent, original names/comments are lost
            // Origin: likely Unknown (Low confidence)
            Shader "Tests/AllProperties"
            {
                Properties
                {
                    [HDR] [MainColor] _Color ("Main Color", Color) = (1,0.5,0.25,1)
                    [HideInInspector] _Vec ("Offset Vector", Vector) = (0,1,2,3)
                    [Toggle(ENABLE_FANCY)] [HideInInspector] _ToggleVal ("Enable Fancy", Float) = 0
                    [Header(Tuning)] _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5
                    _Mode ("Blend Mode", Int) = 2
                    [NoScaleOffset] [HDR] [MainTexture] _MainTex ("Albedo", 2D) = "white" {}
                    [Normal] _BumpMap ("Normal Map", 3D) = "bump" {}
                    [Gamma] _CubeMap ("Reflection", Cube) = "" {}
                    [PerRendererData] _TexArr ("Array", 2DArray) = "" {}
                    [NonModifiableTextureData] _CubeArr ("Cube Array", CubeArray) = "" {}
                    _AnyTex ("Any Tex", any) = "gray" {}
                }
            }

            """;

        Assert.Equal(expected.Replace("\r\n", "\n"), result);
    }

    [Fact]
    public void Write_DefaultRenderState_OmitsAllDefaults()
    {
        var implicitBuiltinFog = new ShaderFogState(
            Mode: (int)ShaderFogMode.Unknown,
            Color: new ShaderVectorValue(new ShaderFloatValue(0f), new ShaderFloatValue(0f), new ShaderFloatValue(0f), new ShaderFloatValue(0f), "unity_FogColor"),
            Start: new ShaderFloatValue(0f, "unity_FogStart"),
            End: new ShaderFloatValue(0f, "unity_FogEnd"),
            Density: new ShaderFloatValue(0f, "unity_FogDensity"));

        var defaultState = new ShaderRenderState(
            Cull: new ShaderFloatValue(2f),
            ZWrite: new ShaderFloatValue(1f),
            ZTest: new ShaderFloatValue(4f),
            ZClip: new ShaderFloatValue(1f),
            Conservative: new ShaderFloatValue(0f),
            OffsetFactor: new ShaderFloatValue(0f),
            OffsetUnits: new ShaderFloatValue(0f),
            AlphaToMask: new ShaderFloatValue(0f),
            RtSeparateBlend: false,
            RtBlends: Enumerable.Repeat(ShaderRtBlendState.Default, 8).ToArray(),
            Stencil: ShaderStencilState.Default,
            Fog: implicitBuiltinFog,
            Lighting: false);

        var shader = new ParsedShader
        {
            Name = "Tests/Defaults",
            Status = ShaderStatus.Ok,
            SubShaders =
            [
                new ShaderSubShader
                {
                    Passes = [new ShaderPass { PassType = "Pass", RenderState = defaultState }]
                }
            ]
        };

        string result = _writer.Write(shader);

        const string expected = """
            // Reconstructed by ShaderRipper - functionally equivalent, original names/comments are lost
            // Origin: likely Unknown (Low confidence)
            Shader "Tests/Defaults"
            {
                SubShader
                {
                    Pass
                    {
                        HLSLPROGRAM
                        // Stages: (none)
                        // Backends: (none)
                        // Keyword sets: (none)
                        // Program not converted yet (select shader or export to convert).
                        ENDHLSL
                    }
                }
            }

            """;

        Assert.Equal(expected.Replace("\r\n", "\n"), result);
    }

    [Fact]
    public void Write_ExplicitRenderStateConstants_MapsAllDirectives_Golden()
    {
        var rt0 = new ShaderRtBlendState(
            SrcBlend: new ShaderFloatValue((int)ShaderBlendMode.SrcAlpha),
            DestBlend: new ShaderFloatValue((int)ShaderBlendMode.OneMinusSrcAlpha),
            SrcBlendAlpha: new ShaderFloatValue((int)ShaderBlendMode.One),
            DestBlendAlpha: new ShaderFloatValue((int)ShaderBlendMode.OneMinusSrcAlpha),
            BlendOp: new ShaderFloatValue((int)ShaderBlendOp.RevSub),
            BlendOpAlpha: new ShaderFloatValue((int)ShaderBlendOp.Max),
            ColMask: new ShaderFloatValue((int)(ShaderColorWriteMask.Red | ShaderColorWriteMask.Green | ShaderColorWriteMask.Blue)));

        var rtBlends = Enumerable.Repeat(ShaderRtBlendState.Default, 8).ToArray();
        rtBlends[0] = rt0;

        var fog = new ShaderFogState(
            Mode: (int)ShaderFogMode.Exp2,
            Color: new ShaderVectorValue(
                new ShaderFloatValue(0.1f),
                new ShaderFloatValue(0.2f),
                new ShaderFloatValue(0.3f),
                new ShaderFloatValue(1f)),
            Start: new ShaderFloatValue(10f),
            End: new ShaderFloatValue(100f),
            Density: new ShaderFloatValue(0.05f));

        var state = new ShaderRenderState(
            Cull: new ShaderFloatValue((int)ShaderCullMode.Off),
            ZWrite: new ShaderFloatValue((int)ShaderZWrite.Off),
            ZTest: new ShaderFloatValue((int)ShaderCompareFunction.Always),
            ZClip: new ShaderFloatValue((int)ShaderZClip.Off),
            Conservative: new ShaderFloatValue(1f),
            OffsetFactor: new ShaderFloatValue(-1f),
            OffsetUnits: new ShaderFloatValue(-2f),
            AlphaToMask: new ShaderFloatValue(1f),
            RtSeparateBlend: false,
            RtBlends: rtBlends,
            Stencil: ShaderStencilState.Default,
            Fog: fog,
            Lighting: true);

        var shader = new ParsedShader
        {
            Name = "Tests/ExplicitState",
            Status = ShaderStatus.Ok,
            SubShaders =
            [
                new ShaderSubShader
                {
                    Passes = [new ShaderPass { PassType = "Pass", RenderState = state }]
                }
            ]
        };

        string result = _writer.Write(shader);

        Assert.Contains("Cull Off\n", result);
        Assert.Contains("ZWrite Off\n", result);
        Assert.Contains("ZTest Always\n", result);
        Assert.Contains("ZClip Off\n", result);
        Assert.Contains("Conservative True\n", result);
        Assert.Contains("Offset -1, -2\n", result);
        Assert.Contains("AlphaToMask On\n", result);
        Assert.Contains("Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha\n", result);
        Assert.Contains("BlendOp RevSub, Max\n", result);
        Assert.Contains("ColorMask RGB\n", result);
        Assert.Contains("Mode Exp2\n", result);
        Assert.Contains("Color (0.1,0.2,0.3,1)\n", result);
        Assert.Contains("Density 0.05\n", result);
        Assert.Contains("Range 10, 100\n", result);
        Assert.Contains("Lighting On\n", result);
    }

    [Fact]
    public void Write_PerRtBlendAndZeroColorMask_MapsRtIndicesCorrectly()
    {
        var rtBlends = Enumerable.Repeat(ShaderRtBlendState.Default, 8).ToArray();
        rtBlends[0] = new ShaderRtBlendState(
            new ShaderFloatValue((int)ShaderBlendMode.SrcAlpha),
            new ShaderFloatValue((int)ShaderBlendMode.OneMinusSrcAlpha),
            new ShaderFloatValue((int)ShaderBlendMode.SrcAlpha),
            new ShaderFloatValue((int)ShaderBlendMode.OneMinusSrcAlpha),
            new ShaderFloatValue((int)ShaderBlendOp.Add),
            new ShaderFloatValue((int)ShaderBlendOp.Add),
            new ShaderFloatValue((int)ShaderColorWriteMask.None));
        rtBlends[1] = new ShaderRtBlendState(
            new ShaderFloatValue((int)ShaderBlendMode.One),
            new ShaderFloatValue((int)ShaderBlendMode.One),
            new ShaderFloatValue((int)ShaderBlendMode.One),
            new ShaderFloatValue((int)ShaderBlendMode.One),
            new ShaderFloatValue((int)ShaderBlendOp.Min),
            new ShaderFloatValue((int)ShaderBlendOp.Min),
            new ShaderFloatValue((int)ShaderColorWriteMask.Red));

        var shader = new ParsedShader
        {
            Name = "Tests/PerRt",
            Status = ShaderStatus.Ok,
            SubShaders =
            [
                new ShaderSubShader
                {
                    Passes =
                    [
                        new ShaderPass
                        {
                            PassType = "Pass",
                            RenderState = new ShaderRenderState(RtSeparateBlend: true, RtBlends: rtBlends)
                        }
                    ]
                }
            ]
        };

        string result = _writer.Write(shader);

        Assert.Contains("Blend 0 SrcAlpha OneMinusSrcAlpha\n", result);
        Assert.Contains("ColorMask 0 0\n", result);
        Assert.Contains("Blend 1 One One\n", result);
        Assert.Contains("BlendOp 1 Min\n", result);
        Assert.Contains("ColorMask R 1\n", result);
        Assert.DoesNotContain("Blend 2", result);
    }

    [Fact]
    public void Write_PropertyReferencesAndStencilFrontBack_EmitExpectedSyntax()
    {
        var rt0 = new ShaderRtBlendState(
            new ShaderFloatValue(0f, "_SrcBlend"),
            new ShaderFloatValue(0f, "_DstBlend"),
            new ShaderFloatValue(0f, "_SrcBlend"),
            new ShaderFloatValue(0f, "_DstBlend"),
            new ShaderFloatValue(0f, "_BlendOp"),
            new ShaderFloatValue(0f, "_BlendOp"),
            new ShaderFloatValue(0f, "_ColorMask"));

        var stencil = new ShaderStencilState(
            Ref: new ShaderFloatValue(0f, "_Stencil"),
            ReadMask: new ShaderFloatValue(255f, "_StencilReadMask"),
            WriteMask: new ShaderFloatValue(255f, "_StencilWriteMask"),
            Op: new ShaderStencilOpState(
                new ShaderFloatValue(0f, "_StencilOp"),
                new ShaderFloatValue((int)ShaderStencilOp.Keep),
                new ShaderFloatValue((int)ShaderStencilOp.Keep),
                new ShaderFloatValue(0f, "_StencilComp")),
            OpFront: new ShaderStencilOpState(
                new ShaderFloatValue((int)ShaderStencilOp.Replace),
                new ShaderFloatValue((int)ShaderStencilOp.Zero),
                new ShaderFloatValue((int)ShaderStencilOp.IncrementSaturate),
                new ShaderFloatValue((int)ShaderCompareFunction.Equal)),
            OpBack: new ShaderStencilOpState(
                new ShaderFloatValue((int)ShaderStencilOp.DecrementSaturate),
                new ShaderFloatValue((int)ShaderStencilOp.Invert),
                new ShaderFloatValue((int)ShaderStencilOp.DecrementWrap),
                new ShaderFloatValue((int)ShaderCompareFunction.NotEqual)));

        var state = new ShaderRenderState(
            Cull: new ShaderFloatValue(2f, "_Cull"),
            ZWrite: new ShaderFloatValue(1f, "_ZWrite"),
            ZTest: new ShaderFloatValue(4f, "_ZTest"),
            ZClip: new ShaderFloatValue(1f, "_ZClip"),
            Conservative: new ShaderFloatValue(0f, "_Conservative"),
            OffsetFactor: new ShaderFloatValue(0f, "_OffsetFactor"),
            OffsetUnits: new ShaderFloatValue(0f, "_OffsetUnits"),
            AlphaToMask: new ShaderFloatValue(0f, "_AlphaToMask"),
            RtSeparateBlend: false,
            RtBlends: [rt0],
            Stencil: stencil);

        var shader = new ParsedShader
        {
            Name = "Tests/PropRefs",
            Status = ShaderStatus.Ok,
            SubShaders =
            [
                new ShaderSubShader
                {
                    Passes = [new ShaderPass { PassType = "Pass", RenderState = state }]
                }
            ]
        };

        string result = _writer.Write(shader);

        Assert.Contains("Cull [_Cull]\n", result);
        Assert.Contains("ZWrite [_ZWrite]\n", result);
        Assert.Contains("ZTest [_ZTest]\n", result);
        Assert.Contains("ZClip [_ZClip]\n", result);
        Assert.Contains("Conservative [_Conservative]\n", result);
        Assert.Contains("Offset [_OffsetFactor], [_OffsetUnits]\n", result);
        Assert.Contains("AlphaToMask [_AlphaToMask]\n", result);
        Assert.Contains("Blend [_SrcBlend] [_DstBlend]\n", result);
        Assert.Contains("BlendOp [_BlendOp]\n", result);
        Assert.Contains("ColorMask [_ColorMask]\n", result);
        Assert.Contains("Ref [_Stencil]\n", result);
        Assert.Contains("ReadMask [_StencilReadMask]\n", result);
        Assert.Contains("WriteMask [_StencilWriteMask]\n", result);
        Assert.Contains("Comp [_StencilComp]\n", result);
        Assert.Contains("Pass [_StencilOp]\n", result);
        Assert.Contains("CompFront Equal\n", result);
        Assert.Contains("PassFront Replace\n", result);
        Assert.Contains("FailFront Zero\n", result);
        Assert.Contains("ZFailFront IncrSat\n", result);
        Assert.Contains("CompBack NotEqual\n", result);
        Assert.Contains("PassBack DecrSat\n", result);
        Assert.Contains("FailBack Invert\n", result);
        Assert.Contains("ZFailBack DecrWrap\n", result);
    }

    [Fact]
    public void Write_UsePassGrabPassTopLevelFieldsAndHlslPlaceholder_Golden()
    {
        var shader = new ParsedShader
        {
            Name = "Custom/Composite",
            Status = ShaderStatus.Ok,
            FallbackName = "Diffuse",
            CustomEditorName = "CustomShaderGUI",
            CustomEditorForRenderPipelines =
            [
                new CustomEditorForRenderPipeline("UrpGui", "UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset")
            ],
            Dependencies = [new ShaderDependency("AddPassShader", "Hidden/AddPass")],
            SubShaders =
            [
                new ShaderSubShader
                {
                    Lod = 300,
                    Tags = new Dictionary<string, string>
                    {
                        ["RenderType"] = "Opaque",
                        ["Queue"] = "Geometry"
                    },
                    Passes =
                    [
                        new ShaderPass
                        {
                            Name = "FORWARD",
                            PassType = "Pass",
                            Tags = new Dictionary<string, string>
                            {
                                ["RenderType"] = "Opaque",
                                ["LightMode"] = "ForwardBase"
                            },
                            Variants =
                            [
                                new ShaderProgramVariant
                                {
                                    Stage = ShaderStage.Vertex,
                                    GraphicsApi = GraphicsBackend.Dxbc,
                                    GpuProgramTypeName = "DX11VertexSM40",
                                    Keywords = []
                                },
                                new ShaderProgramVariant
                                {
                                    Stage = ShaderStage.Fragment,
                                    GraphicsApi = GraphicsBackend.Spirv,
                                    GpuProgramTypeName = "SPIRV",
                                    Keywords = ["_NORMALMAP", "_EMISSION"]
                                }
                            ]
                        },
                        new ShaderPass
                        {
                            PassType = "UsePass",
                            UseName = "Hidden/ShadowCaster/SHADOWCASTER"
                        },
                        new ShaderPass
                        {
                            PassType = "GrabPass"
                        },
                        new ShaderPass
                        {
                            PassType = "GrabPass",
                            TextureName = "_BackgroundTex"
                        }
                    ]
                }
            ]
        };

        string result = _writer.Write(shader);

        const string expected = """
            // Reconstructed by ShaderRipper - functionally equivalent, original names/comments are lost
            // Origin: likely BuiltInRP (High confidence); signals: lightmode:ForwardBase
            Shader "Custom/Composite"
            {
                SubShader
                {
                    Tags { "RenderType" = "Opaque" "Queue" = "Geometry" }
                    LOD 300
                    Pass
                    {
                        Name "FORWARD"
                        Tags { "LightMode" = "ForwardBase" }
                        HLSLPROGRAM
                        // Stages: Vertex, Fragment
                        // Backends: Dxbc (DX11VertexSM40); Spirv (SPIRV)
                        // Note: multi_compile is emitted because compiled builds strip multi_compile vs shader_feature.
                        // Keyword pragmas kept commented out until Stage 5c variant dispatch:
                        // #pragma multi_compile _EMISSION // Fragment-only
                        // #pragma multi_compile _NORMALMAP // Fragment-only
                        // Program not converted yet (select shader or export to convert).
                        ENDHLSL
                    }
                    UsePass "Hidden/ShadowCaster/SHADOWCASTER"
                    GrabPass { }
                    GrabPass { "_BackgroundTex" }
                }
                Fallback "Diffuse"
                CustomEditor "CustomShaderGUI"
                CustomEditorForRenderPipeline "UrpGui" "UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset"
                Dependency "AddPassShader" = "Hidden/AddPass"
            }

            """;

        Assert.Equal(expected.Replace("\r\n", "\n"), result);
    }
}
