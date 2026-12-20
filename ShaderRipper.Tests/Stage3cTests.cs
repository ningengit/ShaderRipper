using ShaderRipper.Core.Analysis;
using ShaderRipper.Core.Configuration;
using ShaderRipper.Core.Export;
using ShaderRipper.Core.Models;
using ShaderRipper.Core.Parsing;
using ShaderRipper.Core.PostProcessing;
using Xunit;
using UnityVersion = ShaderRipper.Core.Models.UnityVersion;

namespace ShaderRipper.Tests;

public sealed class Stage3cTests
{
    [Fact]
    public void Classifier_IdentifiesShaderGraph_SrpHandwritten_Hdrp_BuiltIn_AndUnknown()
    {
        // 1. Typical Shader Graph URP shader (similar to Baldi TileStandardWPoster_AlphaClip)
        var sgShader = new ParsedShader
        {
            Name = "Shader Graphs/TileStandardWPoster_AlphaClip",
            UnityVersion = "2020.3.49f1",
            FallbackName = "Hidden/Shader Graph/FallbackError",
            Properties =
            [
                new ShaderProperty("_MainTex", "MainTex", "2D", "\"white\" {}", []),
                new ShaderProperty("_StandardEffects_9226286a2ec94d069608c2f38ec5e10c_Texture2Ddfdeaee7265549a7bd23481e47dfa3ca", "Sub", "2D", "\"white\" {}", []),
                new ShaderProperty("unity_Lightmaps", "Lightmap", "2DArray", "\"\" {}", [])
            ],
            SubShaders =
            [
                new ShaderSubShader
                {
                    Tags = new Dictionary<string, string>
                    {
                        ["RenderPipeline"] = "UniversalPipeline",
                        ["UniversalMaterialType"] = "Lit"
                    },
                    Passes = [new ShaderPass { Name = "ShadowCaster" }]
                }
            ]
        };

        ShaderClassification sgCls = ShaderOriginClassifier.Classify(sgShader);
        Assert.Equal(ShaderOrigin.ShaderGraph, sgCls.Origin);
        Assert.Equal(ClassificationConfidence.High, sgCls.Confidence);
        Assert.StartsWith("likely ShaderGraph", sgCls.Summary);
        Assert.Contains("name_prefix:Shader Graphs/", sgCls.Signals);
        Assert.Contains("fallback:Hidden/Shader Graph/FallbackError", sgCls.Signals);
        Assert.Contains("guid_property_names", sgCls.Signals);
        Assert.Contains("hidden_properties:unity_Lightmaps*", sgCls.Signals);

        // 2. Renamed Shader Graph (no Shader Graphs/ prefix) still detected via FallbackError + GUID props
        var renamedSg = new ParsedShader
        {
            Name = "Custom/RenamedGraph",
            UnityVersion = "2022.3.62f3",
            FallbackName = "Hidden/Shader Graph/FallbackError",
            Properties = [new ShaderProperty("Vector1_529842f6cfbd4b469105e2b2c5ddf1e6", "Val", "Float", "0", [])]
        };
        ShaderClassification renamedCls = ShaderOriginClassifier.Classify(renamedSg);
        Assert.Equal(ShaderOrigin.ShaderGraph, renamedCls.Origin);
        Assert.Equal(ClassificationConfidence.High, renamedCls.Confidence);

        // 3. Name-only Shader Graphs/ -> Medium confidence
        var nameOnlySg = new ParsedShader { Name = "Shader Graphs/Minimal", UnityVersion = "2020.3.49f1" };
        ShaderClassification nameOnlyCls = ShaderOriginClassifier.Classify(nameOnlySg);
        Assert.Equal(ShaderOrigin.ShaderGraph, nameOnlyCls.Origin);
        Assert.Equal(ClassificationConfidence.Medium, nameOnlyCls.Confidence);

        // 4. Handwritten URP shader
        var urpShader = new ParsedShader
        {
            Name = "Custom/MyUrpLit",
            UnityVersion = "2022.3.62f3",
            SubShaders =
            [
                new ShaderSubShader
                {
                    Tags = new Dictionary<string, string> { ["RenderPipeline"] = "UniversalPipeline" },
                    Passes =
                    [
                        new ShaderPass { Tags = new Dictionary<string, string> { ["LightMode"] = "UniversalForward" } },
                        new ShaderPass { Tags = new Dictionary<string, string> { ["LightMode"] = "ShadowCaster" } }
                    ]
                }
            ]
        };
        ShaderClassification urpCls = ShaderOriginClassifier.Classify(urpShader);
        Assert.Equal(ShaderOrigin.SrpHandwritten, urpCls.Origin);
        Assert.Equal(ClassificationConfidence.High, urpCls.Confidence);
        Assert.StartsWith("likely SrpHandwritten", urpCls.Summary);

        // 5. HDRP handwritten shader
        var hdrpShader = new ParsedShader
        {
            Name = "Custom/MyHdrp",
            UnityVersion = "2022.3.62f3",
            SubShaders =
            [
                new ShaderSubShader { Tags = new Dictionary<string, string> { ["RenderPipeline"] = "HDRenderPipeline" } }
            ]
        };
        ShaderClassification hdrpCls = ShaderOriginClassifier.Classify(hdrpShader);
        Assert.Equal(ShaderOrigin.HDRP, hdrpCls.Origin);
        Assert.Equal(ClassificationConfidence.High, hdrpCls.Confidence);

        // 6. Built-in RP shader
        var builtInShader = new ParsedShader
        {
            Name = "Custom/BuiltInSurface",
            UnityVersion = "2020.3.49f1",
            SubShaders =
            [
                new ShaderSubShader
                {
                    Passes =
                    [
                        new ShaderPass { Tags = new Dictionary<string, string> { ["LightMode"] = "ForwardBase" } },
                        new ShaderPass { Tags = new Dictionary<string, string> { ["LightMode"] = "ForwardAdd" } }
                    ]
                }
            ]
        };
        ShaderClassification builtInCls = ShaderOriginClassifier.Classify(builtInShader);
        Assert.Equal(ShaderOrigin.BuiltInRP, builtInCls.Origin);
        Assert.Equal(ClassificationConfidence.High, builtInCls.Confidence);

        // 7. Unknown shader with no signals
        var unknownShader = new ParsedShader { Name = "Custom/BareShader", UnityVersion = "2022.3.62f3" };
        ShaderClassification unknownCls = ShaderOriginClassifier.Classify(unknownShader);
        Assert.Equal(ShaderOrigin.Unknown, unknownCls.Origin);
        Assert.Equal(ClassificationConfidence.Low, unknownCls.Confidence);
        Assert.Equal("likely Unknown (Low confidence)", unknownCls.Summary);
    }

