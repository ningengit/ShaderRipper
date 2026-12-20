using ShaderRipper.Core.Interfaces;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Stubs;

/// <summary>
/// Stage 1 fake bundle loader providing representative multi-backend shader fixtures for UI development.
/// Replaced by real AssetsTools.NET + ShaderParser implementation in Stage 2.
/// </summary>
public sealed class FakeBundleLoader : IBundleLoader
{
    public async Task<IReadOnlyList<ParsedShader>> LoadAsync(
        IEnumerable<string> paths,
        IProgress<LoadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var inputList = paths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        string sourceLabel = inputList.Count > 0
            ? Path.GetFileName(inputList[0].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            : "demo_shaders.bundle";

        if (string.IsNullOrWhiteSpace(sourceLabel))
        {
            sourceLabel = inputList[0];
        }

        var stages = new[]
        {
            "Scanning dropped inputs...",
            "Reading UnityFS container metadata...",
            "Inspecting SerializedShader objects...",
            "Preparing Stage 1 fake variant fixtures..."
        };

        for (int i = 0; i < stages.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new LoadProgress(i + 1, stages.Length, stages[i]));
            await Task.Delay(75, cancellationToken).ConfigureAwait(false);
        }

        return BuildFakeShaders(sourceLabel);
    }

    private static IReadOnlyList<ParsedShader> BuildFakeShaders(string sourceFile)
    {
        return
        [
            BuildStandardShader(sourceFile),
            BuildWaterRippleShader(sourceFile),
            BuildUiDefaultShader(sourceFile),
            BuildBloomPartialShader(sourceFile),
            BuildMobileParticleShader(sourceFile),
            BuildConsoleUnsupportedShader(sourceFile)
        ];
    }

