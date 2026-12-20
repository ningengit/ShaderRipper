using DXDecompiler;
using DXDecompiler.Chunks.Rdef;
using DXDecompiler.Chunks.Shex;
using DXDecompiler.Chunks.Shex.Tokens;
using DXDecompiler.Chunks.Xsgn;

namespace ShaderRipper.Core.Conversion.Spike;

/// <summary>
/// Compares original DXBC vs FXC-recompiled DXBC signatures (ISGN/OSGN)
/// and resource bindings (RDEF cbuffers, textures, samplers) using DXDecompiler.
/// </summary>
public static class DxbcReflectionComparer
{
    public static DxbcReflectionComparison Compare(byte[] originalDxbc, byte[] recompiledDxbc)
    {
        BytecodeContainer orig;
        BytecodeContainer recomp;
        try
        {
            orig = BytecodeContainer.Parse(originalDxbc);
            recomp = BytecodeContainer.Parse(recompiledDxbc);
        }
        catch (Exception ex)
        {
            return new DxbcReflectionComparison(false, false, false, false, false, false, Array.Empty<string>(), ex.Message);
        }

        var diffs = new List<string>();

        bool inMatch = CompareSignature("InputSig", orig.InputSignature, recomp.InputSignature, diffs);
        bool outMatch = CompareSignature("OutputSig", orig.OutputSignature, recomp.OutputSignature, diffs);
        bool inSemNameMatch = CompareSemanticNamesSubset("InputSemNames", orig.InputSignature, recomp.InputSignature);
        bool outSemNameMatch = CompareSemanticNamesExact("OutputSemNames", orig.OutputSignature, recomp.OutputSignature);
        bool rdefStripped = orig.ResourceDefinition is null;
        var (slotMatch, strictMatch) = CompareResourceBindings(orig.ResourceDefinition, recomp.ResourceDefinition, diffs);
        bool shexSlotMatch = CompareShexResourceSlots(orig.Shader, recomp.Shader, diffs);
        bool cbMatch = CompareConstantBuffers(orig.ResourceDefinition, recomp.ResourceDefinition, diffs);

        return new DxbcReflectionComparison(
            ParsedBoth: true,
            InputSignatureMatch: inMatch,
            OutputSignatureMatch: outMatch,
            ResourceBindingsSlotMatch: slotMatch,
            ResourceBindingsStrictMatch: strictMatch,
            ConstantBuffersMatch: cbMatch,
            Differences: diffs,
            InputSemanticsNameMatch: inSemNameMatch,
            OutputSemanticsNameMatch: outSemNameMatch,
            OriginalRdefStripped: rdefStripped,
            ShexResourceSlotsMatch: shexSlotMatch);
    }

    private static bool CompareSemanticNamesSubset(string _, InputOutputSignatureChunk? orig, InputOutputSignatureChunk? recomp)
    {
        var origSet = (orig?.Parameters ?? [])
            .Select(p => $"{p.SemanticName.ToUpperInvariant()}:{p.SemanticIndex}")
            .ToHashSet(StringComparer.Ordinal);
        var recompSet = (recomp?.Parameters ?? [])
            .Select(p => $"{p.SemanticName.ToUpperInvariant()}:{p.SemanticIndex}")
            .ToHashSet(StringComparer.Ordinal);

        return recompSet.IsSubsetOf(origSet);
    }

    private static bool CompareSemanticNamesExact(string _, InputOutputSignatureChunk? orig, InputOutputSignatureChunk? recomp)
    {
        var origSet = (orig?.Parameters ?? [])
            .Select(p => $"{p.SemanticName.ToUpperInvariant()}:{p.SemanticIndex}")
            .ToHashSet(StringComparer.Ordinal);
        var recompSet = (recomp?.Parameters ?? [])
            .Select(p => $"{p.SemanticName.ToUpperInvariant()}:{p.SemanticIndex}")
            .ToHashSet(StringComparer.Ordinal);

        return origSet.SetEquals(recompSet);
    }

    private static bool CompareShexResourceSlots(
        ShaderProgramChunk? orig,
        ShaderProgramChunk? recomp,
        List<string> diffs)
    {
        var origSlots = ExtractShexSlots(orig);
        var recompSlots = ExtractShexSlots(recomp);

        if (origSlots.SequenceEqual(recompSlots, StringComparer.Ordinal))
        {
            return true;
        }

        diffs.Add($"ShexSlots: orig=[{string.Join(", ", origSlots)}] != recomp=[{string.Join(", ", recompSlots)}]");
        return false;
    }