    [Fact]
    public void KeywordGroupAnalyzer_8SetFogXInstancing_EmitsBuiltinPragmas()
    {
        string?[] fogOptions = [null, "FOG_EXP", "FOG_EXP2", "FOG_LINEAR"];
        string?[] instOptions = [null, "INSTANCING_ON"];

        var variants = new List<ShaderProgramVariant>();
        foreach (ShaderStage stage in new[] { ShaderStage.Vertex, ShaderStage.Fragment })
        {
            foreach (string? fog in fogOptions)
            {
                foreach (string? inst in instOptions)
                {
                    var kws = new List<string>();
                    if (fog is not null) kws.Add(fog);
                    if (inst is not null) kws.Add(inst);
                    variants.Add(new ShaderProgramVariant
                    {
                        Stage = stage,
                        GraphicsApi = GraphicsBackend.Dxbc,
                        Keywords = kws
                    });
                }
            }
        }

        UnityVersion.TryParse("2020.3.49f1", out UnityVersion uv2020);
        PassKeywordAnalysis analysis = KeywordGroupAnalyzer.AnalyzePass(variants, uv2020);

        Assert.All(analysis.Stages, s => Assert.True(s.IsExactProduct));
        Assert.Empty(analysis.WarningLines);
        Assert.Equal(2, analysis.PragmaLines.Count);
        Assert.Contains("#pragma multi_compile_fog", analysis.PragmaLines);
        Assert.Contains("#pragma multi_compile_instancing", analysis.PragmaLines);
    }

