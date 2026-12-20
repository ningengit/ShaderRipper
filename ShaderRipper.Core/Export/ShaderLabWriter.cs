using System.Globalization;
using System.Text;
using ShaderRipper.Core.Analysis;
using ShaderRipper.Core.Interfaces;
using ShaderRipper.Core.Models;
using ShaderRipper.Core.Parsing;
using UnityVersion = ShaderRipper.Core.Models.UnityVersion;

namespace ShaderRipper.Core.Export;

/// <summary>
/// Emits reconstructed ShaderLab (.shader) files from parsed Unity Shader models,
/// embedding assembled HLSLPROGRAM blocks when converted or annotated fallback stubs otherwise.
/// </summary>
public sealed class ShaderLabWriter : IShaderLabWriter
{
    public const string ReconstructionHeaderComment =
        "// Reconstructed by ShaderRipper - functionally equivalent, original names/comments are lost";

    private static readonly ShaderStage[] StageOrder =
    [
        ShaderStage.Vertex,
        ShaderStage.Fragment,
        ShaderStage.Geometry,
        ShaderStage.Hull,
        ShaderStage.Domain,
        ShaderStage.RayTracing
    ];

    public string Write(ParsedShader shader)
    {
        ArgumentNullException.ThrowIfNull(shader);

        if (shader.Status is ShaderStatus.Failed or ShaderStatus.Skipped or ShaderStatus.Unsupported)
        {
            return BuildDiagnosticCommentOnly(shader);
        }

        if (!string.IsNullOrWhiteSpace(shader.LegacyScript))
        {
            return WriteLegacyScript(shader);
        }

        UnityVersion.TryParse(shader.UnityVersion, out UnityVersion unityVersion);
        ShaderClassification classification = ResolveClassification(shader);

        var sb = new StringBuilder(2048);
        sb.Append(ReconstructionHeaderComment).Append('\n');
        AppendOriginComment(sb, classification);
        sb.Append($"Shader \"{EscapeString(shader.Name)}\"\n");
        sb.Append("{\n");

        if (shader.Properties.Count > 0)
        {
            WriteProperties(sb, shader.Properties);
        }

        foreach (ShaderSubShader subShader in shader.SubShaders)
        {
            WriteSubShader(sb, subShader, unityVersion);
        }

        if (!string.IsNullOrWhiteSpace(shader.FallbackName))
        {
            sb.Append($"    Fallback \"{EscapeString(shader.FallbackName)}\"\n");
        }

        if (!string.IsNullOrWhiteSpace(shader.CustomEditorName))
        {
            sb.Append($"    CustomEditor \"{EscapeString(shader.CustomEditorName)}\"\n");
        }

        foreach (CustomEditorForRenderPipeline cerp in shader.CustomEditorForRenderPipelines)
        {
            sb.Append($"    CustomEditorForRenderPipeline \"{EscapeString(cerp.CustomEditorName)}\" \"{EscapeString(cerp.RenderPipelineType)}\"\n");
        }

        foreach (ShaderDependency dep in shader.Dependencies)
        {
            sb.Append($"    Dependency \"{EscapeString(dep.From)}\" = \"{EscapeString(dep.To)}\"\n");
        }

        if (shader.DisableNoSubshadersMessage)
        {
            sb.Append("    // DisableNoSubshadersMessage = true\n");
        }

        sb.Append("}\n");
        return sb.ToString();
    }

    private static string BuildDiagnosticCommentOnly(ParsedShader shader)
    {
        var sb = new StringBuilder();
        sb.Append(ReconstructionHeaderComment).Append('\n');
        sb.Append($"// Status: {shader.Status}\n");
        sb.Append($"// Shader: {shader.Name}\n");
        sb.Append($"// Unity Version: {shader.UnityVersion} | Parse Mode: {shader.ParseMode}\n");
        if (!string.IsNullOrWhiteSpace(shader.FailingField))
        {
            sb.Append($"// Location: {shader.FailingField} @ {shader.FailingOffset}/{shader.ExpectedByteSize}\n");
        }
        if (!string.IsNullOrWhiteSpace(shader.FailureReason))
        {
            sb.Append($"// Reason: {shader.FailureReason}\n");
        }
        foreach (string w in shader.Warnings)
        {
            sb.Append($"// Warning: {w}\n");
        }
        return sb.ToString();
    }

    private static void WriteProperties(StringBuilder sb, IReadOnlyList<ShaderProperty> properties)
    {
        sb.Append("    Properties\n");
        sb.Append("    {\n");
        foreach (ShaderProperty prop in properties)
        {
            string attrs = FormatPropertyAttributes(prop);
            string typeStr = prop.PropertyType;
            string defStr = string.Equals(typeStr, "Int", StringComparison.Ordinal) &&
                            float.TryParse(prop.DefaultValue, NumberStyles.Float, CultureInfo.InvariantCulture, out float intAsFloat) &&
                            MathF.Abs(intAsFloat - MathF.Round(intAsFloat)) < 0.0001f
                ? ((int)MathF.Round(intAsFloat)).ToString(CultureInfo.InvariantCulture)
                : prop.DefaultValue;

            sb.Append($"        {attrs}{prop.Name} (\"{EscapeString(prop.Description)}\", {typeStr}) = {defStr}\n");
        }
        sb.Append("    }\n");
    }

