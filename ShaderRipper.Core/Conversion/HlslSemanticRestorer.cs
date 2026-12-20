using System.Globalization;
using System.Text.RegularExpressions;
using DXDecompiler;
using DXDecompiler.Chunks.Common;
using DXDecompiler.Chunks.Xsgn;

namespace ShaderRipper.Core.Conversion;

/// <summary>
/// Restores original DXBC ISGN/OSGN semantics onto SPIRV-Cross HLSL
/// SPIRV_Cross_Input and SPIRV_Cross_Output struct declarations.
/// Component-mask-aware: when multiple parameters share one D3D register
/// (e.g., TEXCOORD0.xy and TEXCOORD1.zw both packed in r2), each struct field
/// is matched to its corresponding signature entry in component-mask order.
/// </summary>
public static partial class HlslSemanticRestorer
{
    public sealed record RestoreResult(
        string Hlsl,
        int InputSemanticsReplaced,
        int OutputSemanticsReplaced,
        IReadOnlyList<string> Notes);

    public static RestoreResult RestoreSemantics(string hlsl, BytecodeContainer originalDxbc)
    {
        ArgumentNullException.ThrowIfNull(originalDxbc);
        if (string.IsNullOrEmpty(hlsl))
        {
            return new RestoreResult(hlsl, 0, 0, []);
        }

        var notes = new List<string>();
        var inputByReg = BuildSignatureMap(originalDxbc.InputSignature);
        var outputByReg = BuildSignatureMap(originalDxbc.OutputSignature);

        int inputReplaced = 0;
        int outputReplaced = 0;

        string result = StructBlockRegex().Replace(hlsl, match =>
        {
            string structName = match.Groups["name"].Value;
            string body = match.Groups["body"].Value;

            bool isInput = string.Equals(structName, "SPIRV_Cross_Input", StringComparison.Ordinal);
            bool isOutput = string.Equals(structName, "SPIRV_Cross_Output", StringComparison.Ordinal);
            if (!isInput && !isOutput)
            {
                return match.Value;
            }

            Dictionary<uint, List<SignatureParameterDescription>> map = isInput ? inputByReg : outputByReg;
            if (map.Count == 0)
            {
                return match.Value;
            }

            // Track already-used semantic keys (all non-TEXCOORD semantics that will not be rewritten)
            // AND per-register consumed signature slots so packed fields each get a unique semantic.
            var usedSemantics = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match existingMatch in FieldSemanticRegex().Matches(body))
            {
                string sem = existingMatch.Groups["sem"].Value;
                string idx = existingMatch.Groups["idx"].Value;
                if (!string.Equals(sem, "TEXCOORD", StringComparison.OrdinalIgnoreCase))
                {
                    usedSemantics.Add(NormalizeSemanticKey(sem, idx));
                }
            }

            var consumedByReg = new Dictionary<uint, HashSet<int>>();

            string updatedBody = FieldSemanticRegex().Replace(body, fieldMatch =>
            {
                string existingSemantic = fieldMatch.Groups["sem"].Value;
                string existingIndexStr = fieldMatch.Groups["idx"].Value;

                if (existingSemantic.StartsWith("SV_", StringComparison.OrdinalIgnoreCase))
                {
                    return fieldMatch.Value;
                }

                if (!string.Equals(existingSemantic, "TEXCOORD", StringComparison.OrdinalIgnoreCase))
                {
                    return fieldMatch.Value;
                }

                uint loc = string.IsNullOrEmpty(existingIndexStr)
                    ? 0u
                    : uint.Parse(existingIndexStr, CultureInfo.InvariantCulture);

                if (!map.TryGetValue(loc, out List<SignatureParameterDescription>? candidates) || candidates.Count == 0)
                {
                    return fieldMatch.Value;
                }

                if (!consumedByReg.TryGetValue(loc, out HashSet<int>? consumed))
                {
                    consumed = [];
                    consumedByReg[loc] = consumed;
                }

                int chosenIdx = ChooseSignatureCandidate(
                    candidates,
                    consumed,
                    usedSemantics,
                    fieldMatch.Groups["fieldName"].Value,
                    fieldMatch.Groups["fieldType"].Value);

                if (chosenIdx < 0)
                {
                    notes.Add($"{structName}.loc{loc}: no unused unique semantic available for '{fieldMatch.Groups["fieldName"].Value}'");
                    return fieldMatch.Value;
                }

                SignatureParameterDescription sig = candidates[chosenIdx];
                consumed.Add(chosenIdx);

                string targetSemantic = FormatSemantic(sig);
                string targetKey = $"{sig.SemanticName.Trim().ToUpperInvariant()}:{sig.SemanticIndex}";
                usedSemantics.Add(targetKey);

                string currentFull = string.IsNullOrEmpty(existingIndexStr)
                    ? existingSemantic
                    : existingSemantic + existingIndexStr;

                if (string.Equals(currentFull, targetSemantic, StringComparison.OrdinalIgnoreCase))
                {
                    return fieldMatch.Value;
                }

                if (isInput)
                {
                    inputReplaced++;
                }
                else
                {
                    outputReplaced++;
                }

                notes.Add($"{structName}.loc{loc}({fieldMatch.Groups["fieldName"].Value}): {currentFull} -> {targetSemantic} [mask={sig.Mask}]");
                return $"{fieldMatch.Groups["decl"].Value}{fieldMatch.Groups["prefix"].Value}{targetSemantic}{fieldMatch.Groups["suffix"].Value}";
            });

            return match.Groups["header"].Value + updatedBody + match.Groups["footer"].Value;
        });