    [Fact]
    public void KeywordGroupAnalyzer_NonProductFixture_EmitsWarningAndExplicitVariants()
    {
        // 5 sets over A, B, C (skipping C-only, B+C, and A+B+C) -> NOT a clean Cartesian product.
        var variants = new[]
        {
            new ShaderProgramVariant { Stage = ShaderStage.Fragment, GraphicsApi = GraphicsBackend.Dxbc, Keywords = [] },
            new ShaderProgramVariant { Stage = ShaderStage.Fragment, GraphicsApi = GraphicsBackend.Dxbc, Keywords = ["KW_A"] },
            new ShaderProgramVariant { Stage = ShaderStage.Fragment, GraphicsApi = GraphicsBackend.Dxbc, Keywords = ["KW_B"] },
            new ShaderProgramVariant { Stage = ShaderStage.Fragment, GraphicsApi = GraphicsBackend.Dxbc, Keywords = ["KW_A", "KW_B"] },
            new ShaderProgramVariant { Stage = ShaderStage.Fragment, GraphicsApi = GraphicsBackend.Dxbc, Keywords = ["KW_A", "KW_C"] }
        };

        UnityVersion.TryParse("2022.3.62f3", out UnityVersion uv2022);
        PassKeywordAnalysis analysis = KeywordGroupAnalyzer.AnalyzePass(variants, uv2022);

        Assert.Single(analysis.Stages);
        Assert.False(analysis.Stages[0].IsExactProduct);
        Assert.Empty(analysis.PragmaLines);
        Assert.Contains(analysis.WarningLines, w => w.StartsWith("// WARNING:", StringComparison.Ordinal));
        Assert.Contains(analysis.WarningLines, w => w.Contains("KW_A KW_C"));
    }

    [Fact]
    public void KeywordGroupAnalyzer_StageSpecificKeywords_RespectUnityVersionSupport()
    {
        var variants = new[]
        {
            new ShaderProgramVariant { Stage = ShaderStage.Vertex, GraphicsApi = GraphicsBackend.Dxbc, Keywords = [] },
            new ShaderProgramVariant { Stage = ShaderStage.Fragment, GraphicsApi = GraphicsBackend.Dxbc, Keywords = [] },
            new ShaderProgramVariant { Stage = ShaderStage.Fragment, GraphicsApi = GraphicsBackend.Dxbc, Keywords = ["_ALPHATEST_ON"] }
        };

        UnityVersion.TryParse("2020.3.49f1", out UnityVersion uv2020);
        PassKeywordAnalysis modern = KeywordGroupAnalyzer.AnalyzePass(variants, uv2020);
        Assert.Equal(["#pragma multi_compile_fragment _ _ALPHATEST_ON"], modern.PragmaLines);

        UnityVersion.TryParse("2018.4.36f1", out UnityVersion uv2018);
        PassKeywordAnalysis pre2019 = KeywordGroupAnalyzer.AnalyzePass(variants, uv2018);
        Assert.Equal(["#pragma multi_compile _ _ALPHATEST_ON // Fragment-only"], pre2019.PragmaLines);
    }

