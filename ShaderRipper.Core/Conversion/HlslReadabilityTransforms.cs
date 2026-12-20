using System.Text.RegularExpressions;

namespace ShaderRipper.Core.Conversion;

/// <summary>
/// Controls post-conversion HLSL readability transforms.
/// </summary>
public enum ReadabilityMode
{
    Off,
    Conservative,
    Readable
}

/// <summary>
/// Readability metrics and conservative transforms for SPIRV-Cross HLSL output.
/// </summary>
public static partial class HlslReadabilityTransforms
{
    public const int DefaultMaxExpressionDepth = 4;

    public sealed record ReadabilityMetrics(
        int LineCount,
        int TempCount,
        int MaxExprNestingDepth);

    private static readonly HashSet<string> UnsafeExprTokens = new(StringComparer.Ordinal)
    {
        "Sample", "SampleLevel", "SampleBias", "SampleGrad", "SampleCmp", "SampleCmpLevelZero",
        "Load", "Gather", "GatherRed", "GatherGreen", "GatherBlue", "GatherAlpha",
        "ddx", "ddy", "ddx_coarse", "ddy_coarse", "ddx_fine", "ddy_fine", "fwidth",
        "InterlockedAdd", "InterlockedAnd", "InterlockedOr", "InterlockedXor",
        "InterlockedMin", "InterlockedMax", "InterlockedExchange", "InterlockedCompareExchange",
        "InterlockedCompareStore", "discard", "AllMemoryBarrier", "DeviceMemoryBarrier",
        "GroupMemoryBarrier", "Append", "Consume"
    };

    private static readonly HashSet<string> SafeKeywordsAndIntrinsics = new(StringComparer.Ordinal)
    {
        "float", "float2", "float3", "float4", "float2x2", "float3x3", "float4x4",
        "int", "int2", "int3", "int4", "uint", "uint2", "uint3", "uint4",
        "bool", "bool2", "bool3", "bool4", "half", "half2", "half3", "half4",
        "asfloat", "asint", "asuint", "abs", "acos", "asin", "atan", "atan2", "ceil",
        "clamp", "cos", "cross", "degrees", "determinant", "distance", "dot", "exp", "exp2",
        "floor", "fmod", "frac", "inverse", "isinf", "isnan", "ldexp", "length", "lerp",
        "log", "log10", "log2", "mad", "max", "min", "mul", "normalize", "pow", "radians",
        "rcp", "reflect", "refract", "round", "rsqrt", "saturate", "sign", "sin", "sincos",
        "smoothstep", "sqrt", "step", "tan", "tanh", "transpose", "trunc", "true", "false"
    };

    public static (string Hlsl, string? Note) Apply(
        string hlsl,
        ReadabilityMode mode,
        int maxExpressionDepth = DefaultMaxExpressionDepth)
    {
        if (string.IsNullOrEmpty(hlsl) || mode == ReadabilityMode.Off)
        {
            return (hlsl, null);
        }

        if (mode == ReadabilityMode.Conservative)
        {
            return (
                StripPrecise(hlsl),
                "Readability: Conservative (stripped 'precise'; may allow FMA and tiny ULP differences)");
        }

        int cappedDepth = Math.Max(1, maxExpressionDepth);
        string stripped = StripPrecise(hlsl);
        string inlined = InlineSingleUseTemps(stripped, cappedDepth);
        return (
            inlined,
            $"Readability: Readable (stripped 'precise' + single-use temp inlining, max depth {cappedDepth})");
    }

