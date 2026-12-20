using System.Globalization;
using System.Text.RegularExpressions;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Conversion;

/// <summary>
/// Restores real HLSL semantics on non-DXBC (GLSL / GLES / SPIR-V) SPIRV-Cross outputs using
/// Unity's HLSLcc naming conventions and GLSL/SPIR-V builtin names.
///
/// Read-only reference citations (conventions only, no code copied):
/// - ../HLSLcc-master/src/toGLSL.cpp:28-91 (ToGLSL::SetIOPrefixes: in_, vs_, hs_, ds_, gs_)
/// - ../HLSLcc-master/src/HLSLCrossCompilerContext.cpp:169-277
///   (GetDeclaredInputName / GetDeclaredOutputName: &lt;prefix&gt;&lt;semanticName&gt;&lt;semanticIndex&gt;)
/// - ../HLSLcc-master/src/toGLSLDeclaration.cpp:2188-2207, 3775-3860
///   (TranslateSystemValue: gl_Position, gl_FragCoord, gl_FragDepth, gl_VertexID/gl_VertexIndex,
///    gl_InstanceID/gl_InstanceIndex, gl_FrontFacing, gl_PrimitiveID/gl_PrimitiveIDIn,
///    gl_SampleID, gl_Layer, gl_ViewportIndex)
/// - ../HLSLcc-master/src/decode.cpp:549 (SV_Target)
///
/// Never guesses: fields whose names do not encode a recognized semantic (e.g., stripped SPIR-V
/// _11 / _9) keep their existing generic semantic and receive a trailing "// semantics unresolved"
/// comment.
/// </summary>
public static partial class HlslNonDxbcSemanticRestorer
{
    public sealed record NonDxbcRestoreResult(
        string Hlsl,
        int ReplacedCount,
        int ResolvedCount,
        int UnresolvedCount,
        IReadOnlyList<string> Notes);

    private static readonly string[] HlslccPrefixes = ["in_", "vs_", "hs_", "ds_", "gs_", "patch"];

    private static readonly HashSet<string> RecognizedSemantics = new(StringComparer.OrdinalIgnoreCase)
    {
        "POSITION",
        "NORMAL",
        "TANGENT",
        "BINORMAL",
        "COLOR",
        "TEXCOORD",
        "BLENDWEIGHT",
        "BLENDWEIGHTS",
        "BLENDINDICES",
        "PSIZE",
        "FOG",
        "TESSFACTOR",
        "POSITIONT",
        "SV_POSITION",
        "SV_TARGET",
        "SV_DEPTH",
        "SV_DEPTHGREATEREQUAL",
        "SV_DEPTHLESSEQUAL",
        "SV_ISFRONTFACE",
        "SV_VERTEXID",
        "SV_INSTANCEID",
        "SV_PRIMITIVEID",
        "SV_SAMPLEINDEX",
        "SV_COVERAGE",
        "SV_RENDERTARGETARRAYINDEX",
        "SV_VIEWPORTARRAYINDEX",
        "SV_CLIPDISTANCE",
        "SV_CULLDISTANCE"
    };

