using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ShaderRipper.Core.Analysis;
using ShaderRipper.Core.Models;
using UnityVersion = ShaderRipper.Core.Models.UnityVersion;

namespace ShaderRipper.Core.Conversion;

/// <summary>
/// Assembles a single variant's vertex and fragment converted HLSL programs into one
/// self-contained ShaderLab HLSLPROGRAM body with unique IO structs, vert/frag entry points,
/// deduplicated/disambiguated declarations, and matching #pragma target.
/// </summary>
public static partial class HlslStageAssembler
{
    public sealed record VariantGroup(
        string CanonicalKey,
        string DisplayLabel,
        IReadOnlyList<string> Keywords,
        IReadOnlyList<ShaderProgramVariant> Variants);

    public sealed record ResourceDecl(
        string Kind,
        string Name,
        string? RegisterKey,
        string Text,
        IReadOnlyList<string> MemberNames);

    private sealed record StaticDecl(string Name, string Text);

    private sealed record FunctionDecl(
        string Name,
        string ReturnType,
        string Params,
        string Body,
        string FullText);

    private sealed class ParsedStage
    {
        public bool IsVertex { get; init; }
        public List<ResourceDecl> Resources { get; } = [];
        public List<StaticDecl> Statics { get; } = [];
        public string? InputStructText { get; set; }
        public string? OutputStructText { get; set; }
        public List<FunctionDecl> Helpers { get; } = [];
        public FunctionDecl? InnerMain { get; set; }
        public FunctionDecl? EntryPoint { get; set; }
        public List<string> Extras { get; } = [];
    }