    public static ReadabilityMetrics Measure(string hlsl)
    {
        if (string.IsNullOrEmpty(hlsl))
        {
            return new ReadabilityMetrics(0, 0, 0);
        }

        string[] lines = hlsl.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var temps = new HashSet<string>(StringComparer.Ordinal);
        int maxDepth = 0;

        foreach (string line in lines)
        {
            foreach (Match tm in TempIdentRegex().Matches(line))
            {
                temps.Add(tm.Value);
            }

            string trimmed = line.Trim();
            if (trimmed.StartsWith("cbuffer ", StringComparison.Ordinal) ||
                trimmed.StartsWith("struct ", StringComparison.Ordinal) ||
                trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            int depth = ComputeLineParenDepth(line);
            if (depth > maxDepth)
            {
                maxDepth = depth;
            }
        }

        return new ReadabilityMetrics(lines.Length, temps.Count, maxDepth);
    }

    public static int ComputeLineParenDepth(string line)
    {
        int depth = 0;
        int maxDepth = 0;
        foreach (char ch in line)
        {
            if (ch == '(')
            {
                depth++;
                if (depth > maxDepth)
                {
                    maxDepth = depth;
                }
            }
            else if (ch == ')' && depth > 0)
            {
                depth--;
            }
        }
        return maxDepth;
    }

    /// <summary>
    /// Strips the HLSL <c>precise</c> qualifier. Note: this allows the compiler to fuse
    /// multiply-add instructions and may cause tiny last-bit (ULP) numeric differences.
    /// </summary>
    public static string StripPrecise(string hlsl)
    {
        if (string.IsNullOrEmpty(hlsl))
        {
            return hlsl;
        }

        return PreciseQualifierRegex().Replace(hlsl, string.Empty);
    }

    /// <summary>
    /// Conservatively inlines single-use temporary declarations (<c>type _NN = expr;</c>)
    /// only when provably safe: no side effects/samples/derivatives, no intervening write
    /// to any read variable, no control-flow boundary between declaration and use, and
    /// resulting line parenthesis nesting depth &lt;= <paramref name="maxExpressionDepth"/>
    /// (when positive).
    /// </summary>
    public static string InlineSingleUseTemps(string hlsl, int maxExpressionDepth = DefaultMaxExpressionDepth)
    {
        if (string.IsNullOrEmpty(hlsl))
        {
            return hlsl;
        }

        string normalized = hlsl.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n').ToList();

        for (int pass = 0; pass < 32; pass++)
        {
            var occCount = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string line in lines)
            {
                foreach (Match m in TempIdentRegex().Matches(line))
                {
                    occCount[m.Value] = occCount.GetValueOrDefault(m.Value) + 1;
                }
            }

            bool changed = false;
            var removed = new HashSet<int>();

            for (int i = 0; i < lines.Count; i++)
            {
                if (removed.Contains(i)) continue;

                Match decl = TempDeclRegex().Match(lines[i]);
                if (!decl.Success) continue;

                string name = decl.Groups["name"].Value;
                string expr = decl.Groups["expr"].Value.Trim();

                if (occCount.GetValueOrDefault(name) != 2) continue;
                if (ContainsUnsafeToken(expr)) continue;

                var readVars = ExtractReadVariables(expr);

                int useLine = -1;
                bool blocked = false;
                for (int j = i + 1; j < lines.Count; j++)
                {
                    if (removed.Contains(j)) continue;
                    string candidate = lines[j];
                    string trimmed = candidate.Trim();

                    if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (ContainsControlFlowBoundary(trimmed))
                    {
                        blocked = true;
                        break;
                    }

                    bool usesTemp = Regex.IsMatch(candidate, $@"\b{Regex.Escape(name)}\b");
                    if (usesTemp)
                    {
                        if (IsAssignedOnLine(candidate, name))
                        {
                            blocked = true;
                            break;
                        }

                        useLine = j;
                        break;
                    }

                    foreach (string rv in readVars)
                    {
                        if (IsAssignedOnLine(candidate, rv))
                        {
                            blocked = true;
                            break;
                        }
                    }

                    if (blocked) break;
                }

                if (blocked || useLine < 0) continue;

                string targetLine = lines[useLine];
                if (Regex.Matches(targetLine, $@"\b{Regex.Escape(name)}\b").Count != 1) continue;

                string replacement = NeedsParens(expr) ? $"({expr})" : expr;
                string candidateLine = Regex.Replace(targetLine, $@"\b{Regex.Escape(name)}\b", replacement.Replace("$", "$$"));

                if (maxExpressionDepth > 0 && ComputeLineParenDepth(candidateLine) > maxExpressionDepth)
                {
                    continue;
                }

                lines[useLine] = candidateLine;
                removed.Add(i);
                changed = true;
                occCount[name] = 0;
            }

            if (!changed) break;

            lines = lines.Where((_, idx) => !removed.Contains(idx)).ToList();
        }

        return string.Join("\n", lines);
    }

    private static bool ContainsUnsafeToken(string expr)
    {
        if (expr.Contains(".Sample", StringComparison.Ordinal) ||
            expr.Contains(".Load(", StringComparison.Ordinal) ||
            expr.Contains(".Gather", StringComparison.Ordinal) ||
            expr.Contains(".Store", StringComparison.Ordinal) ||
            expr.Contains(".Append(", StringComparison.Ordinal) ||
            expr.Contains(".Consume(", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (Match m in IdentRegex().Matches(expr))
        {
            if (UnsafeExprTokens.Contains(m.Value))
            {
                return true;
            }
        }

        return false;
    }

    private static HashSet<string> ExtractReadVariables(string expr)
    {
        var vars = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in IdentRegex().Matches(expr))
        {
            string id = m.Value;
            if (SafeKeywordsAndIntrinsics.Contains(id)) continue;
            if (m.Index > 0 && expr[m.Index - 1] == '.') continue;
            vars.Add(id);
        }
        return vars;
    }

    private static bool ContainsControlFlowBoundary(string trimmed)
    {
        if (trimmed.Contains('{') || trimmed.Contains('}')) return true;
        return ControlFlowRegex().IsMatch(trimmed);
    }

    private static bool IsAssignedOnLine(string line, string varName)
    {
        string pattern = $@"\b{Regex.Escape(varName)}(?:\.[xyzwrgba]+|\[[^\]]*\])?\s*(?:[+\-*/%&|^]|<<|>>)?=(?!=)";
        return Regex.IsMatch(line, pattern);
    }

    private static bool NeedsParens(string expr) => !SimpleAtomRegex().IsMatch(expr);

    [GeneratedRegex(@"\b_\d+\b", RegexOptions.Compiled)]
    private static partial Regex TempIdentRegex();

    [GeneratedRegex(@"\bprecise\s+", RegexOptions.Compiled)]
    private static partial Regex PreciseQualifierRegex();

    [GeneratedRegex(@"^\s*(?:precise\s+)?(?:float[234]?|float[234]x[234]|int[234]?|uint[234]?|bool[234]?|half[234]?)\s+(?<name>_\d+)\s*=\s*(?<expr>[^;]+);\s*$", RegexOptions.Compiled)]
    private static partial Regex TempDeclRegex();

    [GeneratedRegex(@"\b[A-Za-z_][A-Za-z0-9_]*\b", RegexOptions.Compiled)]
    private static partial Regex IdentRegex();

    [GeneratedRegex(@"^(?:if|else|for|while|do|switch|case|default|return|break|continue|discard|\[)\b", RegexOptions.Compiled)]
    private static partial Regex ControlFlowRegex();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.]*$|^\d+(?:\.\d+)?[fFuU]?$", RegexOptions.Compiled)]
    private static partial Regex SimpleAtomRegex();
}
