using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Analysis;

public sealed record KeywordGroup(
    IReadOnlyList<string> Keywords,
    bool HasNone,
    string? KnownBuiltinPragma)
{
    public string CanonicalId => $"{(HasNone ? "_" : "")}|{string.Join(" ", Keywords)}";
}

public sealed record StageKeywordAnalysis(
    ShaderStage Stage,
    bool IsExactProduct,
    IReadOnlyList<KeywordGroup> Groups,
    IReadOnlyList<string> ExplicitVariantSets);

public sealed record PassKeywordAnalysis(
    IReadOnlyList<StageKeywordAnalysis> Stages,
    IReadOnlyList<string> PragmaLines,
    IReadOnlyList<string> WarningLines);

/// <summary>
/// Analyzes observed keyword combinations per stage and per pass to factor independent
/// keyword axes into Unity #pragma multi_compile directives (without guessing).
/// </summary>
public static class KeywordGroupAnalyzer
{
    private static readonly ShaderStage[] StageOrder =
    [
        ShaderStage.Vertex,
        ShaderStage.Fragment,
        ShaderStage.Geometry,
        ShaderStage.Hull,
        ShaderStage.Domain,
        ShaderStage.RayTracing
    ];

    public static StageKeywordAnalysis AnalyzeStage(ShaderStage stage, IEnumerable<IReadOnlyList<string>> variantKeywordLists)
    {
        var distinctSets = new List<SortedSet<string>>();
        var seenSetKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (IReadOnlyList<string> list in variantKeywordLists)
        {
            var normalized = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string kw in list)
            {
                if (!string.IsNullOrWhiteSpace(kw))
                {
                    normalized.Add(kw);
                }
            }

            string key = normalized.Count == 0 ? "(default)" : string.Join(" ", normalized);
            if (seenSetKeys.Add(key))
            {
                distinctSets.Add(normalized);
            }
        }

        var explicitLabels = distinctSets
            .Select(s => s.Count == 0 ? "(default)" : string.Join(" ", s))
            .OrderBy(s => s == "(default)" ? string.Empty : s, StringComparer.Ordinal)
            .ToList();

        var allKeywords = distinctSets
            .SelectMany(s => s)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        if (allKeywords.Count == 0)
        {
            return new StageKeywordAnalysis(stage, IsExactProduct: true, Array.Empty<KeywordGroup>(), explicitLabels);
        }

        // Track co-occurring pairs across all distinct keyword sets.
        var coOccurs = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (string kw in allKeywords)
        {
            coOccurs[kw] = new HashSet<string>(StringComparer.Ordinal);
        }

        foreach (SortedSet<string> set in distinctSets)
        {
            foreach (string a in set)
            {
                foreach (string b in set)
                {
                    if (!string.Equals(a, b, StringComparison.Ordinal))
                    {
                        coOccurs[a].Add(b);
                    }
                }
            }
        }

        // Partition into candidate mutual-exclusion components (edges between keywords that never co-occur).
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var components = new List<List<string>>();

        foreach (string seed in allKeywords)
        {
            if (!visited.Add(seed))
            {
                continue;
            }

            var comp = new List<string>();
            var queue = new Queue<string>();
            queue.Enqueue(seed);

            while (queue.Count > 0)
            {
                string cur = queue.Dequeue();
                comp.Add(cur);

                foreach (string other in allKeywords)
                {
                    if (!visited.Contains(other) && !coOccurs[cur].Contains(other))
                    {
                        visited.Add(other);
                        queue.Enqueue(other);
                    }
                }
            }

            comp.Sort(StringComparer.Ordinal);
            components.Add(comp);
        }

        // Verify exact mutually-exclusive clique per component: no two members of a component may co-occur.
        foreach (List<string> comp in components)
        {
            for (int i = 0; i < comp.Count; i++)
            {
                for (int j = i + 1; j < comp.Count; j++)
                {
                    if (coOccurs[comp[i]].Contains(comp[j]))
                    {
                        return new StageKeywordAnalysis(stage, IsExactProduct: false, Array.Empty<KeywordGroup>(), explicitLabels);
                    }
                }
            }
        }

        // Determine HasNone per component and verify exact Cartesian product cardinality.
        var groups = new List<KeywordGroup>(components.Count);
        long expectedProductCount = 1;
        foreach (List<string> comp in components)
        {
            bool hasNone = distinctSets.Any(s => !comp.Any(s.Contains));
            int optionCount = comp.Count + (hasNone ? 1 : 0);
            try
            {
                expectedProductCount = checked(expectedProductCount * optionCount);
            }
            catch (OverflowException)
            {
                return new StageKeywordAnalysis(stage, IsExactProduct: false, Array.Empty<KeywordGroup>(), explicitLabels);
            }

            string? builtin = MatchKnownBuiltinPragma(comp, hasNone);
            groups.Add(new KeywordGroup(comp, hasNone, builtin));
        }

        if (expectedProductCount != distinctSets.Count)
        {
            return new StageKeywordAnalysis(stage, IsExactProduct: false, Array.Empty<KeywordGroup>(), explicitLabels);
        }

        groups = groups
            .OrderBy(g => g.KnownBuiltinPragma is null ? 1 : 0)
            .ThenBy(g => g.KnownBuiltinPragma ?? g.CanonicalId, StringComparer.Ordinal)
            .ToList();

