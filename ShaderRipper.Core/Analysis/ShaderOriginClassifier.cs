using System.Text.RegularExpressions;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Analysis;

/// <summary>
/// Heuristic classifier that infers the likely authoring pipeline (<see cref="ShaderOrigin"/>)
/// from non-binary Shader metadata without guessing unreadable binary intent.
/// </summary>
public static partial class ShaderOriginClassifier
{
    private static readonly HashSet<string> LightmapHiddenProperties = new(StringComparer.Ordinal)
    {
        "unity_Lightmaps",
        "unity_LightmapsInd",
        "unity_ShadowMasks"
    };

    private static readonly HashSet<string> UrpSpecificLightModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "UniversalForward",
        "UniversalForwardOnly",
        "UniversalGBuffer",
        "Universal2D",
        "SRPDefaultUnlit"
    };

    private static readonly HashSet<string> SrpSupportLightModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "DepthOnly",
        "DepthNormals",
        "DepthNormalsOnly",
        "MotionVectors",
        "XRMotionVectors"
    };

    private static readonly HashSet<string> SharedOrEditorPasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "ShadowCaster",
        "Meta",
        "SceneSelectionPass",
        "ScenePickingPass",
        "Picking",
        "GBuffer"
    };

    private static readonly HashSet<string> BuiltInLightModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "ForwardBase",
        "ForwardAdd",
        "Deferred",
        "PrepassBase",
        "PrepassFinal",
        "Vertex",
        "VertexLM",
        "VertexLMRGBM",
        "ShadowCollector"
    };

    private static readonly string[] BuiltInNamePrefixes =
    [
        "Legacy Shaders/",
        "Standard",
        "Mobile/",
        "Particles/",
        "Sprites/",
        "UI/",
        "Skybox/",
        "Unlit/",
        "GUI/",
        "Nature/",
        "Hidden/Internal-"
    ];

    public static ShaderClassification Classify(ParsedShader shader)
    {
        ArgumentNullException.ThrowIfNull(shader);

        var signals = new List<string>();
        var signalSet = new HashSet<string>(StringComparer.Ordinal);

        void AddSignal(string s)
        {
            if (signalSet.Add(s))
            {
                signals.Add(s);
            }
        }

        bool hasSgNamePrefix = shader.Name.StartsWith("Shader Graphs/", StringComparison.OrdinalIgnoreCase);
        if (hasSgNamePrefix)
        {
            AddSignal("name_prefix:Shader Graphs/");
        }

        bool hasSgFallback = string.Equals(shader.FallbackName, "Hidden/Shader Graph/FallbackError", StringComparison.OrdinalIgnoreCase);
        if (hasSgFallback)
        {
            AddSignal("fallback:Hidden/Shader Graph/FallbackError");
        }

        bool hasSgCustomEditor =
            shader.CustomEditorName.Contains("ShaderGraph", StringComparison.OrdinalIgnoreCase) ||
            shader.CustomEditorForRenderPipelines.Any(c => c.CustomEditorName.Contains("ShaderGraph", StringComparison.OrdinalIgnoreCase));
        if (hasSgCustomEditor)
        {
            AddSignal("custom_editor:ShaderGraph");
        }

        bool hasHdrpPipelineTag = false;
        bool hasUrpPipelineTag = false;
        bool hasUniversalMaterialType = false;
        bool hasUrpLightMode = false;
        bool hasSrpSupportLightMode = false;
        bool hasSgEditorPass = false;
        bool hasSharedShadowOrMeta = false;
        bool hasBuiltInLightMode = false;

        foreach (ShaderSubShader ss in shader.SubShaders)
        {
            CheckTags(ss.Tags);
            foreach (ShaderPass pass in ss.Passes)
            {
                CheckPassNameOrMode(pass.Name, isLightMode: false);
                CheckTags(pass.Tags);
            }
        }

        void CheckTags(IReadOnlyDictionary<string, string> tags)
        {
            foreach (var kv in tags)
            {
                if (kv.Key.Equals("RenderPipeline", StringComparison.OrdinalIgnoreCase))
                {
                    if (kv.Value.Equals("HDRenderPipeline", StringComparison.OrdinalIgnoreCase))
                    {
                        hasHdrpPipelineTag = true;
                        AddSignal("tag:RenderPipeline=HDRenderPipeline");
                    }
                    else if (kv.Value.Equals("UniversalPipeline", StringComparison.OrdinalIgnoreCase))
                    {
                        hasUrpPipelineTag = true;
                        AddSignal("tag:RenderPipeline=UniversalPipeline");
                    }
                    else if (!string.IsNullOrWhiteSpace(kv.Value))
                    {
                        AddSignal($"tag:RenderPipeline={kv.Value}");
                    }
                }
                else if (kv.Key.Equals("UniversalMaterialType", StringComparison.OrdinalIgnoreCase))
                {
                    hasUniversalMaterialType = true;
                    AddSignal($"tag:UniversalMaterialType={kv.Value}");
                }
                else if (kv.Key.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                {
                    CheckPassNameOrMode(kv.Value, isLightMode: true);
                }
            }
        }

        void CheckPassNameOrMode(string value, bool isLightMode)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            string prefix = isLightMode ? "lightmode:" : "pass:";

            if (UrpSpecificLightModes.Contains(value))
            {
                hasUrpLightMode = true;
                AddSignal(prefix + value);
            }
            else if (SrpSupportLightModes.Contains(value))
            {
                hasSrpSupportLightMode = true;
                AddSignal(prefix + value);
            }
            else if (SharedOrEditorPasses.Contains(value))
            {
                if (value.Equals("SceneSelectionPass", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("ScenePickingPass", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("Picking", StringComparison.OrdinalIgnoreCase))
                {
                    hasSgEditorPass = true;
                }
                else
                {
                    hasSharedShadowOrMeta = true;
                }
                AddSignal(prefix + value);
            }
            else if (BuiltInLightModes.Contains(value))
            {
                hasBuiltInLightMode = true;
                AddSignal(prefix + value);
            }
        }

        bool hasHiddenLightmapProps = shader.Properties.Any(p => LightmapHiddenProperties.Contains(p.Name));
        if (hasHiddenLightmapProps)
        {
            AddSignal("hidden_properties:unity_Lightmaps*");
        }

        bool hasGuidProps = shader.Properties.Any(p => IsGuidLikePropertyName(p.Name));
        if (hasGuidProps)
        {
            AddSignal("guid_property_names");
        }

        bool hasHdrpNameOrEditor =
            shader.Name.StartsWith("HDRP/", StringComparison.OrdinalIgnoreCase) ||
            shader.Name.Contains("HDRenderPipeline", StringComparison.OrdinalIgnoreCase) ||
            shader.CustomEditorName.Contains("HDRP", StringComparison.OrdinalIgnoreCase) ||
            shader.CustomEditorName.Contains("HighDefinition", StringComparison.OrdinalIgnoreCase);
        if (hasHdrpNameOrEditor)
        {
            AddSignal("name_or_editor:HDRP");
        }

        bool hasUrpName = shader.Name.StartsWith("Universal Render Pipeline/", StringComparison.OrdinalIgnoreCase) ||
                          shader.Name.StartsWith("Hidden/Universal Render Pipeline/", StringComparison.OrdinalIgnoreCase);
        if (hasUrpName)
        {
            AddSignal("name_prefix:Universal Render Pipeline/");
        }

        bool hasBuiltInName = BuiltInNamePrefixes.Any(prefix =>
            shader.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        if (hasBuiltInName)
        {
            AddSignal("name_prefix:BuiltInRP");
        }

        bool isLegacyScript = !string.IsNullOrWhiteSpace(shader.LegacyScript);
        if (isLegacyScript)
        {
            AddSignal("legacy_53_54_script");
        }

        bool isPreSrpVersion = UnityVersion.TryParse(shader.UnityVersion, out UnityVersion uv) && uv.IsLessThan(2018, 1);
        if (isPreSrpVersion)
        {
            AddSignal("unity_pre_srp");
        }

        // TODO (Stage 5): Add cbuffer-name signals (UnityPerMaterial / UnityPerDraw / UnityPerFrame) once decompiled HLSL/reflection extracts cbuffer names.

        // Decision rules (ordered from most specific generator signature to general RP/fallback)
        int sgSignalsCount =
            (hasSgNamePrefix ? 1 : 0) +
            (hasSgFallback ? 1 : 0) +
            (hasSgCustomEditor ? 1 : 0) +
            (hasHiddenLightmapProps ? 1 : 0) +
            (hasGuidProps ? 1 : 0) +
            (hasSgEditorPass ? 1 : 0) +
            (hasUniversalMaterialType ? 1 : 0);

        // 1. Shader Graph
        if (hasSgFallback || hasSgCustomEditor ||
            (hasGuidProps && sgSignalsCount >= 2) ||
            (hasSgNamePrefix && (hasHiddenLightmapProps || hasUniversalMaterialType || hasSgEditorPass || hasSharedShadowOrMeta)))
        {
            return BuildResult(ShaderOrigin.ShaderGraph, ClassificationConfidence.High, signals);
        }

        if (hasSgNamePrefix || hasGuidProps || (hasHiddenLightmapProps && (hasUrpPipelineTag || hasHdrpPipelineTag)))
        {
            return BuildResult(ShaderOrigin.ShaderGraph, ClassificationConfidence.Medium, signals);
        }

        if (hasHiddenLightmapProps)
        {
            return BuildResult(ShaderOrigin.ShaderGraph, ClassificationConfidence.Low, signals);
        }

        // 2. HDRP (non-ShaderGraph)
        if (hasHdrpPipelineTag)
        {
            return BuildResult(ShaderOrigin.HDRP, ClassificationConfidence.High, signals);
        }

        if (hasHdrpNameOrEditor && !hasUrpPipelineTag && !hasBuiltInLightMode)
        {
            return BuildResult(ShaderOrigin.HDRP, ClassificationConfidence.Medium, signals);
        }

        // 3. SRP / URP Handwritten
        if (hasUrpPipelineTag)
        {
            bool corroborated = hasUniversalMaterialType || hasUrpLightMode || hasSrpSupportLightMode || hasUrpName || hasSharedShadowOrMeta;
            return BuildResult(
                ShaderOrigin.SrpHandwritten,
                corroborated ? ClassificationConfidence.High : ClassificationConfidence.Medium,
                signals);
        }

        if (hasUrpLightMode || hasUrpName)
        {
            return BuildResult(ShaderOrigin.SrpHandwritten, ClassificationConfidence.Medium, signals);
        }

        // 4. Built-in RP
        if (hasBuiltInLightMode || isLegacyScript)
        {
            return BuildResult(ShaderOrigin.BuiltInRP, ClassificationConfidence.High, signals);
        }

        if (hasBuiltInName || isPreSrpVersion)
        {
            return BuildResult(ShaderOrigin.BuiltInRP, ClassificationConfidence.Medium, signals);
        }

        if (hasSharedShadowOrMeta && !hasUrpPipelineTag && !hasHdrpPipelineTag)
        {
            return BuildResult(ShaderOrigin.BuiltInRP, ClassificationConfidence.Low, signals);
        }

        return BuildResult(ShaderOrigin.Unknown, ClassificationConfidence.Low, signals);
    }

    private static ShaderClassification BuildResult(
        ShaderOrigin origin,
        ClassificationConfidence confidence,
        List<string> signals)
    {
        return new ShaderClassification(
            origin,
            confidence,
            signals,
            $"likely {origin} ({confidence} confidence)");
    }

    private static bool IsGuidLikePropertyName(string propName) =>
        !string.IsNullOrEmpty(propName) &&
        (Guid32HexRegex().IsMatch(propName) || HexSuffixRegex().IsMatch(propName));

    [GeneratedRegex(@"[0-9a-fA-F]{32}", RegexOptions.Compiled)]
    private static partial Regex Guid32HexRegex();

    [GeneratedRegex(@"_[0-9a-fA-F]{8,}$", RegexOptions.Compiled)]
    private static partial Regex HexSuffixRegex();
}