        return new RestoreResult(result, inputReplaced, outputReplaced, notes);
    }

    private static int ChooseSignatureCandidate(
        List<SignatureParameterDescription> candidates,
        HashSet<int> consumed,
        HashSet<string> usedSemantics,
        string fieldName,
        string fieldType)
    {
        // Pass 1: exact match by stripped SPIRV-Cross debug field name (e.g., "TEXCOORD6" or "TEXCOORD_1" -> "TEXCOORD0").
        string? normalizedFieldSem = TryExtractDebugNameSemanticKey(fieldName);
        if (normalizedFieldSem is not null)
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                if (consumed.Contains(i)) continue;
                SignatureParameterDescription p = candidates[i];
                string key = $"{p.SemanticName.Trim().ToUpperInvariant()}:{p.SemanticIndex}";
                if (string.Equals(key, normalizedFieldSem, StringComparison.OrdinalIgnoreCase) &&
                    !usedSemantics.Contains(key))
                {
                    return i;
                }
            }
        }

        // Pass 2: match by component count + mask order (handles packed Xy + Zw or Xyz + W).
        int fieldComponents = GetHlslComponentCount(fieldType);
        if (fieldComponents > 0)
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                if (consumed.Contains(i)) continue;
                SignatureParameterDescription p = candidates[i];
                string key = $"{p.SemanticName.Trim().ToUpperInvariant()}:{p.SemanticIndex}";
                if (usedSemantics.Contains(key)) continue;
                if (CountMaskComponents(p.Mask) == fieldComponents)
                {
                    return i;
                }
            }
        }

        // Pass 3: first unused candidate in ascending component-mask order.
        for (int i = 0; i < candidates.Count; i++)
        {
            if (consumed.Contains(i)) continue;
            SignatureParameterDescription p = candidates[i];
            string key = $"{p.SemanticName.Trim().ToUpperInvariant()}:{p.SemanticIndex}";
            if (!usedSemantics.Contains(key))
            {
                return i;
            }
        }

        return -1;
    }

    private static string? TryExtractDebugNameSemanticKey(string fieldName)
    {
        string cleaned = Regex.Replace(fieldName.Trim(), @"_\d+$", string.Empty);
        Match m = DebugNameSemanticRegex().Match(cleaned);
        if (!m.Success)
        {
            return null;
        }

        string sem = m.Groups["sem"].Value.ToUpperInvariant();
        uint idx = string.IsNullOrEmpty(m.Groups["idx"].Value)
            ? 0u
            : uint.Parse(m.Groups["idx"].Value, CultureInfo.InvariantCulture);
        return $"{sem}:{idx}";
    }

    private static int GetHlslComponentCount(string hlslType)
    {
        string t = hlslType.Trim();
        if (t.EndsWith('4')) return 4;
        if (t.EndsWith('3')) return 3;
        if (t.EndsWith('2')) return 2;
        if (t is "float" or "int" or "uint" or "half" or "bool") return 1;
        return 0;
    }

    private static int CountMaskComponents(ComponentMask mask)
    {
        int m = (int)mask & 0xF;
        int count = 0;
        while (m != 0)
        {
            count += m & 1;
            m >>= 1;
        }
        return count;
    }

    private static int LowestMaskBit(ComponentMask mask)
    {
        int m = (int)mask & 0xF;
        if (m == 0) return 99;
        for (int b = 0; b < 4; b++)
        {
            if ((m & (1 << b)) != 0) return b;
        }
        return 99;
    }

    private static Dictionary<uint, List<SignatureParameterDescription>> BuildSignatureMap(InputOutputSignatureChunk? chunk)
    {
        var map = new Dictionary<uint, List<SignatureParameterDescription>>();
        if (chunk?.Parameters is null)
        {
            return map;
        }

        foreach (SignatureParameterDescription param in chunk.Parameters)
        {
            if (!map.TryGetValue(param.Register, out List<SignatureParameterDescription>? list))
            {
                list = [];
                map[param.Register] = list;
            }
            list.Add(param);
        }

        foreach (List<SignatureParameterDescription> list in map.Values)
        {
            list.Sort((a, b) => LowestMaskBit(a.Mask).CompareTo(LowestMaskBit(b.Mask)));
        }

        return map;
    }

    private static string NormalizeSemanticKey(string name, string indexStr)
    {
        uint idx = string.IsNullOrEmpty(indexStr) ? 0u : uint.Parse(indexStr, CultureInfo.InvariantCulture);
        return $"{name.Trim().ToUpperInvariant()}:{idx}";
    }

    private static string FormatSemantic(SignatureParameterDescription param)
    {
        string rawName = param.SemanticName.Trim();
        string upper = rawName.ToUpperInvariant();
        string canonical = upper switch
        {
            "SV_POSITION" => "SV_Position",
            "SV_TARGET" => "SV_Target",
            "SV_DEPTH" => "SV_Depth",
            "SV_ISFRONTFACE" => "SV_IsFrontFace",
            "SV_VERTEXID" => "SV_VertexID",
            "SV_INSTANCEID" => "SV_InstanceID",
            "SV_PRIMITIVEID" => "SV_PrimitiveID",
            "SV_SAMPLEINDEX" => "SV_SampleIndex",
            "SV_COVERAGE" => "SV_Coverage",
            "SV_CLIPDISTANCE" => "SV_ClipDistance",
            "SV_CULLDISTANCE" => "SV_CullDistance",
            "SV_RENDERTARGETARRAYINDEX" => "SV_RenderTargetArrayIndex",
            _ => upper
        };

        bool alwaysIncludeIndex = upper is "TEXCOORD" or "COLOR" or "SV_TARGET";
        if (alwaysIncludeIndex || param.SemanticIndex > 0)
        {
            return $"{canonical}{param.SemanticIndex.ToString(CultureInfo.InvariantCulture)}";
        }

        return canonical;
    }

    [GeneratedRegex(@"(?<header>struct\s+(?<name>SPIRV_Cross_(?:Input|Output))\s*\{)(?<body>[^}]*)(?<footer>\};)", RegexOptions.Compiled)]
    private static partial Regex StructBlockRegex();

    [GeneratedRegex(@"(?<decl>(?:(?:precise|noperspective|nointerpolation|centroid|sample|linear)\s+)*(?<fieldType>[A-Za-z_][A-Za-z0-9_]*)\s+(?<fieldName>[A-Za-z_][A-Za-z0-9_]*))(?<prefix>\s*:\s*)(?<sem>[A-Za-z_][A-Za-z0-9_]*?)(?<idx>[0-9]*)(?<suffix>\s*;)", RegexOptions.Compiled)]
    private static partial Regex FieldSemanticRegex();

    [GeneratedRegex(@"^(?<sem>[A-Za-z_]+?)(?<idx>[0-9]*)$", RegexOptions.Compiled)]
    private static partial Regex DebugNameSemanticRegex();
}
