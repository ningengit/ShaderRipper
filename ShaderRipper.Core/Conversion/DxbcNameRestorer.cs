using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Conversion;

/// <summary>
/// Restores Unity cbuffer, member, matrix, texture, and sampler names on DXBC-origin
/// SPIRV-Cross HLSL using retained <see cref="ShaderProgramParameters"/> tables.
///
/// Rules:
/// - Named cbuffers (UnityPerMaterial, UnityPerDraw, UnityPerCamera, ...) preserve exact
///   Unity names, member offsets, and packoffset annotations for SRP Batcher compatibility.
/// - "$Globals" is emitted as loose top-level uniforms in exact ascending byte order so
///   FXC/Unity recreates "$Globals" with identical layout.
/// - Members are renamed ONLY on exact (byteOffset, byteSize, type) match; never partially
///   renamed. Unmatched or split/bitcast members keep generic names with an annotation comment.
/// - Matrices are renamed to row_major floatRx4 only when ALL consecutive float4 rows are present
///   and unsplit; references cbN_m(base+r) are rewritten to MatrixName[r].
/// - Samplers follow Unity's HLSLSupport.cginc:365 convention ("sampler" + texName) only when
///   explicitly linked in TextureParams.SamplerIndex. Unknown SamplerFlags are logged, not guessed.
///
/// Param type enum citation (read-only reference):
/// AssetRipper ShaderParamType.cs (0=Float, 1=Int, 2=Bool, 3=Half, 4=Short, 5=UInt).
/// </summary>
public static partial class DxbcNameRestorer
{
    public sealed record NameRestoreResult(
        string Hlsl,
        int CbuffersRenamed,
        int MembersRenamed,
        int MatricesRenamed,
        int TexturesRenamed,
        int SamplersRenamed,
        IReadOnlyList<string> Notes);

    private sealed record ParsedCbMember(
        string HlslType,
        string Name,
        int? ArrayCount,
        int Reg,
        int Comp,
        int ByteOffset,
        int ByteSize,
        string RawPackOffset,
        string FullLine);