    private static List<string> ExtractShexSlots(ShaderProgramChunk? chunk)
    {
        var slots = new HashSet<string>(StringComparer.Ordinal);
        if (chunk?.DeclarationTokens is null)
        {
            return [];
        }

        foreach (DeclarationToken tok in chunk.DeclarationTokens)
        {
            switch (tok)
            {
                case ConstantBufferDeclarationToken cb:
                    slots.Add($"cb{cb.ConstantBufferID}");
                    break;
                case ResourceDeclarationToken res when res.Operand?.Indices.Length > 0:
                    slots.Add($"t{res.Operand.Indices[0].Value}");
                    break;
                case SamplerDeclarationToken samp when samp.Operand?.Indices.Length > 0:
                    slots.Add($"s{samp.Operand.Indices[0].Value}");
                    break;
                default:
                    if (tok.Header.OpcodeType is OpcodeType.DclUnorderedAccessViewTyped
                            or OpcodeType.DclUnorderedAccessViewRaw
                            or OpcodeType.DclUnorderedAccessViewStructured
                        && tok.Operand?.Indices.Length > 0)
                    {
                        slots.Add($"u{tok.Operand.Indices[0].Value}");
                    }
                    else if (tok.Header.OpcodeType is OpcodeType.DclResourceRaw or OpcodeType.DclResourceStructured
                        && tok.Operand?.Indices.Length > 0)
                    {
                        slots.Add($"t{tok.Operand.Indices[0].Value}");
                    }
                    break;
            }
        }

        return slots.OrderBy(s => s, StringComparer.Ordinal).ToList();
    }

    private static bool CompareSignature(
        string label,
        InputOutputSignatureChunk? orig,
        InputOutputSignatureChunk? recomp,
        List<string> diffs)
    {
        var origParams = (orig?.Parameters.ToList() ?? [])
            .Select(p => $"{p.SemanticName.ToUpperInvariant()}:{p.SemanticIndex}@r{p.Register}:{p.Mask}:{p.SystemValueType}")
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        var recompParams = (recomp?.Parameters.ToList() ?? [])
            .Select(p => $"{p.SemanticName.ToUpperInvariant()}:{p.SemanticIndex}@r{p.Register}:{p.Mask}:{p.SystemValueType}")
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        if (origParams.SequenceEqual(recompParams, StringComparer.Ordinal))
        {
            return true;
        }

        diffs.Add($"{label}: orig=[{string.Join(", ", origParams)}] != recomp=[{string.Join(", ", recompParams)}]");
        return false;
    }

    private static (bool SlotMatch, bool StrictMatch) CompareResourceBindings(
        ResourceDefinitionChunk? orig,
        ResourceDefinitionChunk? recomp,
        List<string> diffs)
    {
        var origSlots = (orig?.ResourceBindings ?? [])
            .Select(r => $"{r.Type}@{r.BindPoint}[{r.BindCount}]:{r.Dimension}")
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        var recompSlots = (recomp?.ResourceBindings ?? [])
            .Select(r => $"{r.Type}@{r.BindPoint}[{r.BindCount}]:{r.Dimension}")
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        bool slotMatch = origSlots.SequenceEqual(recompSlots, StringComparer.Ordinal);
        if (!slotMatch)
        {
            diffs.Add($"ResourceSlots: orig=[{string.Join(", ", origSlots)}] != recomp=[{string.Join(", ", recompSlots)}]");
        }

        var origStrict = (orig?.ResourceBindings ?? [])
            .Select(r => $"{r.Name}:{r.Type}@{r.BindPoint}[{r.BindCount}]:{r.Dimension}")
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        var recompStrict = (recomp?.ResourceBindings ?? [])
            .Select(r => $"{r.Name}:{r.Type}@{r.BindPoint}[{r.BindCount}]:{r.Dimension}")
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        bool strictMatch = origStrict.SequenceEqual(recompStrict, StringComparer.Ordinal);
        if (slotMatch && !strictMatch)
        {
            diffs.Add($"ResourceNames: orig=[{string.Join(", ", origStrict)}] != recomp=[{string.Join(", ", recompStrict)}]");
        }

        return (slotMatch, strictMatch);
    }

    private static bool CompareConstantBuffers(
        ResourceDefinitionChunk? orig,
        ResourceDefinitionChunk? recomp,
        List<string> diffs)
    {
        var origCbs = (orig?.ConstantBuffers ?? [])
            .Where(c => c.BufferType == ConstantBufferType.ConstantBuffer || c.BufferType == ConstantBufferType.TextureBuffer)
            .Select(c => $"{c.Name}:{c.Size}B({c.Variables.Count})")
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        var recompCbs = (recomp?.ConstantBuffers ?? [])
            .Where(c => c.BufferType == ConstantBufferType.ConstantBuffer || c.BufferType == ConstantBufferType.TextureBuffer)
            .Select(c => $"{c.Name}:{c.Size}B({c.Variables.Count})")
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

        if (origCbs.SequenceEqual(recompCbs, StringComparer.Ordinal))
        {
            return true;
        }

        diffs.Add($"ConstantBuffers: orig=[{string.Join(", ", origCbs)}] != recomp=[{string.Join(", ", recompCbs)}]");
        return false;
    }
}