    private static ParsedShader BuildStandardShader(string sourceFile)
    {
        var variants = new List<ShaderProgramVariant>
        {
            new()
            {
                Stage = ShaderStage.Vertex,
                GraphicsApi = GraphicsBackend.Dxbc,
                GraphicsApiLabel = "DX11 SM4.0",
                Keywords = ["_NORMALMAP"],
                ConversionSucceeded = true,
                ConvertedHlsl = """
                    // Stage: Vertex | API: DX11 SM4.0 | Keywords: _NORMALMAP
                    struct appdata
                    {
                        float4 vertex : POSITION;
                        float3 normal : NORMAL;
                        float2 uv : TEXCOORD0;
                    };

                    struct v2f
                    {
                        float4 pos : SV_POSITION;
                        float2 uv : TEXCOORD0;
                        float3 worldNormal : TEXCOORD1;
                    };

                    float4 _MainTex_ST;

                    v2f vert(appdata v)
                    {
                        v2f o;
                        o.pos = UnityObjectToClipPos(v.vertex);
                        o.uv = v.uv * _MainTex_ST.xy + _MainTex_ST.zw;
                        o.worldNormal = UnityObjectToWorldNormal(v.normal);
                        return o;
                    }
                    """,
                RawDisassembly = """
                    vs_4_0
                    dcl_constantbuffer CB0[4], immediateIndexed
                    dcl_constantbuffer CB1[1], immediateIndexed
                    dcl_input v0.xyz
                    dcl_input v1.xyz
                    dcl_input v2.xy
                    dcl_output_siv o0.xyzw, position
                    dcl_output o1.xy
                    dcl_output o2.xyz
                    dcl_temps 2
                    mul r0.xyzw, v0.yyyy, cb0[1].xyzw
                    mad r0.xyzw, cb0[0].xyzw, v0.xxxx, r0.xyzw
                    mad r0.xyzw, cb0[2].xyzw, v0.zzzz, r0.xyzw
                    add o0.xyzw, r0.xyzw, cb0[3].xyzw
                    mad o1.xy, v2.xyxx, cb1[0].xyxx, cb1[0].zwzz
                    ret
                    """
            },
            new()
            {
                Stage = ShaderStage.Fragment,
                GraphicsApi = GraphicsBackend.Dxbc,
                GraphicsApiLabel = "DX11 SM4.0",
                Keywords = ["_NORMALMAP", "_EMISSION"],
                ConversionSucceeded = true,
                ConvertedHlsl = """
                    // Stage: Fragment | API: DX11 SM4.0 | Keywords: _NORMALMAP _EMISSION
                    Texture2D _MainTex;
                    SamplerState sampler_MainTex;
                    float4 _Color;
                    float4 _EmissionColor;

                    float4 frag(v2f i) : SV_TARGET
                    {
                        float4 albedo = _MainTex.Sample(sampler_MainTex, i.uv) * _Color;
                        return float4(albedo.rgb + _EmissionColor.rgb, albedo.a);
                    }
                    """,
                RawDisassembly = """
                    ps_4_0
                    dcl_constantbuffer CB0[2], immediateIndexed
                    dcl_sampler s0, mode_default
                    dcl_resource_texture2d (float,float,float,float) t0
                    dcl_input_ps linear v1.xy
                    dcl_output o0.xyzw
                    dcl_temps 1
                    sample r0.xyzw, v1.xyxx, t0.xyzw, s0
                    mul r0.xyzw, r0.xyzw, cb0[0].xyzw
                    add o0.xyz, r0.xyzx, cb0[1].xyzx
                    mov o0.w, r0.w
                    ret
                    """
            },
            new()
            {
                Stage = ShaderStage.Vertex,
                GraphicsApi = GraphicsBackend.Spirv,
                GraphicsApiLabel = "Vulkan SPIR-V",
                Keywords = ["_NORMALMAP"],
                ConversionSucceeded = true,
                ConvertedHlsl = """
                    // Stage: Vertex | API: Vulkan SPIR-V (SMOL-V decoded)
                    v2f vert(appdata v)
                    {
                        v2f o;
                        o.pos = mul(UNITY_MATRIX_MVP, v.vertex);
                        o.uv = v.uv;
                        return o;
                    }
                    """,
                RawDisassembly = """
                    ; SPIR-V (decoded from SMOL-V)
                    ; Version: 1.0, Bound: 42
                    OpCapability Shader
                    OpEntryPoint Vertex %main "main" %in_pos %gl_Position
                    """
            }
        };

        string shaderLab = """
            // Reconstructed by ShaderRipper - functionally equivalent, original names/comments are lost
            Shader "Standard"
            {
                Properties
                {
                    _Color ("Color", Color) = (1,1,1,1)
                    _MainTex ("Albedo", 2D) = "white" {}
                    _Glossiness ("Smoothness", Range(0.0, 1.0)) = 0.5
                    [HDR] _EmissionColor ("Color", Color) = (0,0,0,1)
                }
                SubShader
                {
                    Tags { "RenderType" = "Opaque" "PerformanceChecks" = "False" }
                    LOD 300

                    Pass
                    {
                        Name "FORWARD"
                        Tags { "LightMode" = "ForwardBase" }
                        Cull Back
                        ZWrite On
                        ZTest LEqual

                        HLSLPROGRAM
                        #pragma vertex vert
                        #pragma fragment frag
                        #pragma shader_feature_local _NORMALMAP
                        #pragma shader_feature_local _EMISSION

                        // [Stage 1 Fake Fixture Preview]
                        struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; };
                        struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float3 worldNormal : TEXCOORD1; };

                        float4 _MainTex_ST;
                        float4 _Color;
                        float4 _EmissionColor;

                        v2f vert(appdata v)
                        {
                            v2f o;
                            o.pos = UnityObjectToClipPos(v.vertex);
                            o.uv = v.uv * _MainTex_ST.xy + _MainTex_ST.zw;
                            o.worldNormal = UnityObjectToWorldNormal(v.normal);
                            return o;
                        }

                        float4 frag(v2f i) : SV_TARGET
                        {
                            return _Color + _EmissionColor;
                        }
                        ENDHLSL
                    }
                }
                FallBack "VertexLit"
            }
            """;

        return new ParsedShader
        {
            Name = "Standard",
            UnityVersion = "2022.3.62f3",
            SourceFile = sourceFile,
            ParseMode = "Fake",
            Properties =
            [
                new ShaderProperty("_Color", "Color", "Color", "(1,1,1,1)", []),
                new ShaderProperty("_MainTex", "Albedo", "2D", "\"white\" {}", []),
                new ShaderProperty("_Glossiness", "Smoothness", "Range(0, 1)", "0.5", []),
                new ShaderProperty("_EmissionColor", "Color", "Color", "(0,0,0,1)", ["HDR"])
            ],
            BackendsPresent = [GraphicsBackend.Dxbc, GraphicsBackend.Spirv],
            VariantCountsByBackend = new Dictionary<GraphicsBackend, int> { [GraphicsBackend.Dxbc] = 2, [GraphicsBackend.Spirv] = 1 },
            Status = ShaderStatus.Ok,
            ReconstructedShaderLab = shaderLab,
            Variants = variants
        };
    }