    private static string FormatPropertyAttributes(ShaderProperty prop)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var flags = (SerializedPropertyFlags)prop.Flags;
        TryAddFlagAttr(flags.HasFlag(SerializedPropertyFlags.HideInInspector), "HideInInspector");
        TryAddFlagAttr(flags.HasFlag(SerializedPropertyFlags.PerRendererData), "PerRendererData");
        TryAddFlagAttr(flags.HasFlag(SerializedPropertyFlags.NoScaleOffset), "NoScaleOffset");
        TryAddFlagAttr(flags.HasFlag(SerializedPropertyFlags.Normal), "Normal");
        TryAddFlagAttr(flags.HasFlag(SerializedPropertyFlags.HDR), "HDR");
        TryAddFlagAttr(flags.HasFlag(SerializedPropertyFlags.Gamma), "Gamma");
        TryAddFlagAttr(flags.HasFlag(SerializedPropertyFlags.NonModifiableTextureData), "NonModifiableTextureData");
        TryAddFlagAttr(flags.HasFlag(SerializedPropertyFlags.MainTexture), "MainTexture");
        TryAddFlagAttr(flags.HasFlag(SerializedPropertyFlags.MainColor), "MainColor");

        foreach (string rawAttr in prop.Attributes)
        {
            if (string.IsNullOrWhiteSpace(rawAttr)) continue;
            string inner = rawAttr.Trim();
            if (inner.StartsWith('[') && inner.EndsWith(']') && inner.Length >= 2)
            {
                inner = inner[1..^1].Trim();
            }
            if (inner.Length > 0 && seen.Add(inner))
            {
                list.Add($"[{inner}]");
            }
        }

        return list.Count == 0 ? string.Empty : string.Join(" ", list) + " ";