    public static IReadOnlyList<VariantGroup> GroupVariantsByKeywordSet(IEnumerable<ShaderProgramVariant> variants)
    {
        return variants
            .GroupBy(v => BuildCanonicalKeywordKey(v.Keywords), StringComparer.Ordinal)
            .OrderBy(g => g.Key.Length == 0 ? 0 : 1)
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                List<string> sortedKw = g.Key.Length == 0
                    ? []
                    : g.Key.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
                string label = sortedKw.Count == 0 ? "(default / no keywords)" : g.Key;
                return new VariantGroup(g.Key, label, sortedKw, g.ToList());
            })
            .ToList();
    }

    public static VariantGroup? SelectDefaultVariantGroup(IEnumerable<ShaderProgramVariant> variants)
    {
        IReadOnlyList<VariantGroup> groups = GroupVariantsByKeywordSet(variants);
        return groups.Count > 0 ? groups[0] : null;
    }

    public static string BuildCanonicalKeywordKey(IReadOnlyList<string>? keywords)
    {
        if (keywords is null || keywords.Count == 0)
        {
            return string.Empty;
        }

        return string.Join(
            " ",
            keywords
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(k => k, StringComparer.Ordinal));
    }

    public static AssembledPassResult Assemble(
        ConversionResult? vertex,
        ConversionResult? fragment,
        IReadOnlyList<ShaderProgramVariant> allPassVariants,
        UnityVersion unityVersion,
        string selectedVariantLabel,
        int totalVariantCount,
        string? vertexSelectionReason = null,
        string? fragmentSelectionReason = null)
    {
        var conflicts = new List<string>();
        var warnings = new List<string>();

        if (vertex is null && fragment is null)
        {
            return new AssembledPassResult(
                PassAssemblyOutcome.Empty,
                "// No vertex or fragment programs in this pass.\n",
                selectedVariantLabel,
                totalVariantCount,
                null,
                null,
                null,
                null,
                null,
                conflicts,
                warnings,
                "No program variants present.");
        }

        string? vsSummary = vertex is null ? null : FormatBackendSummary(vertex);
        string? fsSummary = fragment is null ? null : FormatBackendSummary(fragment);

        if (vertex is not null) warnings.AddRange(vertex.Warnings);
        if (fragment is not null) warnings.AddRange(fragment.Warnings);

        bool vsIsMetalComment = IsMetalCommentResult(vertex);
        bool fsIsMetalComment = IsMetalCommentResult(fragment);
        bool vsHlslOk = vertex is { Success: true } && !vsIsMetalComment && !string.IsNullOrWhiteSpace(vertex.Hlsl);
        bool fsHlslOk = fragment is { Success: true } && !fsIsMetalComment && !string.IsNullOrWhiteSpace(fragment.Hlsl);

        var sb = new StringBuilder(4096);
        AppendVariantAndBackendHeader(
            sb,
            allPassVariants,
            unityVersion,
            selectedVariantLabel,
            totalVariantCount,
            vsSummary,
            fsSummary,
            vertexSelectionReason,
            fragmentSelectionReason,
            warnings);

        // Metal comment-only path
        if ((vsIsMetalComment || fsIsMetalComment) && !vsHlslOk && !fsHlslOk)
        {
            if (vertex is not null)
            {
                sb.AppendLine("// --- Vertex (Metal MSL comment-only) ---");
                sb.AppendLine(vertex.Hlsl.TrimEnd());
            }
            if (fragment is not null)
            {
                sb.AppendLine("// --- Fragment (Metal MSL comment-only) ---");
                sb.AppendLine(fragment.Hlsl.TrimEnd());
            }

            return new AssembledPassResult(
                PassAssemblyOutcome.Converted,
                NormalizeNewlines(sb.ToString()),
                selectedVariantLabel,
                totalVariantCount,
                vsSummary,
                fsSummary,
                vertex?.ShaderProfile,
                fragment?.ShaderProfile,
                null,
                conflicts,
                warnings.Distinct(StringComparer.Ordinal).ToList(),
                null);
        }

        // Neither stage produced HLSL
        if (!vsHlslOk && !fsHlslOk)
        {
            bool allUnsupported =
                (vertex is null || !string.IsNullOrWhiteSpace(vertex.UnsupportedReason)) &&
                (fragment is null || !string.IsNullOrWhiteSpace(fragment.UnsupportedReason));

            PassAssemblyOutcome failOutcome = allUnsupported
                ? PassAssemblyOutcome.Unsupported
                : PassAssemblyOutcome.FallbackStub;

            var reasons = new List<string>();
            if (vertex is not null)
            {
                string r = vertex.UnsupportedReason ?? vertex.ErrorMessage ?? "conversion failed";
                reasons.Add($"Vertex: {r}");
                sb.AppendLine("// --- Vertex (not converted) ---");
                sb.AppendLine(vertex.Hlsl.TrimEnd());
            }
            if (fragment is not null)
            {
                string r = fragment.UnsupportedReason ?? fragment.ErrorMessage ?? "conversion failed";
                reasons.Add($"Fragment: {r}");
                sb.AppendLine("// --- Fragment (not converted) ---");
                sb.AppendLine(fragment.Hlsl.TrimEnd());
            }

            return new AssembledPassResult(
                failOutcome,
                NormalizeNewlines(sb.ToString()),
                selectedVariantLabel,
                totalVariantCount,
                vsSummary,
                fsSummary,
                vertex?.ShaderProfile,
                fragment?.ShaderProfile,
                null,
                conflicts,
                warnings.Distinct(StringComparer.Ordinal).ToList(),
                string.Join(" | ", reasons));
        }

        // Derive #pragma target from the actual profiles used (including SM5 escalation).
        string? pragmaTarget = ComputePragmaTarget(
            vsHlslOk ? vertex?.ShaderProfile : null,
            fsHlslOk ? fragment?.ShaderProfile : null);

        if (vsHlslOk)
        {
            sb.AppendLine("#pragma vertex vert");
        }
        if (fsHlslOk)
        {
            sb.AppendLine("#pragma fragment frag");
        }
        if (!string.IsNullOrEmpty(pragmaTarget))
        {
            sb.AppendLine($"#pragma target {pragmaTarget}");
        }
        sb.AppendLine();

        ParsedStage? vsParsed = vsHlslOk ? ParseStageHlsl(vertex!.Hlsl, isVertex: true, vertex.EntryPoint ?? "main") : null;
        ParsedStage? fsParsed = fsHlslOk ? ParseStageHlsl(fragment!.Hlsl, isVertex: false, fragment.EntryPoint ?? "main") : null;

        // Apply per-stage renames for static globals, resources, and helpers.
        var mergedResources = new List<string>();
        var mergedHelpers = new List<string>();

        var vsIdRenames = new List<(string OldName, string NewName)>();
        var fsIdRenames = new List<(string OldName, string NewName)>();
        var vsCallRenames = new List<(string OldName, string NewName)>();
        var fsCallRenames = new List<(string OldName, string NewName)>();

        if (vsParsed is not null)
        {
            CheckIntraStageConflicts(vsParsed, "Vertex", conflicts);
        }
        if (fsParsed is not null)
        {
            CheckIntraStageConflicts(fsParsed, "Fragment", conflicts);
        }

        MergeResources(vsParsed, fsParsed, mergedResources, vsIdRenames, fsIdRenames, conflicts, warnings);
        MergeHelpers(vsParsed, fsParsed, mergedHelpers, vsCallRenames, fsCallRenames, conflicts, warnings);

        // Hoist SPIRV-Cross specialization constants (#ifndef SPIRV_CROSS_CONSTANT_ID_* ... #endif
        // and static const ... = SPIRV_CROSS_CONSTANT_ID_*;) ABOVE mergedResources so cbuffer/struct
        // array dimensions referencing them compile cleanly (fixes Legacy Shaders/VertexLit/ShadowCaster).
        var hoistedConsts = new List<string>();
        var hoistedConstNames = new HashSet<string>(StringComparer.Ordinal);
        ExtractHoistedSpecConstants(vsParsed, hoistedConsts, hoistedConstNames);
        ExtractHoistedSpecConstants(fsParsed, hoistedConsts, hoistedConstNames);

        // Disambiguate stage-local static globals so VS and FS never collide on names like COLOR or _11.
        var vsStaticRenames = new List<(string OldName, string NewName)>();
        var fsStaticRenames = new List<(string OldName, string NewName)>();
        var vsStaticTexts = new List<string>();
        var fsStaticTexts = new List<string>();

        if (vsParsed is not null && fsParsed is not null)
        {
            foreach (StaticDecl s in vsParsed.Statics)
            {
                string newName = $"_vs_{s.Name}";
                vsStaticRenames.Add((s.Name, newName));
            }
            foreach (StaticDecl s in fsParsed.Statics)
            {
                string newName = $"_fs_{s.Name}";
                fsStaticRenames.Add((s.Name, newName));
            }

            foreach (StaticDecl s in vsParsed.Statics)
            {
                string txt = ApplyIdentifierRenames(s.Text, vsIdRenames);
                txt = ApplyIdentifierRenames(txt, vsStaticRenames);
                vsStaticTexts.Add(txt);
            }
            foreach (StaticDecl s in fsParsed.Statics)
            {
                string txt = ApplyIdentifierRenames(s.Text, fsIdRenames);
                txt = ApplyIdentifierRenames(txt, fsStaticRenames);
                fsStaticTexts.Add(txt);
            }
        }
        else if (vsParsed is not null)
        {
            foreach (StaticDecl s in vsParsed.Statics)
            {
                vsStaticTexts.Add(ApplyIdentifierRenames(s.Text, vsIdRenames));
            }
        }
        else if (fsParsed is not null)
        {
            foreach (StaticDecl s in fsParsed.Statics)
            {
                fsStaticTexts.Add(ApplyIdentifierRenames(s.Text, fsIdRenames));
            }
        }

        // Emit conflicts banner if any
        foreach (string c in conflicts)
        {
            sb.AppendLine($"// WARNING (declaration conflict): {c}");
        }
        if (conflicts.Count > 0)
        {
            sb.AppendLine();
        }

        // Emit hoisted specialization constants above resources
        if (hoistedConsts.Count > 0)
        {
            foreach (string hc in hoistedConsts)
            {
                sb.AppendLine(hc);
            }
            sb.AppendLine();
        }

        // Emit merged resources
        if (mergedResources.Count > 0)
        {
            foreach (string res in mergedResources)
            {
                sb.AppendLine(res);
            }
            sb.AppendLine();
        }

        // Emit merged helper functions
        foreach (string helper in mergedHelpers)
        {
            sb.AppendLine(helper);
            sb.AppendLine();
        }

        // Emit Vertex stage
        if (vsParsed is not null)
        {
            sb.AppendLine("// ===== Vertex Stage =====");
            EmitStage(sb, vsParsed, vsStaticTexts, vsIdRenames, vsStaticRenames, vsCallRenames, "VertexInput", "VertexOutput", "vert");
        }
        else if (vertex is not null)
        {
            sb.AppendLine("// ===== Vertex Stage (fallback stub) =====");
            sb.AppendLine(vertex.Hlsl.TrimEnd());
            sb.AppendLine();
        }

        // Emit Fragment stage
        if (fsParsed is not null)
        {
            sb.AppendLine("// ===== Fragment Stage =====");
            EmitStage(sb, fsParsed, fsStaticTexts, fsIdRenames, fsStaticRenames, fsCallRenames, "FragmentInput", "FragmentOutput", "frag");
        }
        else if (fragment is not null)
        {
            sb.AppendLine("// ===== Fragment Stage (fallback stub) =====");
            sb.AppendLine(fragment.Hlsl.TrimEnd());
            sb.AppendLine();
        }

        PassAssemblyOutcome outcome = (vsHlslOk && fsHlslOk) ||
                                      (vsHlslOk && fragment is null) ||
                                      (fsHlslOk && vertex is null)
            ? PassAssemblyOutcome.Converted
            : PassAssemblyOutcome.PartialFallback;

        string? failureReason = outcome == PassAssemblyOutcome.PartialFallback
            ? (vsHlslOk
                ? $"Fragment: {fragment?.UnsupportedReason ?? fragment?.ErrorMessage ?? "conversion failed"}"
                : $"Vertex: {vertex?.UnsupportedReason ?? vertex?.ErrorMessage ?? "conversion failed"}")
            : null;

        return new AssembledPassResult(
            outcome,
            NormalizeNewlines(sb.ToString()),
            selectedVariantLabel,
            totalVariantCount,
            vsSummary,
            fsSummary,
            vsHlslOk ? vertex?.ShaderProfile : null,
            fsHlslOk ? fragment?.ShaderProfile : null,
            pragmaTarget,
            conflicts,
            warnings.Distinct(StringComparer.Ordinal).ToList(),
            failureReason);
    }

    public static string? ComputePragmaTarget(string? vertexProfile, string? fragmentProfile)
    {
        int bestRank = 0;
        string? best = null;

        foreach (string? p in new[] { vertexProfile, fragmentProfile })
        {
            if (string.IsNullOrWhiteSpace(p)) continue;

            if (p.Contains("level_9_", StringComparison.OrdinalIgnoreCase))
            {
                Consider(30, "3.0");
            }
            else if (p.Contains("_5_0", StringComparison.OrdinalIgnoreCase) || p.Contains("_5_1", StringComparison.OrdinalIgnoreCase))
            {
                Consider(50, "5.0");
            }
            else if (p.Contains("_4_5", StringComparison.OrdinalIgnoreCase))
            {
                Consider(45, "4.5");
            }
            else if (p.Contains("_4_1", StringComparison.OrdinalIgnoreCase) || p.Contains("_4_0", StringComparison.OrdinalIgnoreCase))
            {
                Consider(40, "4.0");
            }
            else if (p.Contains("_3_0", StringComparison.OrdinalIgnoreCase))
            {
                Consider(30, "3.0");
            }
        }

        return best;

        void Consider(int rank, string target)
        {
            if (rank > bestRank)
            {
                bestRank = rank;
                best = target;
            }
        }
    }

    private static void AppendVariantAndBackendHeader(
        StringBuilder sb,
        IReadOnlyList<ShaderProgramVariant> allPassVariants,
        UnityVersion unityVersion,
        string selectedVariantLabel,
        int totalVariantCount,
        string? vsSummary,
        string? fsSummary,
        string? vertexSelectionReason,
        string? fragmentSelectionReason,
        List<string> warnings)
    {
        int omitted = Math.Max(0, totalVariantCount - 1);
        string omitNote = omitted > 0
            ? $"{omitted} other variant(s) not emitted yet - Stage 5c"
            : "only variant in pass";
        sb.AppendLine($"// Variant: {selectedVariantLabel} (1 of {Math.Max(1, totalVariantCount)}; {omitNote})");

        var backendParts = new List<string>();
        if (!string.IsNullOrEmpty(vsSummary)) backendParts.Add($"Vertex={vsSummary}");
        if (!string.IsNullOrEmpty(fsSummary)) backendParts.Add($"Fragment={fsSummary}");
        if (backendParts.Count > 0)
        {
            sb.AppendLine($"// Backends: {string.Join(" | ", backendParts)}");
        }

        if (!string.IsNullOrWhiteSpace(vertexSelectionReason))
        {
            sb.AppendLine($"// Selection (Vertex): {vertexSelectionReason}");
        }
        if (!string.IsNullOrWhiteSpace(fragmentSelectionReason))
        {
            sb.AppendLine($"// Selection (Fragment): {fragmentSelectionReason}");
        }

        if (allPassVariants.Count > 0)
        {
            PassKeywordAnalysis kwAnalysis = KeywordGroupAnalyzer.AnalyzePass(allPassVariants, unityVersion);
            if (kwAnalysis.PragmaLines.Count > 0)
            {
                sb.AppendLine("// Keyword pragmas kept commented out until Stage 5c variant dispatch:");
                foreach (string pragma in kwAnalysis.PragmaLines)
                {
                    sb.AppendLine($"// {pragma}");
                }
            }
            foreach (string w in kwAnalysis.WarningLines)
            {
                sb.AppendLine(w);
            }
        }

        foreach (string w in warnings.Distinct(StringComparer.Ordinal))
        {
            if (w.Contains("Escalated shader profile", StringComparison.OrdinalIgnoreCase) ||
                w.Contains("MultiView", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine($"// Note: {w}");
            }
        }
    }

    private static void EmitStage(
        StringBuilder sb,
        ParsedStage stage,
        List<string> staticTexts,
        List<(string OldName, string NewName)> resourceRenames,
        List<(string OldName, string NewName)> staticRenames,
        List<(string OldName, string NewName)> callRenames,
        string inputStructName,
        string outputStructName,
        string entryPointName)
    {
        foreach (string extra in stage.Extras)
        {
            sb.AppendLine(extra);
        }

        foreach (string st in staticTexts)
        {
            sb.AppendLine(st);
        }
        if (staticTexts.Count > 0)
        {
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(stage.InputStructText))
        {
            string inputText = stage.InputStructText.Replace("SPIRV_Cross_Input", inputStructName, StringComparison.Ordinal);
            sb.AppendLine(inputText);
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(stage.OutputStructText))
        {
            string outputText = stage.OutputStructText.Replace("SPIRV_Cross_Output", outputStructName, StringComparison.Ordinal);
            sb.AppendLine(outputText);
            sb.AppendLine();
        }

        if (stage.InnerMain is not null)
        {
            string innerText = stage.InnerMain.FullText;
            innerText = ApplyIdentifierRenames(innerText, resourceRenames);
            innerText = ApplyIdentifierRenames(innerText, staticRenames);
            innerText = ApplyCallRenames(innerText, callRenames);
            sb.AppendLine(innerText);
            sb.AppendLine();
        }

        if (stage.EntryPoint is not null)
        {
            string epText = stage.EntryPoint.FullText;
            // Rewrite entry signature name and IO struct names without touching member accesses.
            epText = Regex.Replace(
                epText,
                $@"\b{Regex.Escape(stage.EntryPoint.Name)}\s*\(",
                $"{entryPointName}(",
                RegexOptions.CultureInvariant);
            epText = epText
                .Replace("SPIRV_Cross_Input", inputStructName, StringComparison.Ordinal)
                .Replace("SPIRV_Cross_Output", outputStructName, StringComparison.Ordinal);
            epText = ApplyIdentifierRenames(epText, resourceRenames);
            epText = ApplyIdentifierRenames(epText, staticRenames);
            epText = ApplyCallRenames(epText, callRenames);
            sb.AppendLine(epText);
            sb.AppendLine();
        }
    }

    private static void CheckIntraStageConflicts(ParsedStage stage, string stageLabel, List<string> conflicts)
    {
        var seenRegs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (ResourceDecl r in stage.Resources)
        {
            if (string.IsNullOrEmpty(r.RegisterKey)) continue;
            if (seenRegs.TryGetValue(r.RegisterKey, out string? existingName))
            {
                conflicts.Add($"{stageLabel} has conflicting declarations on register({r.RegisterKey}): '{existingName}' and '{r.Name}'.");
            }
            else
            {
                seenRegs[r.RegisterKey] = r.Name;
            }
        }
    }

    private static void MergeResources(
        ParsedStage? vs,
        ParsedStage? fs,
        List<string> mergedOut,
        List<(string OldName, string NewName)> vsRenames,
        List<(string OldName, string NewName)> fsRenames,
        List<string> conflicts,
        List<string> warnings)
    {
        if (vs is null && fs is null) return;
        if (vs is not null && fs is null)
        {
            foreach (ResourceDecl r in vs.Resources) mergedOut.Add(r.Text);
            return;
        }
        if (fs is not null && vs is null)
        {
            foreach (ResourceDecl r in fs.Resources) mergedOut.Add(r.Text);
            return;
        }

        // Pair by register key first, then by (kind, name) for non-register resources (e.g. auxiliary structs).
        var fsMatched = new HashSet<int>();
        var emittedGlobalSymbols = new HashSet<string>(StringComparer.Ordinal);

        void EmitVs(ResourceDecl decl, string text)
        {
            mergedOut.Add(text);
            RecordEmittedSymbols(decl, text, emittedGlobalSymbols);
        }

        void EmitFs(ResourceDecl decl, string text)
        {
            mergedOut.Add(text);
            RecordEmittedSymbols(decl, text, emittedGlobalSymbols);
        }

        foreach (ResourceDecl vr in vs!.Resources)
        {
            int matchIdx = FindMatchingResourceIndex(vr, fs!.Resources, fsMatched);
            if (matchIdx < 0)
            {
                string vrText = DisambiguateAgainstEmitted(vr, "vs_", emittedGlobalSymbols, vsRenames, warnings);
                EmitVs(vr, vrText);
                continue;
            }

            fsMatched.Add(matchIdx);
            ResourceDecl fr = fs.Resources[matchIdx];

            if (string.Equals(NormalizeForCompare(vr.Text), NormalizeForCompare(fr.Text), StringComparison.Ordinal))
            {
                // Identical declaration across both stages — emit once!
                string sharedText = DisambiguateAgainstEmitted(vr, "vs_", emittedGlobalSymbols, vsRenames, warnings);
                if (!ReferenceEquals(sharedText, vr.Text) && !string.Equals(sharedText, vr.Text, StringComparison.Ordinal))
                {
                    // Rare case where a matched identical decl collided with an earlier emitted symbol; keep both stages consistent.
                    DisambiguateAgainstEmitted(fr, "vs_", new HashSet<string>(emittedGlobalSymbols, StringComparer.Ordinal), fsRenames, []);
                }
                EmitVs(vr, sharedText);
                continue;
            }

            // Differing declaration sharing the same register or symbol name.
            // If both already have distinct symbol names (e.g. UnityPerDraw vs UnityPerMaterial),
            // preserve Unity's exact cbuffer names; only rename colliding member names (e.g. cb1_m0).
            bool distinctNames = !string.Equals(vr.Name, fr.Name, StringComparison.Ordinal);
            if (distinctNames && !string.IsNullOrEmpty(vr.RegisterKey))
            {
                string vrText = vr.Text;
                string frText = fr.Text;

                if (vr.Kind == "cbuffer" && fr.Kind == "cbuffer")
                {
                    var sharedMembers = new HashSet<string>(vr.MemberNames, StringComparer.Ordinal);
                    sharedMembers.IntersectWith(fr.MemberNames);
                    sharedMembers.UnionWith(emittedGlobalSymbols.Intersect(vr.MemberNames, StringComparer.Ordinal));
                    if (sharedMembers.Count > 0)
                    {
                        vrText = RenameCbufferMembers(vrText, sharedMembers, "vs_", vsRenames);
                        frText = RenameCbufferMembers(frText, sharedMembers, "fs_", fsRenames);
                    }
                }
                else
                {
                    vrText = DisambiguateAgainstEmitted(vr, "vs_", emittedGlobalSymbols, vsRenames, warnings);
                }

                warnings.Add($"Register {vr.RegisterKey} differs between Vertex ('{vr.Name}') and Fragment ('{fr.Name}'); kept both with distinct names.");
                mergedOut.Add($"// Note: register({vr.RegisterKey}) has distinct layouts per stage (legal for separate vert/frag entry points)");
                EmitVs(vr, vrText);

                if (fr.Kind == "cbuffer")
                {
                    var fsCollide = new HashSet<string>(fr.MemberNames, StringComparer.Ordinal);
                    fsCollide.IntersectWith(emittedGlobalSymbols);
                    if (fsCollide.Count > 0)
                    {
                        frText = RenameCbufferMembers(frText, fsCollide, "fs_", fsRenames);
                    }
                }
                else
                {
                    frText = DisambiguateAgainstEmitted(fr, "fs_", emittedGlobalSymbols, fsRenames, warnings);
                }
                EmitFs(fr, frText);
                continue;
            }

            if (!string.IsNullOrEmpty(vr.RegisterKey))
            {
                warnings.Add($"Register {vr.RegisterKey} differs between Vertex ('{vr.Name}') and Fragment ('{fr.Name}'); kept both with vs_/fs_ prefixes.");
            }
            else
            {
                conflicts.Add($"Declaration '{vr.Name}' differs between Vertex and Fragment; disambiguated with vs_/fs_ prefixes.");
            }

            string vsDisambig = RenameResourceDecl(vr, "vs_", vsRenames);
            string fsDisambig = RenameResourceDecl(fr, "fs_", fsRenames);
            if (!string.IsNullOrEmpty(vr.RegisterKey))
            {
                mergedOut.Add($"// Note: register({vr.RegisterKey}) has distinct layouts per stage (legal for separate vert/frag entry points)");
            }
            EmitVs(vr, vsDisambig);
            EmitFs(fr, fsDisambig);
        }

        for (int i = 0; i < fs!.Resources.Count; i++)
        {
            if (!fsMatched.Contains(i))
            {
                ResourceDecl fr = fs.Resources[i];
                string frText = DisambiguateAgainstEmitted(fr, "fs_", emittedGlobalSymbols, fsRenames, warnings);
                EmitFs(fr, frText);
            }
        }
    }

    private static void RecordEmittedSymbols(ResourceDecl decl, string emittedText, HashSet<string> emittedGlobalSymbols)
    {
        if (decl.Kind == "cbuffer")
        {
            foreach (Match m in CbufferMemberRegex().Matches(emittedText))
            {
                emittedGlobalSymbols.Add(m.Groups["name"].Value);
            }
        }
        else if (decl.Kind == "resource")
        {
            Match rm = ResourceDeclRegex().Match(emittedText);
            if (rm.Success)
            {
                emittedGlobalSymbols.Add(rm.Groups["name"].Value);
            }
            else
            {
                Match lm = LooseGlobalDeclRegex().Match(emittedText);
                if (lm.Success)
                {
                    emittedGlobalSymbols.Add(lm.Groups["name"].Value);
                }
                else
                {
                    emittedGlobalSymbols.Add(decl.Name);
                }
            }
        }
    }

    private static string DisambiguateAgainstEmitted(
        ResourceDecl decl,
        string prefix,
        HashSet<string> emittedGlobalSymbols,
        List<(string OldName, string NewName)> stageRenames,
        List<string> warnings)
    {
        if (decl.Kind == "cbuffer")
        {
            var colliding = new HashSet<string>(decl.MemberNames, StringComparer.Ordinal);
            colliding.IntersectWith(emittedGlobalSymbols);
            if (colliding.Count == 0)
            {
                return decl.Text;
            }

            warnings.Add($"Cbuffer '{decl.Name}' has {colliding.Count} member name collision(s) with another declaration; prefixed colliding members with '{prefix}'.");
            return RenameCbufferMembers(decl.Text, colliding, prefix, stageRenames);
        }

        if (decl.Kind == "resource" && emittedGlobalSymbols.Contains(decl.Name))
        {
            warnings.Add($"Resource/global '{decl.Name}' collides with an already-emitted symbol; prefixed with '{prefix}'.");
            return RenameResourceDecl(decl, prefix, stageRenames);
        }

        return decl.Text;
    }

    private static string RenameCbufferMembers(
        string cbufferText,
        HashSet<string> membersToRename,
        string prefix,
        List<(string OldName, string NewName)> stageRenames)
    {
        string text = cbufferText;
        foreach (string member in membersToRename)
        {
            string newMember = prefix + member;
            text = Regex.Replace(
                text,
                $@"\b{Regex.Escape(member)}\b",
                newMember,
                RegexOptions.CultureInvariant);
            stageRenames.Add((member, newMember));
        }
        return text;
    }

    private static int FindMatchingResourceIndex(ResourceDecl vr, List<ResourceDecl> fsList, HashSet<int> matched)
    {
        if (!string.IsNullOrEmpty(vr.RegisterKey))
        {
            for (int i = 0; i < fsList.Count; i++)
            {
                if (matched.Contains(i)) continue;
                if (string.Equals(vr.RegisterKey, fsList[i].RegisterKey, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }

        for (int i = 0; i < fsList.Count; i++)
        {
            if (matched.Contains(i)) continue;
            if (string.Equals(vr.Name, fsList[i].Name, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private static string RenameResourceDecl(
        ResourceDecl decl,
        string prefix,
        List<(string OldName, string NewName)> stageRenames)
    {
        string newDeclName = prefix + decl.Name;
        string text = Regex.Replace(
            decl.Text,
            $@"\b{Regex.Escape(decl.Name)}\b",
            newDeclName,
            RegexOptions.CultureInvariant);

        if (decl.Kind == "resource" || decl.Kind == "struct")
        {
            stageRenames.Add((decl.Name, newDeclName));
        }
        else if (decl.Kind == "cbuffer")
        {
            foreach (string member in decl.MemberNames)
            {
                string newMember = prefix + member;
                text = Regex.Replace(
                    text,
                    $@"\b{Regex.Escape(member)}\b",
                    newMember,
                    RegexOptions.CultureInvariant);
                stageRenames.Add((member, newMember));
            }
        }

        return text;
    }

    private static void MergeHelpers(
        ParsedStage? vs,
        ParsedStage? fs,
        List<string> mergedOut,
        List<(string OldName, string NewName)> vsCalls,
        List<(string OldName, string NewName)> fsCalls,
        List<string> conflicts,
        List<string> warnings)
    {
        var allVs = vs?.Helpers ?? [];
        var allFs = fs?.Helpers ?? [];
        var fsMatched = new HashSet<int>();

        foreach (FunctionDecl vh in allVs)
        {
            int idx = -1;
            for (int i = 0; i < allFs.Count; i++)
            {
                if (!fsMatched.Contains(i) && string.Equals(allFs[i].Name, vh.Name, StringComparison.Ordinal))
                {
                    idx = i;
                    break;
                }
            }

            if (idx < 0)
            {
                mergedOut.Add(vh.FullText);
                continue;
            }

            fsMatched.Add(idx);
            FunctionDecl fh = allFs[idx];
            if (string.Equals(NormalizeForCompare(vh.FullText), NormalizeForCompare(fh.FullText), StringComparison.Ordinal))
            {
                mergedOut.Add(vh.FullText);
            }
            else
            {
                string newVs = $"_vs_{vh.Name}";
                string newFs = $"_fs_{fh.Name}";
                vsCalls.Add((vh.Name, newVs));
                fsCalls.Add((fh.Name, newFs));
                conflicts.Add($"Helper function '{vh.Name}' differs between Vertex and Fragment; disambiguated as '{newVs}' / '{newFs}'.");
                warnings.Add($"Disambiguated helper function '{vh.Name}' across stages.");
                mergedOut.Add(Regex.Replace(vh.FullText, $@"\b{Regex.Escape(vh.Name)}\s*\(", $"{newVs}("));
                mergedOut.Add(Regex.Replace(fh.FullText, $@"\b{Regex.Escape(fh.Name)}\s*\(", $"{newFs}("));
            }
        }

        for (int i = 0; i < allFs.Count; i++)
        {
            if (!fsMatched.Contains(i))
            {
                mergedOut.Add(allFs[i].FullText);
            }
        }
    }

    private static ParsedStage ParseStageHlsl(string rawHlsl, bool isVertex, string entryPointName)
    {
        var stage = new ParsedStage { IsVertex = isVertex };
        string text = NormalizeNewlines(rawHlsl);

        // Remove any #include directives so assembled code is always self-contained.
        text = IncludeLineRegex().Replace(text, "// [removed #include]");

        int i = 0;
        int n = text.Length;

        while (i < n)
        {
            // Skip whitespace and top-level comments
            while (i < n && char.IsWhiteSpace(text[i])) i++;
            if (i >= n) break;

            if (text[i] == '/' && i + 1 < n && text[i + 1] == '/')
            {
                int nl = text.IndexOf('\n', i);
                i = nl < 0 ? n : nl + 1;
                continue;
            }
            if (text[i] == '/' && i + 1 < n && text[i + 1] == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? n : end + 2;
                continue;
            }

            if (text[i] == '#')
            {
                int nl = text.IndexOf('\n', i);
                string line = nl < 0 ? text[i..] : text[i..nl];
                i = nl < 0 ? n : nl + 1;
                stage.Extras.Add(line.TrimEnd());
                continue;
            }

            // Read one top-level item ending at ';' (at brace depth 0) or matching '}' for function definitions.
            int start = i;
            int braceDepth = 0;
            bool sawOpenBrace = false;
            bool inStr = false;

            while (i < n)
            {
                char c = text[i];
                if (inStr)
                {
                    if (c == '\\' && i + 1 < n) { i += 2; continue; }
                    if (c == '"') inStr = false;
                    i++;
                    continue;
                }
                if (c == '/' && i + 1 < n && text[i + 1] == '/')
                {
                    int nl = text.IndexOf('\n', i);
                    i = nl < 0 ? n : nl + 1;
                    continue;
                }
                if (c == '/' && i + 1 < n && text[i + 1] == '*')
                {
                    int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = end < 0 ? n : end + 2;
                    continue;
                }

                if (c == '"')
                {
                    inStr = true;
                    i++;
                    continue;
                }
                if (c == '{')
                {
                    sawOpenBrace = true;
                    braceDepth++;
                    i++;
                    continue;
                }
                if (c == '}')
                {
                    braceDepth--;
                    i++;
                    if (sawOpenBrace && braceDepth == 0)
                    {
                        // Function definitions end at '}', whereas cbuffer/struct/static-init end with optional trailing ';'.
                        int j = i;
                        while (j < n && (text[j] == ' ' || text[j] == '\t' || text[j] == '\r')) j++;
                        if (j < n && text[j] == ';')
                        {
                            i = j + 1;
                        }
                        break;
                    }
                    continue;
                }
                if (c == ';' && braceDepth == 0)
                {
                    i++;
                    break;
                }

                i++;
            }

            string item = text[start..i].Trim();
            if (item.Length == 0) continue;

            ClassifyTopLevelItem(stage, item, isVertex, entryPointName);
        }

        return stage;
    }

    private static void ClassifyTopLevelItem(ParsedStage stage, string item, bool isVertex, string entryPointName)
    {
        // cbuffer <name> [: register(bN)] { ... };
        Match cbMatch = CbufferHeaderRegex().Match(item);
        if (cbMatch.Success)
        {
            string cbName = cbMatch.Groups["name"].Value;
            string reg = cbMatch.Groups["reg"].Success ? cbMatch.Groups["reg"].Value.ToLowerInvariant() : string.Empty;
            var members = new List<string>();
            int open = item.IndexOf('{');
            int close = item.LastIndexOf('}');
            if (open >= 0 && close > open)
            {
                string body = item[(open + 1)..close];
                foreach (Match mm in CbufferMemberRegex().Matches(body))
                {
                    members.Add(mm.Groups["name"].Value);
                }
            }
            stage.Resources.Add(new ResourceDecl("cbuffer", cbName, reg.Length > 0 ? reg : null, item, members));
            return;
        }

        // struct <name> { ... };
        Match structMatch = StructHeaderRegex().Match(item);
        if (structMatch.Success)
        {
            string structName = structMatch.Groups["name"].Value;
            if (string.Equals(structName, "SPIRV_Cross_Input", StringComparison.Ordinal))
            {
                stage.InputStructText = item;
                return;
            }
            if (string.Equals(structName, "SPIRV_Cross_Output", StringComparison.Ordinal))
            {
                stage.OutputStructText = item;
                return;
            }
            stage.Resources.Add(new ResourceDecl("struct", structName, null, item, []));
            return;
        }

        // static / static const global
        if (item.StartsWith("static ", StringComparison.Ordinal) || item.StartsWith("static\t", StringComparison.Ordinal))
        {
            Match sm = StaticNameRegex().Match(item);
            if (sm.Success)
            {
                stage.Statics.Add(new StaticDecl(sm.Groups["name"].Value, item));
                return;
            }
        }

        // Function definition
        if (item.Contains('{') && item.EndsWith('}'))
        {
            Match fm = FunctionHeaderRegex().Match(item);
            if (fm.Success)
            {
                string fnName = fm.Groups["name"].Value;
                string ret = fm.Groups["ret"].Value.Trim();
                string parms = fm.Groups["params"].Value;
                int open = item.IndexOf('{');
                string body = open >= 0 ? item[open..] : string.Empty;
                var decl = new FunctionDecl(fnName, ret, parms, body, item);

                if ((isVertex && string.Equals(fnName, "vert_main", StringComparison.Ordinal)) ||
                    (!isVertex && string.Equals(fnName, "frag_main", StringComparison.Ordinal)))
                {
                    stage.InnerMain = decl;
                }
                else if (string.Equals(fnName, "main", StringComparison.Ordinal) ||
                         string.Equals(fnName, entryPointName, StringComparison.Ordinal))
                {
                    stage.EntryPoint = decl;
                }
                else
                {
                    stage.Helpers.Add(decl);
                }
                return;
            }
        }

        // Single-line resource declaration (Texture*, Sampler*, Buffer*, uniform, or loose $Globals scalar/vector/matrix)
        Match rm = ResourceDeclRegex().Match(item);
        if (rm.Success)
        {
            string resName = rm.Groups["name"].Value;
            string? reg = rm.Groups["reg"].Success ? rm.Groups["reg"].Value.ToLowerInvariant() : null;
            stage.Resources.Add(new ResourceDecl("resource", resName, reg, item, []));
            return;
        }

        Match lm = LooseGlobalDeclRegex().Match(item);
        if (lm.Success)
        {
            string resName = lm.Groups["name"].Value;
            stage.Resources.Add(new ResourceDecl("resource", resName, null, item, []));
            return;
        }

        stage.Extras.Add(item);
    }

    private static void ExtractHoistedSpecConstants(
        ParsedStage? stage,
        List<string> hoistedOut,
        HashSet<string> hoistedNames)
    {
        if (stage is null)
        {
            return;
        }

        var remainingExtras = new List<string>();
        bool insideSpecGuard = false;
        foreach (string extra in stage.Extras)
        {
            string trimmed = extra.Trim();
            if (trimmed.StartsWith("#ifndef SPIRV_CROSS_CONSTANT_ID_", StringComparison.Ordinal) ||
                trimmed.StartsWith("#ifdef SPIRV_CROSS_CONSTANT_ID_", StringComparison.Ordinal))
            {
                insideSpecGuard = true;
                hoistedOut.Add(extra);
                continue;
            }
            if (insideSpecGuard)
            {
                hoistedOut.Add(extra);
                if (trimmed.StartsWith("#endif", StringComparison.Ordinal))
                {
                    insideSpecGuard = false;
                }
                continue;
            }
            if (extra.Contains("SPIRV_CROSS_CONSTANT_ID_", StringComparison.Ordinal))
            {
                hoistedOut.Add(extra);
            }
            else
            {
                remainingExtras.Add(extra);
            }
        }
        // Deduplicate identical consecutive #ifndef/#define/#endif blocks across VS/FS? Wait: #ifndef is already idempotent!
        stage.Extras.Clear();
        stage.Extras.AddRange(remainingExtras);

        var remainingStatics = new List<StaticDecl>();
        foreach (StaticDecl st in stage.Statics)
        {
            if (st.Text.Contains("SPIRV_CROSS_CONSTANT_ID_", StringComparison.Ordinal))
            {
                if (hoistedNames.Add(st.Name))
                {
                    hoistedOut.Add(st.Text);
                }
            }
            else
            {
                remainingStatics.Add(st);
            }
        }
        stage.Statics.Clear();
        stage.Statics.AddRange(remainingStatics);
    }

    private static string ApplyIdentifierRenames(string text, IReadOnlyList<(string OldName, string NewName)> renames)
    {
        if (renames.Count == 0 || string.IsNullOrEmpty(text))
        {
            return text;
        }

        string updated = text;
        // Rename longer identifiers first to avoid prefix interference, with negative lookbehind for '.' (member access).
        foreach (var (oldName, newName) in renames.OrderByDescending(r => r.OldName.Length))
        {
            updated = Regex.Replace(
                updated,
                $@"(?<!\.)\b{Regex.Escape(oldName)}\b(?!\s*\()",
                newName,
                RegexOptions.CultureInvariant);
        }
        return updated;
    }

    private static string ApplyCallRenames(string text, IReadOnlyList<(string OldName, string NewName)> renames)
    {
        if (renames.Count == 0 || string.IsNullOrEmpty(text))
        {
            return text;
        }

        string updated = text;
        foreach (var (oldName, newName) in renames.OrderByDescending(r => r.OldName.Length))
        {
            updated = Regex.Replace(
                updated,
                $@"(?<!\.)\b{Regex.Escape(oldName)}\s*\(",
                $"{newName}(",
                RegexOptions.CultureInvariant);
        }
        return updated;
    }

    private static bool IsMetalCommentResult(ConversionResult? result) =>
        result is { Success: true } &&
        string.Equals(result.ShaderProfile, "msl_comment", StringComparison.OrdinalIgnoreCase);

    private static string FormatBackendSummary(ConversionResult r)
    {
        string prof = string.IsNullOrEmpty(r.ShaderProfile) ? "?" : r.ShaderProfile;
        string esc = r.EscalatedToSm5 ? ", escalated->SM5" : string.Empty;
        string cache = r.FromCache ? ", cached" : string.Empty;
        string state = r.Success
            ? "OK"
            : (!string.IsNullOrWhiteSpace(r.UnsupportedReason) ? "UNSUPPORTED" : "FALLBACK");
        return $"{r.SourceBackend} ({r.ConverterId}, {prof}{esc}{cache}) [{state}]";
    }

    private static string NormalizeForCompare(string s) =>
        WhitespaceRegex().Replace(s.Trim(), " ");

    private static string NormalizeNewlines(string s) =>
        s.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    [GeneratedRegex(@"^\s*#include\b[^\n]*", RegexOptions.Multiline | RegexOptions.Compiled)]
    private static partial Regex IncludeLineRegex();

    [GeneratedRegex(@"^cbuffer\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*(?::\s*register\((?<reg>[A-Za-z0-9]+)\))?\s*\{", RegexOptions.Compiled)]
    private static partial Regex CbufferHeaderRegex();

    [GeneratedRegex(@"\b(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*(?:\[[^\]]*\])?\s*(?::\s*packoffset\([^)]+\))?\s*;", RegexOptions.Compiled)]
    private static partial Regex CbufferMemberRegex();

    [GeneratedRegex(@"^struct\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\{", RegexOptions.Compiled)]
    private static partial Regex StructHeaderRegex();

    [GeneratedRegex(@"^static(?:\s+const)?\s+[A-Za-z_][A-Za-z0-9_<>,\s]*?\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*(?:\[|;|=)", RegexOptions.Compiled)]
    private static partial Regex StaticNameRegex();

    [GeneratedRegex(@"^(?<ret>[A-Za-z_][A-Za-z0-9_<>,\s]*?)\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\((?<params>[^)]*)\)\s*\{", RegexOptions.Compiled)]
    private static partial Regex FunctionHeaderRegex();

    [GeneratedRegex(@"(?:Texture|Sampler|Buffer|StructuredBuffer|ByteAddressBuffer|RWTexture|RWBuffer|RWStructuredBuffer|RWByteAddressBuffer|uniform\b)[^;]*?\b(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*(?:\[[^\]]*\])?\s*(?::\s*register\((?<reg>[A-Za-z0-9]+)\))?\s*;", RegexOptions.Compiled)]
    private static partial Regex ResourceDeclRegex();

    [GeneratedRegex(@"^(?:row_major\s+|column_major\s+)?(?:float|int|uint|half|bool)[234]?(?:x[234])?\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*(?:\[\d+\])?\s*;$", RegexOptions.Compiled)]
    private static partial Regex LooseGlobalDeclRegex();

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex WhitespaceRegex();
}