    private static ParsedShader BuildWaterRippleShader(string sourceFile)
    {
        var variants = new List<ShaderProgramVariant>
        {
            new()
            {
                Stage = ShaderStage.Vertex,
                GraphicsApi = GraphicsBackend.Dxbc,
                GraphicsApiLabel = "DX11 SM4.0",
                Keywords = [],
                ConversionSucceeded = true,
                ConvertedHlsl = """
                    float4 _Time;
                    float _WaveSpeed;

                    v2f vert(appdata v)
                    {
                        v2f o;
                        float4 p = v.vertex;
                        p.y += sin(p.x * 2.0 + _Time.y * _WaveSpeed) * 0.1;
                        o.pos = UnityObjectToClipPos(p);
                        o.uv = v.uv;
                        return o;
                    }
                    """,
                RawDisassembly = "vs_4_0\n; DXBC vertex ripple fixture\nret"
            },
            new()
            {
                Stage = ShaderStage.Fragment,
                GraphicsApi = GraphicsBackend.Gles,
                GraphicsApiLabel = "OpenGL ES 3.0",
                Keywords = ["WATER_FOAM"],
                ConversionSucceeded = true,
                ConvertedHlsl = """
                    float4 _DeepColor;
                    float4 _ShallowColor;

                    float4 frag(v2f i) : SV_TARGET
                    {
                        return lerp(_DeepColor, _ShallowColor, saturate(i.uv.y));
                    }
                    """,
                RawDisassembly = """
                    #version 300 es
                    precision mediump float;
                    uniform vec4 _DeepColor;
                    uniform vec4 _ShallowColor;
                    in highp vec2 xlv_TEXCOORD0;
                    out vec4 _fragData;
                    void main() {
                        _fragData = mix(_DeepColor, _ShallowColor, clamp(xlv_TEXCOORD0.y, 0.0, 1.0));
                    }
                    """
            }
        };

        string shaderLab = """
            // Reconstructed by ShaderRipper - functionally equivalent, original names/comments are lost
            Shader "Custom/WaterRipple"
            {
                Properties
                {
                    _ShallowColor ("Shallow Color", Color) = (0.1,0.6,0.8,0.8)
                    _DeepColor ("Deep Color", Color) = (0.02,0.15,0.3,0.95)
                    _WaveSpeed ("Wave Speed", Float) = 1.5
                }
                SubShader
                {
                    Tags { "Queue" = "Transparent" "RenderType" = "Transparent" }
                    Pass
                    {
                        Blend SrcAlpha OneMinusSrcAlpha
                        ZWrite Off
                        Cull Back

                        HLSLPROGRAM
                        #pragma vertex vert
                        #pragma fragment frag
                        #pragma multi_compile _ WATER_FOAM
                        // [Stage 1 Fake Fixture Preview]
                        float4 _ShallowColor;
                        float4 _DeepColor;
                        float4 frag() : SV_TARGET { return _ShallowColor; }
                        ENDHLSL
                    }
                }
            }
            """;

        return new ParsedShader
        {
            Name = "Custom/WaterRipple",
            UnityVersion = "2022.3.62f3",
            SourceFile = sourceFile,
            ParseMode = "Fake",
            BackendsPresent = [GraphicsBackend.Dxbc, GraphicsBackend.Gles],
            VariantCountsByBackend = new Dictionary<GraphicsBackend, int> { [GraphicsBackend.Dxbc] = 1, [GraphicsBackend.Gles] = 1 },
            Status = ShaderStatus.Ok,
            ReconstructedShaderLab = shaderLab,
            Variants = variants
        };
    }

