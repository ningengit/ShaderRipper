namespace ShaderRipper.Core.Export;

/// <summary>
/// Canonicalizes known ShaderLab tag keys and LightMode values through fixed lookup tables
/// verified against Unity URP and ShaderGraph package sources on this machine.
/// Unknown tag keys and values are returned verbatim as stored.
/// </summary>
public static class ShaderLabTagCanonicalizer
{
    // Verified casing from Unity packages on this machine:
    // - Queue, RenderType, RenderPipeline, UniversalMaterialType, IgnoreProjector, LightMode:
    //   com.unity.render-pipelines.universal/Shaders/Lit.shader
    // - PreviewType, CanUseSpriteAtlas:
    //   com.unity.render-pipelines.universal/Shaders/2D/Sprite-Mask.shader
    // - DisableBatching:
    //   com.unity.render-pipelines.universal/Shaders/Nature/SpeedTree7.shader
    private static readonly Dictionary<string, string> CanonicalKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Queue"] = "Queue",
        ["RenderType"] = "RenderType",
        ["IgnoreProjector"] = "IgnoreProjector",
        ["LightMode"] = "LightMode",
        ["RenderPipeline"] = "RenderPipeline",
        ["PreviewType"] = "PreviewType",
        ["DisableBatching"] = "DisableBatching",
        ["ForceNoShadowCasting"] = "ForceNoShadowCasting",
        ["CanUseSpriteAtlas"] = "CanUseSpriteAtlas",
        ["UniversalMaterialType"] = "UniversalMaterialType"
    };

    // Verified LightMode values from:
    // - URP Lit/BakedLit/Particles shaders & Editor/ShaderGraph/Targets/UniversalTarget.cs & UniversalLitSubTarget.cs
    // - Built-in Render Pipeline ShaderGraph targets: com.unity.shadergraph@252b8708cdbf/Editor/Generation/Targets/BuiltIn/Editor/ShaderGraph/Targets/BuiltInLitSubTarget.cs & BuiltInTarget.cs
    private static readonly Dictionary<string, string> CanonicalLightModeValues = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ShadowCaster"] = "ShadowCaster",
        ["DepthOnly"] = "DepthOnly",
        ["DepthNormals"] = "DepthNormals",
        ["DepthNormalsOnly"] = "DepthNormalsOnly",
        ["UniversalForward"] = "UniversalForward",
        ["UniversalForwardOnly"] = "UniversalForwardOnly",
        ["UniversalGBuffer"] = "UniversalGBuffer",
        ["Universal2D"] = "Universal2D",
        ["SRPDefaultUnlit"] = "SRPDefaultUnlit",
        ["Meta"] = "Meta",
        ["MotionVectors"] = "MotionVectors",
        ["XRMotionVectors"] = "XRMotionVectors",
        ["ForwardBase"] = "ForwardBase",
        ["ForwardAdd"] = "ForwardAdd",
        ["Deferred"] = "Deferred",
        ["SceneSelectionPass"] = "SceneSelectionPass",
        ["ScenePickingPass"] = "ScenePickingPass",
        ["Picking"] = "Picking",
        ["Always"] = "Always",
        ["Vertex"] = "Vertex",
        ["VertexLM"] = "VertexLM",
        ["VertexLMRGBM"] = "VertexLMRGBM",
        ["PrepassBase"] = "PrepassBase",
        ["PrepassFinal"] = "PrepassFinal",
        ["ShadowCollector"] = "ShadowCollector"
    };

    public static string CanonicalizeKey(string key)
    {
        if (string.IsNullOrEmpty(key)) return key;
        return CanonicalKeys.TryGetValue(key, out string? canonical) ? canonical : key;
    }

    public static string CanonicalizeValue(string canonicalKey, string value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        if (string.Equals(canonicalKey, "LightMode", StringComparison.OrdinalIgnoreCase) &&
            CanonicalLightModeValues.TryGetValue(value, out string? canonicalLm))
        {
            return canonicalLm;
        }
        return value;
    }

    public static (string Key, string Value) Canonicalize(string key, string value)
    {
        string canonKey = CanonicalizeKey(key);
        string canonVal = CanonicalizeValue(canonKey, value);
        return (canonKey, canonVal);
    }
}