        void TryAddFlagAttr(bool condition, string name)
        {
            if (condition && seen.Add(name))
            {
                list.Add($"[{name}]");
            }
        }
    }

    private static void WriteSubShader(StringBuilder sb, ShaderSubShader subShader, UnityVersion unityVersion)
    {
        sb.Append("    SubShader\n");
        sb.Append("    {\n");

        if (subShader.Tags.Count > 0)
        {
            sb.Append($"        Tags {{ {FormatTags(subShader.Tags)} }}\n");
        }

        if (subShader.Lod != 0)
        {
            sb.Append($"        LOD {subShader.Lod.ToString(CultureInfo.InvariantCulture)}\n");
        }

        foreach (ShaderPass pass in subShader.Passes)
        {
            if (string.Equals(pass.PassType, "UsePass", StringComparison.Ordinal))
            {
                WriteUsePass(sb, pass);
            }
            else if (string.Equals(pass.PassType, "GrabPass", StringComparison.Ordinal))
            {
                WriteGrabPass(sb, subShader.Tags, pass);
            }
            else
            {
                WriteNormalPass(sb, subShader.Tags, pass, unityVersion);
            }
        }

        sb.Append("    }\n");
    }

    private static void WriteUsePass(StringBuilder sb, ShaderPass pass)
    {
        string target = !string.IsNullOrEmpty(pass.UseName) ? pass.UseName : pass.Name;
        sb.Append($"        UsePass \"{EscapeString(target)}\"\n");
    }

    private static void WriteGrabPass(
        StringBuilder sb,
        IReadOnlyDictionary<string, string> subShaderTags,
        ShaderPass pass)
    {
        var effectiveTags = FilterEffectivePassTags(subShaderTags, pass.Tags);
        bool hasTex = !string.IsNullOrEmpty(pass.TextureName);
        bool hasName = !string.IsNullOrEmpty(pass.Name);

        if (!hasName && effectiveTags.Count == 0)
        {
            sb.Append(hasTex
                ? $"        GrabPass {{ \"{EscapeString(pass.TextureName)}\" }}\n"
                : "        GrabPass { }\n");
            return;
        }

        sb.Append("        GrabPass\n");
        sb.Append("        {\n");
        if (hasTex)
        {
            sb.Append($"            \"{EscapeString(pass.TextureName)}\"\n");
        }
        if (hasName)
        {
            sb.Append($"            Name \"{EscapeString(pass.Name)}\"\n");
        }
        if (effectiveTags.Count > 0)
        {
            sb.Append($"            Tags {{ {FormatTags(effectiveTags)} }}\n");
        }
        sb.Append("        }\n");
    }

    private static void WriteNormalPass(
        StringBuilder sb,
        IReadOnlyDictionary<string, string> subShaderTags,
        ShaderPass pass,
        UnityVersion unityVersion)
    {
        sb.Append("        Pass\n");
        sb.Append("        {\n");

        if (!string.IsNullOrWhiteSpace(pass.Name))
        {
            sb.Append($"            Name \"{EscapeString(pass.Name)}\"\n");
        }

        var effectiveTags = FilterEffectivePassTags(subShaderTags, pass.Tags);
        if (effectiveTags.Count > 0)
        {
            sb.Append($"            Tags {{ {FormatTags(effectiveTags)} }}\n");
        }

        WriteRenderState(sb, pass.RenderState);
        WriteHlslProgramBlock(sb, pass, unityVersion);

        sb.Append("        }\n");
    }

    private static IReadOnlyList<KeyValuePair<string, string>> FilterEffectivePassTags(
        IReadOnlyDictionary<string, string> subShaderTags,
        IReadOnlyDictionary<string, string> passTags)
    {
        if (passTags.Count == 0) return Array.Empty<KeyValuePair<string, string>>();
        var subCanon = new Dictionary<string, string>(subShaderTags.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var skv in subShaderTags)
        {
            var (ck, cv) = ShaderLabTagCanonicalizer.Canonicalize(skv.Key, skv.Value);
            subCanon[ck] = cv;
        }

        var result = new List<KeyValuePair<string, string>>(passTags.Count);
        foreach (var kv in passTags)
        {
            var (ck, cv) = ShaderLabTagCanonicalizer.Canonicalize(kv.Key, kv.Value);
            if (subCanon.TryGetValue(ck, out string? ssVal) &&
                string.Equals(ssVal, cv, StringComparison.Ordinal))
            {
                continue;
            }
            result.Add(new KeyValuePair<string, string>(ck, cv));
        }
        return result;
    }

    private static void WriteRenderState(StringBuilder sb, ShaderRenderState rs)
    {
        // Cull (default: Back = 2)
        if (rs.Cull is not null && !IsEnumDefault(rs.Cull, (int)ShaderCullMode.Back))
        {
            sb.Append($"            Cull {FormatEnumOrProp(rs.Cull, FormatCull)}\n");
        }

        // ZWrite (default: On = 1)
        if (rs.ZWrite is not null && !IsEnumDefault(rs.ZWrite, (int)ShaderZWrite.On))
        {
            sb.Append($"            ZWrite {FormatEnumOrProp(rs.ZWrite, FormatZWrite)}\n");
        }

        // ZTest (default: LEqual = 4, or Disabled = 0 when unspecified)
        if (rs.ZTest is not null &&
            !IsEnumDefault(rs.ZTest, (int)ShaderCompareFunction.LEqual) &&
            !IsEnumDefault(rs.ZTest, (int)ShaderCompareFunction.Disabled))
        {
            sb.Append($"            ZTest {FormatEnumOrProp(rs.ZTest, FormatCompareFunc)}\n");
        }

        // ZClip (default: On = 1)
        if (rs.ZClip is not null && !IsEnumDefault(rs.ZClip, (int)ShaderZClip.On))
        {
            sb.Append($"            ZClip {FormatEnumOrProp(rs.ZClip, FormatZClip)}\n");
        }

        // Conservative (default: 0 / False)
        if (rs.Conservative is not null && (rs.Conservative.HasPropertyName || rs.Conservative.Value != 0f))
        {
            string val = rs.Conservative.HasPropertyName ? $"[{rs.Conservative.PropertyName}]" : "True";
            sb.Append($"            Conservative {val}\n");
        }

        // Offset (default: 0, 0)
        if ((rs.OffsetFactor is not null && !rs.OffsetFactor.IsZeroAndNameless) ||
            (rs.OffsetUnits is not null && !rs.OffsetUnits.IsZeroAndNameless))
        {
            string factor = FormatFloatOrProp(rs.OffsetFactor ?? new ShaderFloatValue(0f));
            string units = FormatFloatOrProp(rs.OffsetUnits ?? new ShaderFloatValue(0f));
            sb.Append($"            Offset {factor}, {units}\n");
        }

        // AlphaToMask (default: 0 / Off)
        if (rs.AlphaToMask is not null && (rs.AlphaToMask.HasPropertyName || rs.AlphaToMask.Value != 0f))
        {
            string val = rs.AlphaToMask.HasPropertyName ? $"[{rs.AlphaToMask.PropertyName}]" : "On";
            sb.Append($"            AlphaToMask {val}\n");
        }

        // Blend, BlendOp, ColorMask
        WriteRtBlendStates(sb, rs);

        // Stencil
        if (rs.Stencil is not null && !IsStencilDefault(rs.Stencil))
        {
            WriteStencil(sb, rs.Stencil);
        }

        // Fog
        if (rs.Fog is not null && !IsFogDefault(rs.Fog))
        {
            WriteFog(sb, rs.Fog);
        }

        // Lighting (default: false / Off)
        if (rs.Lighting)
        {
            sb.Append("            Lighting On\n");
        }
    }

    private static void WriteRtBlendStates(StringBuilder sb, ShaderRenderState rs)
    {
        if (rs.RtBlends is null || rs.RtBlends.Count == 0)
        {
            return;
        }

        bool perRt = rs.RtSeparateBlend || HasExplicitExtraRtState(rs.RtBlends);
        int count = perRt ? Math.Min(8, rs.RtBlends.Count) : 1;

        for (int i = 0; i < count; i++)
        {
            ShaderRtBlendState rt = rs.RtBlends[i];
            string rtPrefix = perRt ? $"{i} " : string.Empty;
            string rtSuffix = perRt ? $" {i}" : string.Empty;

            if (!IsBlendDefault(rt))
            {
                string src = FormatEnumOrProp(rt.SrcBlend, FormatBlendMode);
                string dst = FormatEnumOrProp(rt.DestBlend, FormatBlendMode);
                if (SameFloatValue(rt.SrcBlend, rt.SrcBlendAlpha) &&
                    SameFloatValue(rt.DestBlend, rt.DestBlendAlpha))
                {
                    sb.Append($"            Blend {rtPrefix}{src} {dst}\n");
                }
                else
                {
                    string srcA = FormatEnumOrProp(rt.SrcBlendAlpha, FormatBlendMode);
                    string dstA = FormatEnumOrProp(rt.DestBlendAlpha, FormatBlendMode);
                    sb.Append($"            Blend {rtPrefix}{src} {dst}, {srcA} {dstA}\n");
                }
            }

            if (!IsBlendOpDefault(rt))
            {
                string op = FormatEnumOrProp(rt.BlendOp, FormatBlendOp);
                if (SameFloatValue(rt.BlendOp, rt.BlendOpAlpha))
                {
                    sb.Append($"            BlendOp {rtPrefix}{op}\n");
                }
                else
                {
                    string opA = FormatEnumOrProp(rt.BlendOpAlpha, FormatBlendOp);
                    sb.Append($"            BlendOp {rtPrefix}{op}, {opA}\n");
                }
            }

            if (!IsColorMaskDefault(rt.ColMask))
            {
                string mask = rt.ColMask.HasPropertyName
                    ? $"[{rt.ColMask.PropertyName}]"
                    : FormatColorMask((int)rt.ColMask.Value);
                sb.Append($"            ColorMask {mask}{rtSuffix}\n");
            }
        }
    }

    private static bool HasExplicitExtraRtState(IReadOnlyList<ShaderRtBlendState> rtBlends)
    {
        if (rtBlends.Count <= 1) return false;
        ShaderRtBlendState rt0 = rtBlends[0];
        for (int i = 1; i < rtBlends.Count; i++)
        {
            ShaderRtBlendState rti = rtBlends[i];
            if (!IsBlendDefault(rti) && !SameBlend(rt0, rti)) return true;
            if (!IsBlendOpDefault(rti) && !SameBlendOp(rt0, rti)) return true;
            if (!IsColorMaskDefault(rti.ColMask) && !SameFloatValue(rt0.ColMask, rti.ColMask)) return true;
        }
        return false;
    }

    private static void WriteStencil(StringBuilder sb, ShaderStencilState st)
    {
        sb.Append("            Stencil\n");
        sb.Append("            {\n");

        if (!IsFloatZeroNameless(st.Ref))
        {
            sb.Append($"                Ref {FormatIntOrProp(st.Ref)}\n");
        }
        if (!IsFloatValueNameless(st.ReadMask, 255f))
        {
            sb.Append($"                ReadMask {FormatIntOrProp(st.ReadMask)}\n");
        }
        if (!IsFloatValueNameless(st.WriteMask, 255f))
        {
            sb.Append($"                WriteMask {FormatIntOrProp(st.WriteMask)}\n");
        }

        WriteStencilOpGroup(sb, st.Op, string.Empty);
        WriteStencilOpGroup(sb, st.OpFront, "Front");
        WriteStencilOpGroup(sb, st.OpBack, "Back");

        sb.Append("            }\n");
    }

    private static void WriteStencilOpGroup(StringBuilder sb, ShaderStencilOpState op, string suffix)
    {
        if (!IsEnumDefault(op.Comp, (int)ShaderCompareFunction.Always) &&
            !IsEnumDefault(op.Comp, (int)ShaderCompareFunction.Disabled))
        {
            sb.Append($"                Comp{suffix} {FormatEnumOrProp(op.Comp, FormatCompareFunc)}\n");
        }
        if (!IsEnumDefault(op.Pass, (int)ShaderStencilOp.Keep))
        {
            sb.Append($"                Pass{suffix} {FormatEnumOrProp(op.Pass, FormatStencilOp)}\n");
        }
        if (!IsEnumDefault(op.Fail, (int)ShaderStencilOp.Keep))
        {
            sb.Append($"                Fail{suffix} {FormatEnumOrProp(op.Fail, FormatStencilOp)}\n");
        }
        if (!IsEnumDefault(op.ZFail, (int)ShaderStencilOp.Keep))
        {
            sb.Append($"                ZFail{suffix} {FormatEnumOrProp(op.ZFail, FormatStencilOp)}\n");
        }
    }

    private static void WriteFog(StringBuilder sb, ShaderFogState fog)
    {
        sb.Append("            Fog\n");
        sb.Append("            {\n");

        if (fog.Mode is >= 0 and <= 3)
        {
            string modeStr = ((ShaderFogMode)fog.Mode) switch
            {
                ShaderFogMode.Off => "Off",
                ShaderFogMode.Linear => "Linear",
                ShaderFogMode.Exp => "Exp",
                ShaderFogMode.Exp2 => "Exp2",
                _ => "Off"
            };
            sb.Append($"                Mode {modeStr}\n");
        }

        if (!IsFogColorDefault(fog.Color))
        {
            if (fog.Color.HasPropertyName)
            {
                sb.Append($"                Color [{fog.Color.PropertyName}]\n");
            }
            else
            {
                sb.Append($"                Color ({FormatFloatOrProp(fog.Color.X)},{FormatFloatOrProp(fog.Color.Y)},{FormatFloatOrProp(fog.Color.Z)},{FormatFloatOrProp(fog.Color.W)})\n");
            }
        }

        if (!IsFogFloatDefault(fog.Density, "unity_FogDensity"))
        {
            sb.Append($"                Density {FormatFloatOrProp(fog.Density)}\n");
        }

        if (!IsFogFloatDefault(fog.Start, "unity_FogStart") || !IsFogFloatDefault(fog.End, "unity_FogEnd"))
        {
            sb.Append($"                Range {FormatFloatOrProp(fog.Start)}, {FormatFloatOrProp(fog.End)}\n");
        }

        sb.Append("            }\n");
    }

    private static void WriteHlslProgramBlock(
        StringBuilder sb,
        ShaderPass pass,
        UnityVersion unityVersion)
    {
        sb.Append("            HLSLPROGRAM\n");

        if (pass.AssembledPass is not null && !string.IsNullOrWhiteSpace(pass.AssembledPass.HlslProgramBody))
        {
            string normalized = pass.AssembledPass.HlslProgramBody.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');
            foreach (string line in normalized.Split('\n'))
            {
                if (line.Length == 0)
                {
                    sb.Append('\n');
                }
                else
                {
                    sb.Append("            ").Append(line).Append('\n');
                }
            }
            sb.Append("            ENDHLSL\n");
            return;
        }

        IReadOnlyList<ShaderProgramVariant> variants = pass.Variants;
        if (variants.Count == 0)
        {
            sb.Append("            // Stages: (none)\n");
            sb.Append("            // Backends: (none)\n");
            sb.Append("            // Keyword sets: (none)\n");
        }
        else
        {
            var presentStages = StageOrder
                .Where(st => variants.Any(v => v.Stage == st))
                .ToList();
            sb.Append($"            // Stages: {string.Join(", ", presentStages)}\n");

            var backendSummary = variants
                .GroupBy(v => v.GraphicsApi)
                .OrderBy(g => g.Key)
                .Select(g =>
                {
                    var typeNames = g.Select(v => v.GpuProgramTypeName)
                        .Where(n => !string.IsNullOrWhiteSpace(n))
                        .Distinct(StringComparer.Ordinal)
                        .OrderBy(n => n, StringComparer.Ordinal)
                        .ToList();
                    return typeNames.Count > 0
                        ? $"{g.Key} ({string.Join(", ", typeNames)})"
                        : g.Key.ToString();
                });
            sb.Append($"            // Backends: {string.Join("; ", backendSummary)}\n");

            PassKeywordAnalysis kwAnalysis = KeywordGroupAnalyzer.AnalyzePass(variants, unityVersion);
            if (kwAnalysis.PragmaLines.Count > 0)
            {
                sb.Append("            // Note: multi_compile is emitted because compiled builds strip multi_compile vs shader_feature.\n");
                sb.Append("            // Keyword pragmas kept commented out until Stage 5c variant dispatch:\n");
                foreach (string pragma in kwAnalysis.PragmaLines)
                {
                    sb.Append($"            // {pragma}\n");
                }
            }

            foreach (string warningLine in kwAnalysis.WarningLines)
            {
                sb.Append($"            {warningLine}\n");
            }
        }

        sb.Append("            // Program not converted yet (select shader or export to convert).\n");
        sb.Append("            ENDHLSL\n");
    }

    private static string WriteLegacyScript(ParsedShader shader)
    {
        ShaderClassification classification = ResolveClassification(shader);
        string normalized = shader.LegacyScript!.Replace("\r\n", "\n").Replace('\r', '\n');
        var sb = new StringBuilder(normalized.Length + 512);
        sb.Append(ReconstructionHeaderComment).Append('\n');
        AppendOriginComment(sb, classification);

        int idx = 0;
        int n = normalized.Length;
        while (idx < n)
        {
            if (TryMatchKeywordAtLineStart(normalized, idx, "Program \"", out int lineEnd) ||
                TryMatchKeywordAtLineStart(normalized, idx, "SubProgram \"", out lineEnd))
            {
                bool isProgramBlock = normalized.AsSpan(idx).TrimStart().StartsWith("Program \"", StringComparison.Ordinal);
                int indentLen = CountLeadingSpaces(normalized, idx);
                string indent = new string(' ', indentLen);

                int braceOpen = normalized.IndexOf('{', idx);
                if (braceOpen >= 0)
                {
                    int braceClose = FindMatchingBrace(normalized, braceOpen);
                    if (braceClose > braceOpen)
                    {
                        if (isProgramBlock)
                        {
                            // Extract quoted program type label (e.g. "vp" / "fp")
                            int q1 = normalized.IndexOf('"', idx);
                            int q2 = q1 >= 0 ? normalized.IndexOf('"', q1 + 1) : -1;
                            string progLabel = (q1 >= 0 && q2 > q1) ? normalized[(q1 + 1)..q2] : "unknown";
                            AppendLegacyPlaceholder(sb, indent, progLabel, shader.Variants);
                        }
                        idx = braceClose + 1;
                        if (idx < n && normalized[idx] == '\n') idx++;
                        continue;
                    }
                }
            }

            if (TryMatchKeywordAtLineStart(normalized, idx, "GpuProgramID ", out int gpuLineEnd))
            {
                int indentLen = CountLeadingSpaces(normalized, idx);
                string indent = new string(' ', indentLen);
                string trimmed = normalized[idx..gpuLineEnd].Trim();
                sb.Append($"{indent}// {trimmed}\n");
                idx = gpuLineEnd < n && normalized[gpuLineEnd] == '\n' ? gpuLineEnd + 1 : gpuLineEnd;
                continue;
            }

            int nextNl = normalized.IndexOf('\n', idx);
            if (nextNl < 0)
            {
                sb.Append(normalized.AsSpan(idx));
                sb.Append('\n');
                break;
            }
            sb.Append(normalized.AsSpan(idx, nextNl - idx + 1));
            idx = nextNl + 1;
        }

        return sb.ToString();
    }

    private static void AppendLegacyPlaceholder(
        StringBuilder sb,
        string indent,
        string progLabel,
        IReadOnlyList<ShaderProgramVariant> variants)
    {
        sb.Append($"{indent}HLSLPROGRAM\n");
        sb.Append($"{indent}// Legacy 5.x Program \"{progLabel}\" (see SubShader pass list or Programs tab for converted variants)\n");
        if (variants.Count > 0)
        {
            string stages = string.Join(", ", variants.Select(v => v.Stage).Distinct());
            string backends = string.Join(", ", variants.Select(v => v.GraphicsApi).Distinct());
            sb.Append($"{indent}// Stages: {stages} | Backends: {backends}\n");
        }
        sb.Append($"{indent}ENDHLSL\n");
    }

    private static bool TryMatchKeywordAtLineStart(string text, int lineStart, string keyword, out int lineEnd)
    {
        lineEnd = text.IndexOf('\n', lineStart);
        if (lineEnd < 0) lineEnd = text.Length;
        ReadOnlySpan<char> line = text.AsSpan(lineStart, lineEnd - lineStart).TrimStart();
        return line.StartsWith(keyword, StringComparison.Ordinal);
    }

    private static int CountLeadingSpaces(string text, int lineStart)
    {
        int count = 0;
        while (lineStart + count < text.Length && text[lineStart + count] is ' ' or '\t')
        {
            count++;
        }
        return count;
    }

    private static int FindMatchingBrace(string text, int openBraceIndex)
    {
        int depth = 0;
        bool inString = false;
        for (int i = openBraceIndex; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                if (c == '\\' && i + 1 < text.Length) { i++; continue; }
                if (c == '"') inString = false;
                continue;
            }

            if (c == '"')
            {
                inString = true;
            }
            else if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static ShaderClassification ResolveClassification(ParsedShader shader)
    {
        if (shader.Classification != ShaderClassification.Unknown || shader.Classification.Signals.Count > 0)
        {
            return shader.Classification;
        }
        return ShaderOriginClassifier.Classify(shader);
    }

    private static void AppendOriginComment(StringBuilder sb, ShaderClassification classification)
    {
        if (classification.Signals.Count > 0)
        {
            sb.Append($"// Origin: {classification.Summary}; signals: {string.Join(", ", classification.Signals)}\n");
        }
        else
        {
            sb.Append($"// Origin: {classification.Summary}\n");
        }
    }

    private static string FormatTags(IEnumerable<KeyValuePair<string, string>> tags) =>
        string.Join(" ", tags.Select(kv =>
        {
            var (ck, cv) = ShaderLabTagCanonicalizer.Canonicalize(kv.Key, kv.Value);
            return $"\"{EscapeString(ck)}\" = \"{EscapeString(cv)}\"";
        }));

    private static string EscapeString(string s) =>
        string.IsNullOrEmpty(s)
            ? string.Empty
            : s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    private static bool IsEnumDefault(ShaderFloatValue v, int defaultEnumValue) =>
        !v.HasPropertyName && (int)v.Value == defaultEnumValue;

    private static bool IsFloatZeroNameless(ShaderFloatValue v) =>
        !v.HasPropertyName && v.Value == 0f;

    private static bool IsFloatValueNameless(ShaderFloatValue v, float expected) =>
        !v.HasPropertyName && v.Value == expected;

    private static bool SameFloatValue(ShaderFloatValue a, ShaderFloatValue b) =>
        a.HasPropertyName == b.HasPropertyName &&
        (a.HasPropertyName
            ? string.Equals(a.PropertyName, b.PropertyName, StringComparison.Ordinal)
            : a.Value == b.Value);

    private static bool SameBlend(ShaderRtBlendState a, ShaderRtBlendState b) =>
        SameFloatValue(a.SrcBlend, b.SrcBlend) &&
        SameFloatValue(a.DestBlend, b.DestBlend) &&
        SameFloatValue(a.SrcBlendAlpha, b.SrcBlendAlpha) &&
        SameFloatValue(a.DestBlendAlpha, b.DestBlendAlpha);

    private static bool SameBlendOp(ShaderRtBlendState a, ShaderRtBlendState b) =>
        SameFloatValue(a.BlendOp, b.BlendOp) &&
        SameFloatValue(a.BlendOpAlpha, b.BlendOpAlpha);

    private static bool IsBlendDefault(ShaderRtBlendState rt) =>
        IsEnumDefault(rt.SrcBlend, (int)ShaderBlendMode.One) &&
        IsEnumDefault(rt.DestBlend, (int)ShaderBlendMode.Zero) &&
        IsEnumDefault(rt.SrcBlendAlpha, (int)ShaderBlendMode.One) &&
        IsEnumDefault(rt.DestBlendAlpha, (int)ShaderBlendMode.Zero);

    private static bool IsBlendOpDefault(ShaderRtBlendState rt) =>
        IsEnumDefault(rt.BlendOp, (int)ShaderBlendOp.Add) &&
        IsEnumDefault(rt.BlendOpAlpha, (int)ShaderBlendOp.Add);

    private static bool IsColorMaskDefault(ShaderFloatValue colMask) =>
        IsEnumDefault(colMask, (int)ShaderColorWriteMask.All);

    private static bool IsStencilDefault(ShaderStencilState st) =>
        IsFloatZeroNameless(st.Ref) &&
        IsFloatValueNameless(st.ReadMask, 255f) &&
        IsFloatValueNameless(st.WriteMask, 255f) &&
        IsStencilOpDefault(st.Op) &&
        IsStencilOpDefault(st.OpFront) &&
        IsStencilOpDefault(st.OpBack);

    private static bool IsStencilOpDefault(ShaderStencilOpState op) =>
        (IsEnumDefault(op.Comp, (int)ShaderCompareFunction.Always) ||
         IsEnumDefault(op.Comp, (int)ShaderCompareFunction.Disabled)) &&
        IsEnumDefault(op.Pass, (int)ShaderStencilOp.Keep) &&
        IsEnumDefault(op.Fail, (int)ShaderStencilOp.Keep) &&
        IsEnumDefault(op.ZFail, (int)ShaderStencilOp.Keep);

    private static bool IsFogDefault(ShaderFogState fog) =>
        fog.Mode == (int)ShaderFogMode.Unknown &&
        IsFogColorDefault(fog.Color) &&
        IsFogFloatDefault(fog.Start, "unity_FogStart") &&
        IsFogFloatDefault(fog.End, "unity_FogEnd") &&
        IsFogFloatDefault(fog.Density, "unity_FogDensity");

    private static bool IsFogColorDefault(ShaderVectorValue color) =>
        color.IsZeroAndNameless ||
        (string.Equals(color.PropertyName, "unity_FogColor", StringComparison.Ordinal) &&
         color.X.IsZeroAndNameless && color.Y.IsZeroAndNameless &&
         color.Z.IsZeroAndNameless && color.W.IsZeroAndNameless);

    private static bool IsFogFloatDefault(ShaderFloatValue fv, string builtinDefaultProp) =>
        fv.IsZeroAndNameless ||
        (string.Equals(fv.PropertyName, builtinDefaultProp, StringComparison.Ordinal) && fv.Value == 0f);

    private static string FormatEnumOrProp(ShaderFloatValue fv, Func<int, string> formatter) =>
        fv.HasPropertyName ? $"[{fv.PropertyName}]" : formatter((int)fv.Value);

    private static string FormatFloatOrProp(ShaderFloatValue fv) =>
        fv.HasPropertyName ? $"[{fv.PropertyName}]" : fv.Value.ToString(CultureInfo.InvariantCulture);

    private static string FormatIntOrProp(ShaderFloatValue fv) =>
        fv.HasPropertyName ? $"[{fv.PropertyName}]" : ((int)fv.Value).ToString(CultureInfo.InvariantCulture);

    private static string FormatCull(int v) => ((ShaderCullMode)v) switch
    {
        ShaderCullMode.Off => "Off",
        ShaderCullMode.Front => "Front",
        ShaderCullMode.Back => "Back",
        _ => v.ToString(CultureInfo.InvariantCulture)
    };

    private static string FormatZWrite(int v) => ((ShaderZWrite)v) switch
    {
        ShaderZWrite.Off => "Off",
        ShaderZWrite.On => "On",
        _ => v.ToString(CultureInfo.InvariantCulture)
    };

    private static string FormatZClip(int v) => ((ShaderZClip)v) switch
    {
        ShaderZClip.Off => "Off",
        ShaderZClip.On => "On",
        _ => v.ToString(CultureInfo.InvariantCulture)
    };

    private static string FormatCompareFunc(int v) => ((ShaderCompareFunction)v) switch
    {
        ShaderCompareFunction.Disabled => "Disabled",
        ShaderCompareFunction.Never => "Never",
        ShaderCompareFunction.Less => "Less",
        ShaderCompareFunction.Equal => "Equal",
        ShaderCompareFunction.LEqual => "LEqual",
        ShaderCompareFunction.Greater => "Greater",
        ShaderCompareFunction.NotEqual => "NotEqual",
        ShaderCompareFunction.GEqual => "GEqual",
        ShaderCompareFunction.Always => "Always",
        _ => v.ToString(CultureInfo.InvariantCulture)
    };

    private static string FormatStencilOp(int v) => ((ShaderStencilOp)v) switch
    {
        ShaderStencilOp.Keep => "Keep",
        ShaderStencilOp.Zero => "Zero",
        ShaderStencilOp.Replace => "Replace",
        ShaderStencilOp.IncrementSaturate => "IncrSat",
        ShaderStencilOp.DecrementSaturate => "DecrSat",
        ShaderStencilOp.Invert => "Invert",
        ShaderStencilOp.IncrementWrap => "IncrWrap",
        ShaderStencilOp.DecrementWrap => "DecrWrap",
        _ => v.ToString(CultureInfo.InvariantCulture)
    };

    private static string FormatBlendMode(int v) => ((ShaderBlendMode)v) switch
    {
        ShaderBlendMode.Zero => "Zero",
        ShaderBlendMode.One => "One",
        ShaderBlendMode.DstColor => "DstColor",
        ShaderBlendMode.SrcColor => "SrcColor",
        ShaderBlendMode.OneMinusDstColor => "OneMinusDstColor",
        ShaderBlendMode.SrcAlpha => "SrcAlpha",
        ShaderBlendMode.OneMinusSrcColor => "OneMinusSrcColor",
        ShaderBlendMode.DstAlpha => "DstAlpha",
        ShaderBlendMode.OneMinusDstAlpha => "OneMinusDstAlpha",
        ShaderBlendMode.SrcAlphaSaturate => "SrcAlphaSaturate",
        ShaderBlendMode.OneMinusSrcAlpha => "OneMinusSrcAlpha",
        _ => v.ToString(CultureInfo.InvariantCulture)
    };

    private static string FormatBlendOp(int v) => ((ShaderBlendOp)v) switch
    {
        ShaderBlendOp.Add => "Add",
        ShaderBlendOp.Sub => "Sub",
        ShaderBlendOp.RevSub => "RevSub",
        ShaderBlendOp.Min => "Min",
        ShaderBlendOp.Max => "Max",
        ShaderBlendOp.LogicalClear => "LogicalClear",
        ShaderBlendOp.LogicalSet => "LogicalSet",
        ShaderBlendOp.LogicalCopy => "LogicalCopy",
        ShaderBlendOp.LogicalCopyInverted => "LogicalCopyInverted",
        ShaderBlendOp.LogicalNoop => "LogicalNoop",
        ShaderBlendOp.LogicalInvert => "LogicalInvert",
        ShaderBlendOp.LogicalAnd => "LogicalAnd",
        ShaderBlendOp.LogicalNand => "LogicalNand",
        ShaderBlendOp.LogicalOr => "LogicalOr",
        ShaderBlendOp.LogicalNor => "LogicalNor",
        ShaderBlendOp.LogicalXor => "LogicalXor",
        ShaderBlendOp.LogicalEquivalence => "LogicalEquivalence",
        ShaderBlendOp.LogicalAndReverse => "LogicalAndReverse",
        ShaderBlendOp.LogicalAndInverted => "LogicalAndInverted",
        ShaderBlendOp.LogicalOrReverse => "LogicalOrReverse",
        ShaderBlendOp.LogicalOrInverted => "LogicalOrInverted",
        ShaderBlendOp.Multiply => "Multiply",
        ShaderBlendOp.Screen => "Screen",
        ShaderBlendOp.Overlay => "Overlay",
        ShaderBlendOp.Darken => "Darken",
        ShaderBlendOp.Lighten => "Lighten",
        ShaderBlendOp.ColorDodge => "ColorDodge",
        ShaderBlendOp.ColorBurn => "ColorBurn",
        ShaderBlendOp.HardLight => "HardLight",
        ShaderBlendOp.SoftLight => "SoftLight",
        ShaderBlendOp.Difference => "Difference",
        ShaderBlendOp.Exclusion => "Exclusion",
        ShaderBlendOp.HSLHue => "HSLHue",
        ShaderBlendOp.HSLSaturation => "HSLSaturation",
        ShaderBlendOp.HSLColor => "HSLColor",
        ShaderBlendOp.HSLLuminosity => "HSLLuminosity",
        _ => v.ToString(CultureInfo.InvariantCulture)
    };

    private static string FormatColorMask(int maskValue)
    {
        var mask = (ShaderColorWriteMask)maskValue;
        if (mask == ShaderColorWriteMask.None)
        {
            return "0";
        }

        var sb = new StringBuilder(4);
        if (mask.HasFlag(ShaderColorWriteMask.Red)) sb.Append('R');
        if (mask.HasFlag(ShaderColorWriteMask.Green)) sb.Append('G');
        if (mask.HasFlag(ShaderColorWriteMask.Blue)) sb.Append('B');
        if (mask.HasFlag(ShaderColorWriteMask.Alpha)) sb.Append('A');
        return sb.Length > 0 ? sb.ToString() : "0";
    }
}