    private static ParsedShader BuildUiDefaultShader(string sourceFile)
    {
        var variants = new List<ShaderProgramVariant>
        {
            new()
            {
                Stage = ShaderStage.Vertex,
                GraphicsApi = GraphicsBackend.Dxbc,
                GraphicsApiLabel = "DX11 SM4.0",
                Keywords = ["UNITY_UI_CLIP_RECT"],
                ConversionSucceeded = true,
                ConvertedHlsl = "v2f vert(appdata v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); return o; }",
                RawDisassembly = "vs_4_0\ndcl_input v0.xyzw\nret"
            },
            new()
            {
                Stage = ShaderStage.Fragment,
                GraphicsApi = GraphicsBackend.Spirv,
                GraphicsApiLabel = "Vulkan SPIR-V",
                Keywords = ["UNITY_UI_CLIP_RECT"],
                ConversionSucceeded = true,
                ConvertedHlsl = "float4 frag(v2f i) : SV_TARGET { return i.color; }",
                RawDisassembly = "; SPIR-V OpFunction %main"
            },
            new()
            {
                Stage = ShaderStage.Fragment,
                GraphicsApi = GraphicsBackend.Glsl,
                GraphicsApiLabel = "GLCore 3.2",
                Keywords = [],
                ConversionSucceeded = true,
                ConvertedHlsl = "float4 frag(v2f i) : SV_TARGET { return i.color; }",
                RawDisassembly = "#version 150\nvoid main() {}"
            },
            new()
            {
                Stage = ShaderStage.Fragment,
                GraphicsApi = GraphicsBackend.Metal,
                GraphicsApiLabel = "Metal FS",
                Keywords = [],
                ConversionSucceeded = true,
                Warnings = ["Metal MSL kept as commented reference block."],
                ConvertedHlsl = "/* MSL preserved in commented block */",
                RawDisassembly = "#include <metal_stdlib>\nusing namespace metal;\nfragment float4 xlatMtlMain() { return float4(1.0); }"
            }
        };

        return new ParsedShader
        {
            Name = "UI/Default",
            UnityVersion = "2020.3.49f1",
            SourceFile = sourceFile,
            ParseMode = "Fake",
            BackendsPresent = [GraphicsBackend.Dxbc, GraphicsBackend.Spirv, GraphicsBackend.Glsl, GraphicsBackend.Metal],
            VariantCountsByBackend = new Dictionary<GraphicsBackend, int> { [GraphicsBackend.Dxbc] = 1, [GraphicsBackend.Spirv] = 1, [GraphicsBackend.Glsl] = 1, [GraphicsBackend.Metal] = 1 },
            Status = ShaderStatus.Ok,
            ReconstructedShaderLab = """
                // Reconstructed by ShaderRipper - functionally equivalent, original names/comments are lost
                Shader "UI/Default"
                {
                    Properties { _MainTex ("Sprite Texture", 2D) = "white" {} _Color ("Tint", Color) = (1,1,1,1) }
                    SubShader
                    {
                        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" }
                        Cull Off
                        ZWrite Off
                        Blend SrcAlpha OneMinusSrcAlpha
                        Pass
                        {
                            HLSLPROGRAM
                            #pragma vertex vert
                            #pragma fragment frag
                            // [Stage 1 Fake Fixture Preview]
                            ENDHLSL
                        }
                    }
                }
                """,
            Variants = variants
        };
    }

    private static ParsedShader BuildBloomPartialShader(string sourceFile)
    {
        var variants = new List<ShaderProgramVariant>
        {
            new()
            {
                Stage = ShaderStage.Vertex,
                GraphicsApi = GraphicsBackend.Spirv,
                GraphicsApiLabel = "Vulkan SPIR-V",
                Keywords = [],
                ConversionSucceeded = true,
                ConvertedHlsl = "v2f vert(appdata v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); return o; }",
                RawDisassembly = "; SPIR-V Vertex Bloom"
            },
            new()
            {
                Stage = ShaderStage.Fragment,
                GraphicsApi = GraphicsBackend.Gles,
                GraphicsApiLabel = "OpenGL ES 3.1",
                Keywords = ["BLOOM_HQ"],
                ConversionSucceeded = false,
                ErrorMessage = "Simulated Stage 1 partial failure: unsupported GLSL extension GL_EXT_shader_framebuffer_fetch.",
                Warnings = ["Emitted raw disassembly stub for failed fragment variant."],
                ConvertedHlsl = "// Conversion failed: unsupported GLSL extension GL_EXT_shader_framebuffer_fetch",
                RawDisassembly = "#version 310 es\n#extension GL_EXT_shader_framebuffer_fetch : require\nvoid main() {}"
            }
        };

        return new ParsedShader
        {
            Name = "Hidden/PostProcess/Bloom",
            UnityVersion = "6000.3.29f1",
            SourceFile = sourceFile,
            ParseMode = "Fake",
            BackendsPresent = [GraphicsBackend.Spirv, GraphicsBackend.Gles],
            VariantCountsByBackend = new Dictionary<GraphicsBackend, int> { [GraphicsBackend.Spirv] = 1, [GraphicsBackend.Gles] = 1 },
            Status = ShaderStatus.Partial,
            Warnings = ["1 of 2 variants failed conversion; stub emitted."],
            ReconstructedShaderLab = """
                // Reconstructed by ShaderRipper - functionally equivalent, original names/comments are lost
                Shader "Hidden/PostProcess/Bloom"
                {
                    SubShader
                    {
                        Cull Off ZWrite Off ZTest Always
                        Pass
                        {
                            HLSLPROGRAM
                            #pragma vertex vert
                            #pragma fragment frag
                            // WARNING: Fragment variant BLOOM_HQ failed conversion; see Programs tab for raw disassembly.
                            ENDHLSL
                        }
                    }
                }
                """,
            Variants = variants
        };
    }

