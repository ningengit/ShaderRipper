using System.Text.RegularExpressions;

namespace ShaderRipper.Core.PostProcessing;

/// <summary>
/// Optional readability-only macro re-folding pass (disabled by default via AppSettings.EnableMacroRefolding).
/// Only exact textual matches derived from verified Unity CGIncludes and Core SRP ShaderLibrary definitions are folded;
/// partial or fuzzy patterns are never altered.
/// </summary>
public static partial class HlslMacroRefolder
{
    public static string Refold(string hlsl, bool enabled)
    {
        if (!enabled || string.IsNullOrEmpty(hlsl))
        {
            return hlsl;
        }

        string result = hlsl;
        result = TransformTexParenRegex().Replace(result, "TRANSFORM_TEX(${tex}, ${name})");
        result = TransformTexBareRegex().Replace(result, "TRANSFORM_TEX(${tex}, ${name})");
        result = UnityObjectToClipPosRegex().Replace(result, "UnityObjectToClipPos(${pos})");
        result = UnityWorldToClipPosRegex().Replace(result, "UnityWorldToClipPos(${pos})");
        result = UnityObjectToWorldNormalRegex().Replace(result, "UnityObjectToWorldNormal(${norm})");
        result = UnityObjectToWorldDirRegex().Replace(result, "UnityObjectToWorldDir(${dir})");
        result = UnityWorldSpaceViewDirRegex().Replace(result, "${prefix}UnityWorldSpaceViewDir(${pos})");
        result = TransformObjectToHClipRegex().Replace(result, "TransformObjectToHClip(${pos})");
        result = TransformObjectToWorldRegex().Replace(result, "TransformObjectToWorld(${pos})");
        return result;
    }

    // Source: Editor/Data/CGIncludes/UnityCG.cginc:442
    // #define TRANSFORM_TEX(tex,name) (tex.xy * name##_ST.xy + name##_ST.zw)
    [GeneratedRegex(@"\(\s*(?<tex>[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*)\.xy\s*\*\s*(?<name>[A-Za-z_][A-Za-z0-9_]*)_ST\.xy\s*\+\s*\k<name>_ST\.zw\s*\)", RegexOptions.Compiled)]
    private static partial Regex TransformTexParenRegex();

    // Unparenthesized form after compiler constant/parenthesis stripping: tex.xy * name_ST.xy + name_ST.zw
    [GeneratedRegex(@"(?<tex>[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*)\.xy\s*\*\s*(?<name>[A-Za-z_][A-Za-z0-9_]*)_ST\.xy\s*\+\s*\k<name>_ST\.zw\b", RegexOptions.Compiled)]
    private static partial Regex TransformTexBareRegex();

    // Source: Editor/Data/CGIncludes/UnityShaderUtilities.cginc:50
    // return mul(UNITY_MATRIX_VP, mul(unity_ObjectToWorld, float4(pos, 1.0)));
    [GeneratedRegex(@"mul\(\s*UNITY_MATRIX_VP\s*,\s*mul\(\s*unity_ObjectToWorld\s*,\s*float4\(\s*(?<pos>[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*)\s*,\s*(?:1\.0+[fFhH]?|1(?![0-9.]))\s*\)\s*\)\s*\)", RegexOptions.Compiled)]
    private static partial Regex UnityObjectToClipPosRegex();

    // Source: Editor/Data/CGIncludes/UnityCG.cginc:139
    // return mul(UNITY_MATRIX_VP, float4(pos, 1.0));
    [GeneratedRegex(@"mul\(\s*UNITY_MATRIX_VP\s*,\s*float4\(\s*(?<pos>[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*)\s*,\s*(?:1\.0+[fFhH]?|1(?![0-9.]))\s*\)\s*\)", RegexOptions.Compiled)]
    private static partial Regex UnityWorldToClipPosRegex();

    // Source: Editor/Data/CGIncludes/UnityCG.cginc:183
    // return normalize(mul(norm, (float3x3)unity_WorldToObject));
    [GeneratedRegex(@"normalize\(\s*mul\(\s*(?<norm>[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*)\s*,\s*\(\s*float3x3\s*\)\s*unity_WorldToObject\s*\)\s*\)", RegexOptions.Compiled)]
    private static partial Regex UnityObjectToWorldNormalRegex();

    // Source: Editor/Data/CGIncludes/UnityCG.cginc:167
    // return normalize(mul((float3x3)unity_ObjectToWorld, dir));
    [GeneratedRegex(@"normalize\(\s*mul\(\s*\(\s*float3x3\s*\)\s*unity_ObjectToWorld\s*,\s*(?<dir>[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*)\s*\)\s*\)", RegexOptions.Compiled)]
    private static partial Regex UnityObjectToWorldDirRegex();

    // Source: Editor/Data/CGIncludes/UnityCG.cginc:227
    // return _WorldSpaceCameraPos.xyz - worldPos;
    [GeneratedRegex(@"(?<prefix>(?:=|\(|return|,)\s*)_WorldSpaceCameraPos\.xyz\s*-\s*(?<pos>[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*)\b(?=\s*[;\),])", RegexOptions.Compiled)]
    private static partial Regex UnityWorldSpaceViewDirRegex();

    // Source: com.unity.render-pipelines.core/ShaderLibrary/SpaceTransforms.hlsl:111
    // return mul(GetWorldToHClipMatrix(), mul(GetObjectToWorldMatrix(), float4(positionOS, 1.0)));
    [GeneratedRegex(@"mul\(\s*GetWorldToHClipMatrix\(\s*\)\s*,\s*mul\(\s*GetObjectToWorldMatrix\(\s*\)\s*,\s*float4\(\s*(?<pos>[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*)\s*,\s*(?:1\.0+[fFhH]?|1(?![0-9.]))\s*\)\s*\)\s*\)", RegexOptions.Compiled)]
    private static partial Regex TransformObjectToHClipRegex();

    // Source: com.unity.render-pipelines.core/ShaderLibrary/SpaceTransforms.hlsl:84
    // return mul(GetObjectToWorldMatrix(), float4(positionOS, 1.0)).xyz;
    [GeneratedRegex(@"mul\(\s*GetObjectToWorldMatrix\(\s*\)\s*,\s*float4\(\s*(?<pos>[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*)\s*,\s*(?:1\.0+[fFhH]?|1(?![0-9.]))\s*\)\s*\)\.xyz", RegexOptions.Compiled)]
    private static partial Regex TransformObjectToWorldRegex();
}