    private static readonly HashSet<string> HlslReserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "main", "vert", "frag", "vert_main", "frag_main", "stage_input", "stage_output",
        "cbuffer", "struct", "static", "const", "uniform", "return", "if", "else", "for",
        "while", "do", "switch", "case", "default", "break", "continue", "discard",
        "float", "float2", "float3", "float4", "float2x2", "float3x3", "float4x4", "float3x4",
        "int", "int2", "int3", "int4", "uint", "uint2", "uint3", "uint4",
        "bool", "bool2", "bool3", "bool4", "half", "half2", "half3", "half4",
        "matrix", "vector", "min", "max", "clamp", "lerp", "dot", "cross", "mul", "mad",
        "sample", "point", "line", "triangle", "in", "out", "inout", "row_major", "column_major",
        "packoffset", "register", "linear", "centroid", "noperspective", "nointerpolation"
    };

    public static NameRestoreResult RestoreNames(string hlsl, ShaderProgramParameters? parameters)
    {
        if (string.IsNullOrEmpty(hlsl) || parameters is null)
        {
            return new NameRestoreResult(hlsl, 0, 0, 0, 0, 0, []);
        }

        string text = hlsl.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var notes = new List<string>();
        var renames = new List<(string OldName, string NewName)>();
        var usedSymbols = CollectExistingNonResourceSymbols(text);

        int cbRenamed = 0;
        int memRenamed = 0;
        int matRenamed = 0;
        int texRenamed = 0;
        int sampRenamed = 0;

        var cbBindBySlot = parameters.ConstantBufferBindings
            .GroupBy(b => b.BindIndex)
            .ToDictionary(g => g.Key, g => g.First().Name);
        var cbDefByName = parameters.ConstantBuffers
            .GroupBy(c => c.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var texBySlot = parameters.TextureParams
            .GroupBy(t => t.BindIndex)
            .ToDictionary(g => g.Key, g => g.First());
        var sampTexBySlot = parameters.TextureParams
            .Where(t => t.SamplerIndex >= 0 && !string.IsNullOrEmpty(t.Name))
            .GroupBy(t => t.SamplerIndex)
            .ToDictionary(g => g.Key, g => g.First());

        // 1. Rename cbuffers and their members (and convert $Globals to loose top-level uniforms).
        text = CbufferBlockRegex().Replace(text, match =>
        {
            string hlslCbName = match.Groups["name"].Value;
            if (string.Equals(hlslCbName, "SPIRV_Cross_VertexInfo", StringComparison.Ordinal))
            {
                return match.Value;
            }

            int slot = int.Parse(match.Groups["slot"].Value, CultureInfo.InvariantCulture);
            if (!cbBindBySlot.TryGetValue(slot, out string? unityCbName) || string.IsNullOrEmpty(unityCbName))
            {
                return match.Value;
            }

            bool isGlobals = string.Equals(unityCbName, "$Globals", StringComparison.Ordinal);
            bool hasDef = cbDefByName.TryGetValue(unityCbName, out ShaderConstantBuffer? cbDef);
            List<ParsedCbMember> members = ParseCbufferMembers(match.Groups["body"].Value);
            if (members.Count == 0)
            {
                return match.Value;
            }

            var outLines = new List<string>();
            var pendingComments = new List<string>();
            var consumedIndices = new HashSet<int>();
            int cursorByte = 0;

            for (int i = 0; i < members.Count; i++)
            {
                if (consumedIndices.Contains(i)) continue;
                ParsedCbMember m = members[i];

                // Try matrix match first (all RowCount consecutive unsplit float4 rows).
                if (hasDef && cbDef is not null && m.ArrayCount is null && m.HlslType == "float4" && m.Comp == 0)
                {
                    ShaderMatrixParam? matParam = cbDef.MatrixParams.FirstOrDefault(mp =>
                        mp.ByteOffset == m.ByteOffset &&
                        mp.ArraySize <= 1 &&
                        mp.RowCount is 3 or 4 &&
                        !string.IsNullOrEmpty(mp.Name));

                    if (matParam is not null && IsSafeIdentifier(matParam.Name, usedSymbols))
                    {
                        int rows = matParam.RowCount;
                        bool allMatch = true;
                        for (int r = 0; r < rows; r++)
                        {
                            if (i + r >= members.Count ||
                                members[i + r].ByteOffset != m.ByteOffset + r * 16 ||
                                members[i + r].HlslType != "float4" ||
                                members[i + r].ArrayCount is not null)
                            {
                                allMatch = false;
                                break;
                            }
                        }

                        if (allMatch)
                        {
                            usedSymbols.Add(matParam.Name);
                            for (int r = 0; r < rows; r++)
                            {
                                consumedIndices.Add(i + r);
                                renames.Add((members[i + r].Name, $"{matParam.Name}[{r}]"));
                            }

                            if (isGlobals)
                            {
                                AppendGapPadding(outLines, ref cursorByte, m.ByteOffset, $"_sr_pad_{slot}");
                                outLines.Add($"row_major float{rows}x4 {matParam.Name};");
                                cursorByte = m.ByteOffset + rows * 16;
                            }
                            else
                            {
                                outLines.Add($"    row_major float{rows}x4 {matParam.Name} : packoffset({m.RawPackOffset});");
                            }

                            matRenamed++;
                            continue;
                        }
                        else
                        {
                            int lastIdx = Math.Min(members.Count - 1, i + rows - 1);
                            pendingComments.Add($"// {m.Name}..{members[lastIdx].Name} = {matParam.Name} (float{rows}x4 @ byte {m.ByteOffset}; layout mismatch/split)");
                        }
                    }
                }

                // Try exact scalar/vector/array match.
                string emittedDecl = isGlobals
                    ? $"{m.HlslType} {m.Name}{(m.ArrayCount is int ac ? $"[{ac}]" : string.Empty)};"
                    : $"    {m.FullLine.Trim()}";

                if (hasDef && cbDef is not null)
                {
                    ShaderVectorParam? exactVec = cbDef.VectorParams.FirstOrDefault(vp =>
                        vp.ByteOffset == m.ByteOffset && !string.IsNullOrEmpty(vp.Name));

                    if (exactVec is not null)
                    {
                        int expectedDim = Math.Clamp((int)exactVec.Dim, 1, 4);
                        int expectedBytes = expectedDim * 4;
                        bool isCompatibleType = IsCompatibleVectorType(m.HlslType, exactVec.DataType, expectedDim);
                        bool isArrayMatch = exactVec.ArraySize > 1
                            ? m.ArrayCount == exactVec.ArraySize && isCompatibleType
                            : m.ArrayCount is null && m.ByteSize == expectedBytes && isCompatibleType;

                        if (isArrayMatch && IsSafeIdentifier(exactVec.Name, usedSymbols))
                        {
                            usedSymbols.Add(exactVec.Name);
                            renames.Add((m.Name, exactVec.Name));
                            string arrSuffix = m.ArrayCount is int arrC ? $"[{arrC}]" : string.Empty;
                            emittedDecl = isGlobals
                                ? $"{m.HlslType} {exactVec.Name}{arrSuffix};"
                                : $"    {m.HlslType} {exactVec.Name}{arrSuffix} : packoffset({m.RawPackOffset});";
                            memRenamed++;
                        }
                        else if (!isArrayMatch)
                        {
                            string expType = FormatExpectedVectorType(exactVec.DataType, expectedDim, exactVec.ArraySize);
                            pendingComments.Add($"// {m.Name} = {exactVec.Name} ({expType} @ byte {exactVec.ByteOffset})");
                        }
                    }
                    else
                    {
                        // Check if this member is a sub-register split or inside a matrix/array range; annotate without guessing.
                        ShaderVectorParam? splitVec = cbDef.VectorParams.FirstOrDefault(vp =>
                            m.ByteOffset > vp.ByteOffset &&
                            m.ByteOffset < vp.ByteOffset + Math.Max(1, vp.ArraySize) * 16 &&
                            !string.IsNullOrEmpty(vp.Name));
                        if (splitVec is not null)
                        {
                            string expType = FormatExpectedVectorType(splitVec.DataType, Math.Clamp((int)splitVec.Dim, 1, 4), splitVec.ArraySize);
                            pendingComments.Add($"// {m.Name} overlaps {splitVec.Name} ({expType} @ byte {splitVec.ByteOffset})");
                        }
                    }
                }

                if (isGlobals)
                {
                    AppendGapPadding(outLines, ref cursorByte, m.ByteOffset, $"_sr_pad_{slot}");
                    outLines.Add(emittedDecl);
                    cursorByte = m.ArrayCount is int arrLen && arrLen > 1
                        ? m.ByteOffset + (arrLen - 1) * 16 + m.ByteSize
                        : m.ByteOffset + m.ByteSize;
                }
                else
                {
                    outLines.Add(emittedDecl);
                }
            }

            if (isGlobals)
            {
                cbRenamed++;
                notes.Add($"cb{slot} ({hlslCbName}) -> $Globals (emitted as {outLines.Count} loose uniform(s))");
                var sb = new StringBuilder();
                foreach (string c in pendingComments) sb.AppendLine(c);
                foreach (string line in outLines) sb.AppendLine(line);
                return sb.ToString().TrimEnd();
            }

            if (!IsValidHlslIdentifier(unityCbName))
            {
                notes.Add($"cb{slot}: Unity name '{unityCbName}' is not a valid HLSL identifier; kept '{hlslCbName}'.");
                return match.Value;
            }

            cbRenamed++;
            notes.Add($"cb{slot} ({hlslCbName}) -> {unityCbName}");
            var cbSb = new StringBuilder();
            cbSb.AppendLine($"cbuffer {unityCbName} : register(b{slot})");
            cbSb.AppendLine("{");
            foreach (string c in pendingComments) cbSb.AppendLine("    " + c);
            foreach (string line in outLines) cbSb.AppendLine(line);
            cbSb.Append("};");
            return cbSb.ToString();
        });

        // 2. Rename textures t<slot>.
        text = TextureDeclRegex().Replace(text, match =>
        {
            string oldName = match.Groups["name"].Value;
            int slot = int.Parse(match.Groups["slot"].Value, CultureInfo.InvariantCulture);
            if (!texBySlot.TryGetValue(slot, out ShaderTextureParam? tp) ||
                string.IsNullOrEmpty(tp.Name) ||
                !IsSafeIdentifier(tp.Name, usedSymbols))
            {
                return match.Value;
            }

            usedSymbols.Add(tp.Name);
            renames.Add((oldName, tp.Name));
            texRenamed++;
            notes.Add($"t{slot} ({oldName}) -> {tp.Name}");
            return $"{match.Groups["type"].Value} {tp.Name} : register(t{slot});";
        });

        // 3. Rename samplers s<slot> using Unity HLSLSupport.cginc:365 ("sampler" + texName)
        // ONLY when TextureParams explicitly links SamplerIndex == slot.
        text = SamplerDeclRegex().Replace(text, match =>
        {
            string oldName = match.Groups["name"].Value;
            int slot = int.Parse(match.Groups["slot"].Value, CultureInfo.InvariantCulture);
            if (!sampTexBySlot.TryGetValue(slot, out ShaderTextureParam? tp))
            {
                return match.Value;
            }

            string candidateName = "sampler" + tp.Name;
            if (!IsSafeIdentifier(candidateName, usedSymbols))
            {
                return match.Value;
            }

            usedSymbols.Add(candidateName);
            renames.Add((oldName, candidateName));
            sampRenamed++;
            notes.Add($"s{slot} ({oldName}) -> {candidateName}");
            return $"{match.Groups["type"].Value} {candidateName} : register(s{slot});";
        });

        // 4. Rewrite all identifier references in function bodies & static initializers.
        if (renames.Count > 0)
        {
            text = ApplyRenamesToExecutableCode(text, renames);
        }

        // Log any unlinked SamplerFlags entries honestly without guessing inline sampler names.
        foreach (ShaderSamplerParam sp in parameters.Samplers)
        {
            if (!sampTexBySlot.ContainsKey(sp.BindPoint))
            {
                notes.Add($"Sampler s{sp.BindPoint} has SamplerFlags=0x{sp.SamplerFlags:X} with no TextureParams link (name not guessed).");
            }
        }

        return new NameRestoreResult(text, cbRenamed, memRenamed, matRenamed, texRenamed, sampRenamed, notes);
    }

    private static string ApplyRenamesToExecutableCode(string hlsl, List<(string OldName, string NewName)> renames)
    {
        // Only rewrite references AFTER the declarations section (or on lines that are not cbuffer/Texture/Sampler/struct decl headers).
        var lines = hlsl.Split('\n');
        var ordered = renames.OrderByDescending(r => r.OldName.Length).ToList();
        bool inCbuffer = false;
        bool inIoStruct = false;

        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.StartsWith("cbuffer ", StringComparison.Ordinal)) { inCbuffer = true; continue; }
            if (inCbuffer)
            {
                if (trimmed.StartsWith("};", StringComparison.Ordinal)) inCbuffer = false;
                continue;
            }
            if (trimmed.StartsWith("struct ", StringComparison.Ordinal)) { inIoStruct = true; continue; }
            if (inIoStruct)
            {
                if (trimmed.StartsWith("};", StringComparison.Ordinal)) inIoStruct = false;
                continue;
            }
            if (trimmed.StartsWith("//", StringComparison.Ordinal) ||
                trimmed.StartsWith("Texture", StringComparison.Ordinal) ||
                trimmed.StartsWith("Sampler", StringComparison.Ordinal) ||
                trimmed.StartsWith("row_major ", StringComparison.Ordinal) ||
                LooseGlobalDeclLineRegex().IsMatch(trimmed))
            {
                continue;
            }

            string updated = lines[i];
            foreach (var (oldName, newName) in ordered)
            {
                updated = Regex.Replace(
                    updated,
                    $@"(?<!\.)\b{Regex.Escape(oldName)}\b(?!\s*\()",
                    newName,
                    RegexOptions.CultureInvariant);
            }
            lines[i] = updated;
        }

        return string.Join("\n", lines);
    }

    private static void AppendGapPadding(List<string> outLines, ref int cursorByte, int targetByte, string padPrefix)
    {
        while (cursorByte < targetByte)
        {
            int remaining = targetByte - cursorByte;
            int regRem = 16 - (cursorByte % 16);
            int chunk = Math.Min(remaining, regRem);
            int padTypeComps = chunk >= 16 ? 4 : chunk >= 12 ? 3 : chunk >= 8 ? 2 : 1;
            string padType = padTypeComps == 1 ? "uint" : $"uint{padTypeComps}";
            outLines.Add($"{padType} {padPrefix}_{cursorByte}_u{padTypeComps};");
            cursorByte += padTypeComps * 4;
        }
    }

    private static List<ParsedCbMember> ParseCbufferMembers(string body)
    {
        var list = new List<ParsedCbMember>();
        foreach (string rawLine in body.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal)) continue;
            Match mm = CbMemberLineRegex().Match(line);
            if (!mm.Success) continue;

            string hlslType = mm.Groups["type"].Value;
            string name = mm.Groups["name"].Value;
            int? arrCount = mm.Groups["arr"].Success
                ? int.Parse(mm.Groups["arr"].Value, CultureInfo.InvariantCulture)
                : null;
            int reg = int.Parse(mm.Groups["reg"].Value, CultureInfo.InvariantCulture);
            int comp = mm.Groups["comp"].Value switch { "y" => 1, "z" => 2, "w" => 3, _ => 0 };
            int byteOffset = reg * 16 + comp * 4;
            int byteSize = GetHlslTypeByteSize(hlslType);
            string rawPack = mm.Groups["pack"].Value;

            list.Add(new ParsedCbMember(hlslType, name, arrCount, reg, comp, byteOffset, byteSize, rawPack, line));
        }
        return list;
    }

    private static HashSet<string> CollectExistingNonResourceSymbols(string hlsl)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(hlsl, @"^\s*(?:static(?:\s+const)?\s+[A-Za-z0-9_<>,\s]+?\s+(?<n>[A-Za-z_][A-Za-z0-9_]*)\s*[=\[;])", RegexOptions.Multiline))
        {
            set.Add(m.Groups["n"].Value);
        }
        foreach (Match m in Regex.Matches(hlsl, @"struct\s+(?<n>[A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant))
        {
            set.Add(m.Groups["n"].Value);
        }
        return set;
    }

    private static bool IsSafeIdentifier(string name, HashSet<string> usedSymbols) =>
        IsValidHlslIdentifier(name) &&
        !HlslReserved.Contains(name) &&
        !usedSymbols.Contains(name);

    private static bool IsValidHlslIdentifier(string name) =>
        !string.IsNullOrEmpty(name) && ValidIdentRegex().IsMatch(name);

    private static bool IsCompatibleVectorType(string hlslType, sbyte unityParamType, int dim)
    {
        // ShaderParamType: 0=Float, 1=Int, 2=Bool, 3=Half, 4=Short, 5=UInt
        string expectedBase = unityParamType switch
        {
            0 or 3 => "float",
            1 or 4 => "int",
            2 => "bool",
            5 => "uint",
            _ => ""
        };
        if (expectedBase.Length == 0) return false;
        string expected = dim == 1 ? expectedBase : $"{expectedBase}{dim}";
        return string.Equals(hlslType, expected, StringComparison.Ordinal);
    }

    private static string FormatExpectedVectorType(sbyte unityParamType, int dim, int arraySize)
    {
        string baseType = unityParamType switch
        {
            0 => "float",
            1 => "int",
            2 => "bool",
            3 => "half",
            4 => "short",
            5 => "uint",
            _ => $"type{unityParamType}"
        };
        string t = dim == 1 ? baseType : $"{baseType}{dim}";
        return arraySize > 1 ? $"{t}[{arraySize}]" : t;
    }

    private static int GetHlslTypeByteSize(string hlslType)
    {
        if (hlslType.EndsWith('4')) return 16;
        if (hlslType.EndsWith('3')) return 12;
        if (hlslType.EndsWith('2')) return 8;
        return 4;
    }

    [GeneratedRegex(@"cbuffer\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*:\s*register\(b(?<slot>\d+)\)\s*\{(?<body>[^}]*)\}\s*;", RegexOptions.Singleline | RegexOptions.Compiled)]
    private static partial Regex CbufferBlockRegex();

    [GeneratedRegex(@"^(?<type>[A-Za-z_][A-Za-z0-9_]*)\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)(?:\s*\[(?<arr>\d+)\])?\s*:\s*packoffset\((?<pack>c(?<reg>\d+)(?:\.(?<comp>[xyzw]))?)\)\s*;$", RegexOptions.Compiled)]
    private static partial Regex CbMemberLineRegex();

    [GeneratedRegex(@"(?<type>\bTexture\w*(?:<[^>]+>)?)\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*:\s*register\(t(?<slot>\d+)\)\s*;", RegexOptions.Compiled)]
    private static partial Regex TextureDeclRegex();

    [GeneratedRegex(@"(?<type>\bSampler(?:Comparison)?State)\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*:\s*register\(s(?<slot>\d+)\)\s*;", RegexOptions.Compiled)]
    private static partial Regex SamplerDeclRegex();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled)]
    private static partial Regex ValidIdentRegex();

    [GeneratedRegex(@"^(?:row_major\s+)?(?:float|int|uint|half|bool)[234]?(?:x[234])?\s+[A-Za-z_][A-Za-z0-9_]*(?:\[\d+\])?\s*;$", RegexOptions.Compiled)]
    private static partial Regex LooseGlobalDeclLineRegex();
}