        return new StageKeywordAnalysis(stage, IsExactProduct: true, groups, explicitLabels);
    }

    public static PassKeywordAnalysis AnalyzePass(IReadOnlyList<ShaderProgramVariant> variants, UnityVersion unityVersion)
    {
        if (variants.Count == 0)
        {
            return new PassKeywordAnalysis(Array.Empty<StageKeywordAnalysis>(), Array.Empty<string>(), Array.Empty<string>());
        }

        var presentStages = StageOrder
            .Where(st => variants.Any(v => v.Stage == st))
            .ToList();

        var stageAnalyses = new List<StageKeywordAnalysis>(presentStages.Count);
        foreach (ShaderStage stage in presentStages)
        {
            var stageVariants = variants.Where(v => v.Stage == stage).Select(v => v.Keywords);
            stageAnalyses.Add(AnalyzeStage(stage, stageVariants));
        }

        // Stage-specific multi_compile_vertex / multi_compile_fragment were introduced in Unity 2019.1.
        bool supportsStageSpecificPragmas = unityVersion.IsValid && unityVersion.IsAtLeast(2019, 1);

        // Emit pragmas cleanly if we have clean Cartesian product groups.
        // Deduplicate groups shared across stages (e.g. Vertex & Fragment).
        var stageMap = stageAnalyses.ToDictionary(a => a.Stage);
        var vertexOnlyNonEmpty = stageMap.TryGetValue(ShaderStage.Vertex, out var vsA) && vsA.IsExactProduct ? vsA.Groups : Array.Empty<KeywordGroup>();
        var fragOnlyNonEmpty = stageMap.TryGetValue(ShaderStage.Fragment, out var fsA) && fsA.IsExactProduct ? fsA.Groups : Array.Empty<KeywordGroup>();
        bool hasBothVsAndFs = stageMap.ContainsKey(ShaderStage.Vertex) && stageMap.ContainsKey(ShaderStage.Fragment);

        var emittedPragmas = new List<string>();
        var emittedKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (StageKeywordAnalysis sa in stageAnalyses)
        {
            if (!sa.IsExactProduct)
            {
                continue;
            }

            foreach (KeywordGroup grp in sa.Groups)
            {
                bool stageScoped = false;
                if (hasBothVsAndFs && (sa.Stage == ShaderStage.Vertex || sa.Stage == ShaderStage.Fragment))
                {
                    bool inVs = vertexOnlyNonEmpty.Any(g => g.CanonicalId == grp.CanonicalId);
                    bool inFs = fragOnlyNonEmpty.Any(g => g.CanonicalId == grp.CanonicalId);
                    stageScoped = inVs ^ inFs;
                }

                string scopeKey = stageScoped ? $"{sa.Stage}:{grp.CanonicalId}" : $"Shared:{grp.CanonicalId}";
                if (!emittedKeys.Add(scopeKey))
                {
                    continue;
                }

                emittedPragmas.Add(FormatPragmaLine(grp, sa.Stage, stageScoped, supportsStageSpecificPragmas));
            }
        }

        var warningLines = new List<string>();
        foreach (StageKeywordAnalysis sa in stageAnalyses)
        {
            if (sa.IsExactProduct)
            {
                continue;
            }

            warningLines.Add($"// WARNING: Keyword sets ({sa.Stage}) do not form an exact Cartesian product; listing {sa.ExplicitVariantSets.Count} variant(s) explicitly:");
            const int maxExplicit = 64;
            int showCount = Math.Min(maxExplicit, sa.ExplicitVariantSets.Count);
            for (int i = 0; i < showCount; i++)
            {
                warningLines.Add($"//   {sa.ExplicitVariantSets[i]}");
            }
            if (sa.ExplicitVariantSets.Count > maxExplicit)
            {
                warningLines.Add($"//   ... (+{sa.ExplicitVariantSets.Count - maxExplicit} more explicit variants)");
            }
        }

        return new PassKeywordAnalysis(stageAnalyses, emittedPragmas, warningLines);
    }

    private static string? MatchKnownBuiltinPragma(List<string> sortedKeywords, bool hasNone)
    {
        if (!hasNone)
        {
            return null;
        }

        if (sortedKeywords.Count == 3 &&
            sortedKeywords[0] == "FOG_EXP" &&
            sortedKeywords[1] == "FOG_EXP2" &&
            sortedKeywords[2] == "FOG_LINEAR")
        {
            return "multi_compile_fog";
        }

        if ((sortedKeywords.Count == 1 && sortedKeywords[0] == "INSTANCING_ON") ||
            (sortedKeywords.Count == 2 && sortedKeywords[0] == "INSTANCING_ON" && sortedKeywords[1] == "PROCEDURAL_INSTANCING_ON"))
        {
            return "multi_compile_instancing";
        }

        return null;
    }

    private static string FormatPragmaLine(
        KeywordGroup group,
        ShaderStage stage,
        bool stageScoped,
        bool supportsStageSpecificPragmas)
    {
        if (group.KnownBuiltinPragma is not null)
        {
            return stageScoped
                ? $"#pragma {group.KnownBuiltinPragma} // {stage}-only"
                : $"#pragma {group.KnownBuiltinPragma}";
        }

        string directive = "multi_compile";
        string suffix = string.Empty;
        if (stageScoped)
        {
            if (supportsStageSpecificPragmas && stage == ShaderStage.Vertex)
            {
                directive = "multi_compile_vertex";
            }
            else if (supportsStageSpecificPragmas && stage == ShaderStage.Fragment)
            {
                directive = "multi_compile_fragment";
            }
            else
            {
                suffix = $" // {stage}-only";
            }
        }

        string tokens = group.HasNone
            ? "_ " + string.Join(" ", group.Keywords)
            : string.Join(" ", group.Keywords);

        return $"#pragma {directive} {tokens}{suffix}";
    }
}