    private static ParsedShader BuildMobileParticleShader(string sourceFile)
    {
        var variants = new List<ShaderProgramVariant>
        {
            new()
            {
                Stage = ShaderStage.Vertex,
                GraphicsApi = GraphicsBackend.Gles,
                GraphicsApiLabel = "OpenGL ES 2.0",
                Keywords = [],
                ConversionSucceeded = true,
                ConvertedHlsl = "v2f vert(appdata v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); return o; }",
                RawDisassembly = "#version 100\nattribute vec4 _glesVertex;\nvoid main() { gl_Position = _glesVertex; }"
            },
            new()
            {
                Stage = ShaderStage.Fragment,
                GraphicsApi = GraphicsBackend.Metal,
                GraphicsApiLabel = "Metal FS",
                Keywords = [],
                ConversionSucceeded = true,
                Warnings = ["Metal MSL included as commented reference block."],
                ConvertedHlsl = "// Metal MSL source preserved below\n// fragment float4 xlatMtlMain() { ... }",
                RawDisassembly = "#include <metal_stdlib>\n#include <metal_texture>\nusing namespace metal;\nfragment half4 xlatMtlMain() { return half4(1.0h); }"
            }
        };

        return new ParsedShader
        {
            Name = "Mobile/Particles/Additive",
            UnityVersion = "2019.4.41f2",
            SourceFile = sourceFile,
            ParseMode = "Fake",
            BackendsPresent = [GraphicsBackend.Gles, GraphicsBackend.Metal],
            VariantCountsByBackend = new Dictionary<GraphicsBackend, int> { [GraphicsBackend.Gles] = 1, [GraphicsBackend.Metal] = 1 },
            Status = ShaderStatus.Ok,
            ReconstructedShaderLab = """
                // Reconstructed by ShaderRipper - functionally equivalent, original names/comments are lost
                Shader "Mobile/Particles/Additive"
                {
                    Properties { _MainTex ("Particle Texture", 2D) = "white" {} }
                    SubShader
                    {
                        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" }
                        Blend SrcAlpha One
                        Cull Off ZWrite Off
                        Pass
                        {
                            HLSLPROGRAM
                            #pragma vertex vert
                            #pragma fragment frag
                            ENDHLSL
                        }
                    }
                }
                """,
            Variants = variants
        };
    }

    private static ParsedShader BuildConsoleUnsupportedShader(string sourceFile)
    {
        var variants = new List<ShaderProgramVariant>
        {
            new()
            {
                Stage = ShaderStage.Vertex,
                GraphicsApi = GraphicsBackend.Console,
                GraphicsApiLabel = "ConsoleVS (Unsupported)",
                Keywords = [],
                RawBlob = [0x4F, 0x72, 0x62, 0x53, 0x01, 0x00, 0x00, 0x00],
                ConversionSucceeded = false,
                ErrorMessage = "Console shader format is unsupported; raw blob preserved.",
                ConvertedHlsl = "// Unsupported console shader format. Use raw blob export for offline analysis.",
                RawDisassembly = "0000: 4F 72 62 53 01 00 00 00  OrbS...."
            }
        };

        return new ParsedShader
        {
            Name = "Console/UnsupportedTest",
            UnityVersion = "2022.3.62f3",
            SourceFile = sourceFile,
            ParseMode = "Fake",
            BackendsPresent = [GraphicsBackend.Console],
            VariantCountsByBackend = new Dictionary<GraphicsBackend, int> { [GraphicsBackend.Console] = 1 },
            Status = ShaderStatus.Failed,
            Warnings = ["No supported decompiler backend present (Console only)."],
            ReconstructedShaderLab = """
                // Reconstructed by ShaderRipper - functionally equivalent, original names/comments are lost
                Shader "Console/UnsupportedTest"
                {
                    SubShader
                    {
                        Pass
                        {
                            // UNSUPPORTED: Console shader bytecode cannot be decompiled; raw blob available in Programs tab.
                        }
                    }
                }
                """,
            Variants = variants
        };
    }
}