    private static readonly Dictionary<string, (string SemanticName, uint Index)> BuiltinFieldMap =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["gl_Position"] = ("SV_POSITION", 0),
            ["gl_FragCoord"] = ("SV_POSITION", 0),
            ["gl_FragDepth"] = ("SV_DEPTH", 0),
            ["gl_VertexID"] = ("SV_VERTEXID", 0),
            ["gl_VertexIndex"] = ("SV_VERTEXID", 0),
            ["gl_InstanceID"] = ("SV_INSTANCEID", 0),
            ["gl_InstanceIndex"] = ("SV_INSTANCEID", 0),
            ["gl_FrontFacing"] = ("SV_ISFRONTFACE", 0),
            ["gl_PrimitiveID"] = ("SV_PRIMITIVEID", 0),
            ["gl_PrimitiveIDIn"] = ("SV_PRIMITIVEID", 0),
            ["gl_SampleID"] = ("SV_SAMPLEINDEX", 0),
            ["gl_Layer"] = ("SV_RENDERTARGETARRAYINDEX", 0),
            ["gl_ViewportIndex"] = ("SV_VIEWPORTARRAYINDEX", 0)
        };

    public static NonDxbcRestoreResult RestoreSemantics(string hlsl, ShaderStage stage)
    {
        if (string.IsNullOrEmpty(hlsl))
        {
            return new NonDxbcRestoreResult(hlsl, 0, 0, 0, []);
        }

        int replaced = 0;
        int resolved = 0;
        int unresolved = 0;
        var notes = new List<string>();

        string updated = StructBlockRegex().Replace(hlsl, match =>
        {
            string structName = match.Groups["name"].Value;
            string body = match.Groups["body"].Value;

            // Two-pass resolution so we NEVER emit duplicate semantics (including TEXCOORD<n>).
            // Pass 1: Reserve all semantics that will be kept unchanged:
            //   - SV_* system-value semantics
            //   - existing semantics on fields that already match their target name
            //   - existing semantics on unresolved fields (so a renamed field cannot collide with them)
            var fieldMatches = FieldSemanticRegex().Matches(body);
            var reservedSemantics = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var proposedByIndex = new (bool IsSystemValue, bool HasTarget, string TargetName, uint TargetIdx, string TargetKey, string TargetFull, string CurrentKey, string CurrentFull)[fieldMatches.Count];

            for (int i = 0; i < fieldMatches.Count; i++)
            {
                Match fm = fieldMatches[i];
                string fieldName = fm.Groups["fieldName"].Value;
                string existingSem = fm.Groups["sem"].Value;
                string existingIdxStr = fm.Groups["idx"].Value;
                string currentKey = NormalizeKey(existingSem, existingIdxStr);
                string currentFull = string.IsNullOrEmpty(existingIdxStr)
                    ? existingSem
                    : existingSem + existingIdxStr;

                if (existingSem.StartsWith("SV_", StringComparison.OrdinalIgnoreCase))
                {
                    reservedSemantics.Add(currentKey);
                    proposedByIndex[i] = (true, false, string.Empty, 0, string.Empty, string.Empty, currentKey, currentFull);
                }
                else if (TryResolveSemanticFromFieldName(fieldName, out string targetSemName, out uint targetIdx))
                {
                    string targetKey = $"{targetSemName.ToUpperInvariant()}:{targetIdx}";
                    string targetFull = FormatSemantic(targetSemName, targetIdx);
                    if (string.Equals(currentFull, targetFull, StringComparison.OrdinalIgnoreCase))
                    {
                        reservedSemantics.Add(currentKey);
                    }
                    proposedByIndex[i] = (false, true, targetSemName, targetIdx, targetKey, targetFull, currentKey, currentFull);
                }
                else
                {
                    reservedSemantics.Add(currentKey);
                    proposedByIndex[i] = (false, false, string.Empty, 0, string.Empty, string.Empty, currentKey, currentFull);
                }
            }

            // Pass 2: Apply replacements while ensuring every field ends with a unique semantic key.
            var emittedSemantics = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int idxCounter = 0;
            string newBody = FieldSemanticRegex().Replace(body, fieldMatch =>
            {
                var info = proposedByIndex[idxCounter++];
                string suffix = fieldMatch.Groups["suffix"].Value;

                if (info.IsSystemValue)
                {
                    emittedSemantics.Add(info.CurrentKey);
                    resolved++;
                    return fieldMatch.Value;
                }

                if (info.HasTarget)
                {
                    if (string.Equals(info.CurrentFull, info.TargetFull, StringComparison.OrdinalIgnoreCase))
                    {
                        emittedSemantics.Add(info.CurrentKey);
                        resolved++;
                        return fieldMatch.Value;
                    }

                    // Can claim target only if not already reserved by another kept field and not yet emitted.
                    if (!reservedSemantics.Contains(info.TargetKey) && emittedSemantics.Add(info.TargetKey))
                    {
                        replaced++;
                        resolved++;
                        notes.Add($"{structName}.{fieldMatch.Groups["fieldName"].Value}: {info.CurrentFull} -> {info.TargetFull}");
                        return $"{fieldMatch.Groups["decl"].Value}{fieldMatch.Groups["prefix"].Value}{info.TargetFull}{suffix}";
                    }

                    // Collision: keep original semantic slot (preserving VS<->FS location parity) and flag unresolved.
                    if (emittedSemantics.Add(info.CurrentKey))
                    {
                        unresolved++;
                        notes.Add($"{structName}.{fieldMatch.Groups["fieldName"].Value}: target '{info.TargetFull}' already used; kept '{info.CurrentFull}'");
                        return AppendUnresolvedComment(fieldMatch.Value, suffix);
                    }

                    // Even original slot collided; pick next free TEXCOORD index so fxc stays valid.
                    uint freeIdx = NextFreeTexcoordIndex(reservedSemantics, emittedSemantics);
                    string freeFull = FormatSemantic("TEXCOORD", freeIdx);
                    emittedSemantics.Add($"TEXCOORD:{freeIdx}");
                    unresolved++;
                    notes.Add($"{structName}.{fieldMatch.Groups["fieldName"].Value}: target '{info.TargetFull}' and '{info.CurrentFull}' already used; moved to '{freeFull}'");
                    return AppendUnresolvedComment($"{fieldMatch.Groups["decl"].Value}{fieldMatch.Groups["prefix"].Value}{freeFull}{suffix}", suffix);
                }

                // Do not guess semantics for stripped/generic field names (e.g. _11, _9).
                if (!fieldMatch.Groups["sem"].Value.Equals("TEXCOORD", StringComparison.OrdinalIgnoreCase))
                {
                    emittedSemantics.Add(info.CurrentKey);
                    resolved++;
                    return fieldMatch.Value;
                }

                emittedSemantics.Add(info.CurrentKey);
                unresolved++;
                notes.Add($"{structName}.{fieldMatch.Groups["fieldName"].Value}: semantics unresolved (kept '{info.CurrentFull}')");
                return AppendUnresolvedComment(fieldMatch.Value, suffix);
            });

            return match.Groups["header"].Value + newBody + match.Groups["footer"].Value;
        });

        return new NonDxbcRestoreResult(updated, replaced, resolved, unresolved, notes);
    }

    public static bool TryResolveSemanticFromFieldName(
        string fieldName,
        out string semanticName,
        out uint semanticIndex)
    {
        semanticName = string.Empty;
        semanticIndex = 0;

        if (string.IsNullOrWhiteSpace(fieldName))
        {
            return false;
        }

        string name = fieldName.Trim();

        // Direct GLSL/SPIR-V builtin match (also allow SPIRV-Cross _1 suffix).
        string strippedBuiltin = Regex.Replace(name, @"_\d+$", string.Empty);
        if (BuiltinFieldMap.TryGetValue(name, out var builtin) ||
            BuiltinFieldMap.TryGetValue(strippedBuiltin, out builtin))
        {
            semanticName = builtin.SemanticName;
            semanticIndex = builtin.Index;
            return true;
        }

        // Strip HLSLcc IO prefixes (in_, vs_, hs_, ds_, gs_, patch) per toGLSL.cpp:28-91.
        string candidate = name;
        foreach (string prefix in HlslccPrefixes)
        {
            if (candidate.StartsWith(prefix, StringComparison.Ordinal))
            {
                candidate = candidate[prefix.Length..];
                break;
            }
        }

        // Also handle SPIRV-Cross duplicate-name suffix like "_1" (e.g., "TEXCOORD0_1", "in_TEXCOORD0_1").
        string withoutDupSuffix = Regex.Replace(candidate, @"_\d+$", string.Empty);
        if (TryParseSemanticToken(candidate, out semanticName, out semanticIndex) ||
            (withoutDupSuffix != candidate && TryParseSemanticToken(withoutDupSuffix, out semanticName, out semanticIndex)))
        {
            return true;
        }

        return false;
    }

    private static bool TryParseSemanticToken(string token, out string semanticName, out uint semanticIndex)
    {
        semanticName = string.Empty;
        semanticIndex = 0;

        Match m = SemanticTokenRegex().Match(token);
        if (!m.Success)
        {
            return false;
        }

        string baseName = m.Groups["sem"].Value;
        if (!RecognizedSemantics.Contains(baseName))
        {
            return false;
        }

        semanticName = baseName.ToUpperInvariant();
        semanticIndex = string.IsNullOrEmpty(m.Groups["idx"].Value)
            ? 0u
            : uint.Parse(m.Groups["idx"].Value, CultureInfo.InvariantCulture);
        return true;
    }

    private static string AppendUnresolvedComment(string original, string suffix)
    {
        if (original.Contains("semantics unresolved", StringComparison.OrdinalIgnoreCase))
        {
            return original;
        }
        return original + " // semantics unresolved";
    }

    private static string NormalizeKey(string name, string indexStr)
    {
        uint idx = string.IsNullOrEmpty(indexStr) ? 0u : uint.Parse(indexStr, CultureInfo.InvariantCulture);
        return $"{name.Trim().ToUpperInvariant()}:{idx}";
    }

    private static uint NextFreeTexcoordIndex(HashSet<string> reserved, HashSet<string> emitted)
    {
        for (uint k = 0; k < 64; k++)
        {
            string key = $"TEXCOORD:{k}";
            if (!reserved.Contains(key) && !emitted.Contains(key))
            {
                return k;
            }
        }
        return 63;
    }

    private static string FormatSemantic(string upperName, uint index)
    {
        string canonical = upperName switch
        {
            "SV_POSITION" => "SV_Position",
            "SV_TARGET" => "SV_Target",
            "SV_DEPTH" => "SV_Depth",
            "SV_DEPTHGREATEREQUAL" => "SV_DepthGreaterEqual",
            "SV_DEPTHLESSEQUAL" => "SV_DepthLessEqual",
            "SV_ISFRONTFACE" => "SV_IsFrontFace",
            "SV_VERTEXID" => "SV_VertexID",
            "SV_INSTANCEID" => "SV_InstanceID",
            "SV_PRIMITIVEID" => "SV_PrimitiveID",
            "SV_SAMPLEINDEX" => "SV_SampleIndex",
            "SV_COVERAGE" => "SV_Coverage",
            "SV_CLIPDISTANCE" => "SV_ClipDistance",
            "SV_CULLDISTANCE" => "SV_CullDistance",
            "SV_RENDERTARGETARRAYINDEX" => "SV_RenderTargetArrayIndex",
            "SV_VIEWPORTARRAYINDEX" => "SV_ViewportArrayIndex",
            _ => upperName
        };

        bool alwaysIncludeIndex = upperName is "TEXCOORD" or "COLOR" or "SV_TARGET";
        return alwaysIncludeIndex || index > 0
            ? $"{canonical}{index.ToString(CultureInfo.InvariantCulture)}"
            : canonical;
    }

    [GeneratedRegex(@"(?<header>struct\s+(?<name>SPIRV_Cross_(?:Input|Output))\s*\{)(?<body>[^}]*)(?<footer>\};)", RegexOptions.Compiled)]
    private static partial Regex StructBlockRegex();

    [GeneratedRegex(@"(?<decl>(?:(?:precise|noperspective|nointerpolation|centroid|sample|linear)\s+)*(?<fieldType>[A-Za-z_][A-Za-z0-9_]*)\s+(?<fieldName>[A-Za-z_][A-Za-z0-9_]*))(?<prefix>\s*:\s*)(?<sem>[A-Za-z_][A-Za-z0-9_]*?)(?<idx>[0-9]*)(?<suffix>\s*;)", RegexOptions.Compiled)]
    private static partial Regex FieldSemanticRegex();

    [GeneratedRegex(@"^(?<sem>[A-Za-z_]+?)(?<idx>[0-9]*)$", RegexOptions.Compiled)]
    private static partial Regex SemanticTokenRegex();
}