    [Fact]
    public void TagCanonicalizer_CanonicalizesKnownTagsAndPreservesUnknowns()
    {
        Assert.Equal(("Queue", "AlphaTest"), ShaderLabTagCanonicalizer.Canonicalize("QUEUE", "AlphaTest"));
        Assert.Equal(("LightMode", "ShadowCaster"), ShaderLabTagCanonicalizer.Canonicalize("LIGHTMODE", "SHADOWCASTER"));
        Assert.Equal(("LightMode", "UniversalForward"), ShaderLabTagCanonicalizer.Canonicalize("lightmode", "universalforward"));
        Assert.Equal(("LightMode", "ForwardBase"), ShaderLabTagCanonicalizer.Canonicalize("LightMode", "FORWARDBASE"));
        Assert.Equal(("IgnoreProjector", "true"), ShaderLabTagCanonicalizer.Canonicalize("IGNOREPROJECTOR", "true"));
        Assert.Equal(("UniversalMaterialType", "Lit"), ShaderLabTagCanonicalizer.Canonicalize("universalmaterialtype", "Lit"));

        // Unknown key and unknown LightMode value must stay untouched.
        Assert.Equal(("MyCustomTag", "SomeValue"), ShaderLabTagCanonicalizer.Canonicalize("MyCustomTag", "SomeValue"));
        Assert.Equal(("LightMode", "CustomModeName"), ShaderLabTagCanonicalizer.Canonicalize("LightMode", "CustomModeName"));
    }

    [Fact]
    public void ProgramHash_UsesSha256OverProgramCodeBytesForDedupe()
    {
        UnityVersion.TryParse("5.3.1f1", out UnityVersion uv53);
        var parser = new ShaderParser();
        ParsedShader parsed = parser.ParseFromBinary(
            ShaderParserSelfCheckTests.BuildMinimalUnity53ShaderObject(),
            uv53,
            "fixture.assets");

        ShaderProgramVariant variant = Assert.Single(parsed.Variants);
        string expectedHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(variant.RawBlob));
        Assert.Equal(64, variant.ProgramHash.Length);
        Assert.Equal(expectedHash, variant.ProgramHash);

