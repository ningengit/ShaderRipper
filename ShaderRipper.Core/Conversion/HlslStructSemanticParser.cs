using System.Globalization;
using System.Text.RegularExpressions;

namespace ShaderRipper.Core.Conversion;

public sealed record HlslStructField(
    string FieldType,
    string FieldName,
    string SemanticName,
    uint SemanticIndex,
    bool IsUnresolved)
{
    public string SemanticKey => $"{SemanticName.ToUpperInvariant()}:{SemanticIndex}";
}

/// <summary>
/// Parses input/output struct fields and their HLSL semantics from SPIRV-Cross or assembled HLSL.
/// Used for ground-truth semantic comparison and unit tests because fxc cannot catch wrong semantic names.
/// </summary>
public static partial class HlslStructSemanticParser
{
    public static IReadOnlyList<HlslStructField> ParseStructFields(string hlsl, string structName)
    {
        if (string.IsNullOrEmpty(hlsl) || string.IsNullOrEmpty(structName))
        {
            return [];
        }

        string pattern = $@"struct\s+{Regex.Escape(structName)}\s*\{{(?<body>[^}}]*)\}}\s*;";
        Match m = Regex.Match(hlsl, pattern, RegexOptions.Singleline | RegexOptions.CultureInvariant);
        if (!m.Success)
        {
            return [];
        }

        var fields = new List<HlslStructField>();
        foreach (string rawLine in m.Groups["body"].Value.Replace("\r\n", "\n").Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            Match fm = FieldLineRegex().Match(line);
            if (!fm.Success)
            {
                continue;
            }

            string semName = fm.Groups["sem"].Value;
            uint semIdx = string.IsNullOrEmpty(fm.Groups["idx"].Value)
                ? 0u
                : uint.Parse(fm.Groups["idx"].Value, CultureInfo.InvariantCulture);
            bool unresolved = line.Contains("semantics unresolved", StringComparison.OrdinalIgnoreCase);

            fields.Add(new HlslStructField(
                fm.Groups["fieldType"].Value,
                fm.Groups["fieldName"].Value,
                semName,
                semIdx,
                unresolved));
        }

        return fields;
    }

    public static IReadOnlyList<HlslStructField> ParseInputFields(string hlsl, bool isVertex) =>
        isVertex
            ? FirstNonEmpty(ParseStructFields(hlsl, "VertexInput"), ParseStructFields(hlsl, "SPIRV_Cross_Input"))
            : FirstNonEmpty(ParseStructFields(hlsl, "FragmentInput"), ParseStructFields(hlsl, "SPIRV_Cross_Input"));

    public static IReadOnlyList<HlslStructField> ParseOutputFields(string hlsl, bool isVertex) =>
        isVertex
            ? FirstNonEmpty(ParseStructFields(hlsl, "VertexOutput"), ParseStructFields(hlsl, "SPIRV_Cross_Output"))
            : FirstNonEmpty(ParseStructFields(hlsl, "FragmentOutput"), ParseStructFields(hlsl, "SPIRV_Cross_Output"));

    private static IReadOnlyList<HlslStructField> FirstNonEmpty(
        IReadOnlyList<HlslStructField> a,
        IReadOnlyList<HlslStructField> b) => a.Count > 0 ? a : b;

    [GeneratedRegex(@"^(?:(?:precise|noperspective|nointerpolation|centroid|sample|linear)\s+)*(?<fieldType>[A-Za-z_][A-Za-z0-9_]*)\s+(?<fieldName>[A-Za-z_][A-Za-z0-9_]*)\s*:\s*(?<sem>[A-Za-z_][A-Za-z0-9_]*?)(?<idx>[0-9]*)\s*;", RegexOptions.Compiled)]
    private static partial Regex FieldLineRegex();
}