        // Identical RawBlob bytes produce identical hash; different bytes produce different hash.
        string sameHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(variant.RawBlob.ToArray()));
        string diffHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("DIFFERENT_BYTES"u8));
        Assert.Equal(variant.ProgramHash, sameHash);
        Assert.NotEqual(variant.ProgramHash, diffHash);
    }

    [Fact]
    public void HlslMacroRefolder_OffByDefault_AndEachRuleMatchesExactOnly()
    {
        Assert.False(new AppSettings().EnableMacroRefolding);

        string sample = "o.uv = v.uv.xy * _MainTex_ST.xy + _MainTex_ST.zw;";
        Assert.Equal(sample, HlslMacroRefolder.Refold(sample, enabled: false));

        // 1. TRANSFORM_TEX (positive + near-miss mismatched _ST name)
        Assert.Equal("o.uv = TRANSFORM_TEX(v.uv, _MainTex);",
            HlslMacroRefolder.Refold("o.uv = (v.uv.xy * _MainTex_ST.xy + _MainTex_ST.zw);", true));
        Assert.Equal("o.uv = v.uv.xy * _MainTex_ST.xy + _Other_ST.zw;",
            HlslMacroRefolder.Refold("o.uv = v.uv.xy * _MainTex_ST.xy + _Other_ST.zw;", true));

        // 2. UnityObjectToClipPos (positive + near-miss w=0.0)
        Assert.Equal("o.pos = UnityObjectToClipPos(v.vertex);",
            HlslMacroRefolder.Refold("o.pos = mul(UNITY_MATRIX_VP, mul(unity_ObjectToWorld, float4(v.vertex, 1.0)));", true));
        Assert.Equal("o.dir = mul(UNITY_MATRIX_VP, mul(unity_ObjectToWorld, float4(v.vertex, 0.0)));",
            HlslMacroRefolder.Refold("o.dir = mul(UNITY_MATRIX_VP, mul(unity_ObjectToWorld, float4(v.vertex, 0.0)));", true));

        // 3. UnityWorldToClipPos (positive + near-miss wrong matrix)
        Assert.Equal("o.pos = UnityWorldToClipPos(worldPos);",
            HlslMacroRefolder.Refold("o.pos = mul(UNITY_MATRIX_VP, float4(worldPos, 1.0));", true));
        Assert.Equal("o.pos = mul(UNITY_MATRIX_P, float4(worldPos, 1.0));",
            HlslMacroRefolder.Refold("o.pos = mul(UNITY_MATRIX_P, float4(worldPos, 1.0));", true));

        // 4. UnityObjectToWorldNormal (positive + near-miss missing normalize)
        Assert.Equal("float3 n = UnityObjectToWorldNormal(v.normal);",
            HlslMacroRefolder.Refold("float3 n = normalize(mul(v.normal, (float3x3)unity_WorldToObject));", true));
        Assert.Equal("float3 n = mul(v.normal, (float3x3)unity_WorldToObject);",
            HlslMacroRefolder.Refold("float3 n = mul(v.normal, (float3x3)unity_WorldToObject);", true));

        // 5. UnityObjectToWorldDir (positive + near-miss float4x4 cast)
        Assert.Equal("float3 d = UnityObjectToWorldDir(v.tangent);",
            HlslMacroRefolder.Refold("float3 d = normalize(mul((float3x3)unity_ObjectToWorld, v.tangent));", true));
        Assert.Equal("float3 d = normalize(mul((float4x4)unity_ObjectToWorld, v.tangent));",
            HlslMacroRefolder.Refold("float3 d = normalize(mul((float4x4)unity_ObjectToWorld, v.tangent));", true));

        // 6. UnityWorldSpaceViewDir (positive + near-miss .xy or scaled RHS)
        Assert.Equal("float3 viewDir = UnityWorldSpaceViewDir(worldPos);",
            HlslMacroRefolder.Refold("float3 viewDir = _WorldSpaceCameraPos.xyz - worldPos;", true));
        Assert.Equal("float2 delta = _WorldSpaceCameraPos.xy - worldPos.xy;",
            HlslMacroRefolder.Refold("float2 delta = _WorldSpaceCameraPos.xy - worldPos.xy;", true));
        Assert.Equal("float3 scaled = _WorldSpaceCameraPos.xyz - worldPos * 2.0;",
            HlslMacroRefolder.Refold("float3 scaled = _WorldSpaceCameraPos.xyz - worldPos * 2.0;", true));

        // 7. TransformObjectToHClip (positive + near-miss w=0.0)
        Assert.Equal("o.positionCS = TransformObjectToHClip(input.positionOS);",
            HlslMacroRefolder.Refold("o.positionCS = mul(GetWorldToHClipMatrix(), mul(GetObjectToWorldMatrix(), float4(input.positionOS, 1.0)));", true));
        Assert.Equal("o.positionCS = mul(GetWorldToHClipMatrix(), mul(GetObjectToWorldMatrix(), float4(input.positionOS, 0.0)));",
            HlslMacroRefolder.Refold("o.positionCS = mul(GetWorldToHClipMatrix(), mul(GetObjectToWorldMatrix(), float4(input.positionOS, 0.0)));", true));

        // 8. TransformObjectToWorld (positive + near-miss missing .xyz)
        Assert.Equal("float3 posWS = TransformObjectToWorld(input.positionOS);",
            HlslMacroRefolder.Refold("float3 posWS = mul(GetObjectToWorldMatrix(), float4(input.positionOS, 1.0)).xyz;", true));
        Assert.Equal("float4 pos4 = mul(GetObjectToWorldMatrix(), float4(input.positionOS, 1.0));",
            HlslMacroRefolder.Refold("float4 pos4 = mul(GetObjectToWorldMatrix(), float4(input.positionOS, 1.0));", true));
    }
}
