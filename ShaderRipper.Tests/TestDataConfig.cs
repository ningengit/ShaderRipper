using System.Text.Json;

namespace ShaderRipper.Tests;

internal sealed record TestDataConfig(
    string SampleBuildsPath,
    string UnityEditorsPath,
    string SourceProjectsPath,
    string BundlesPath,
    string ClassDataTpkPath,
    IReadOnlyList<string> GamePaths,
    string SpirvValPath = "tools/spirv-val.exe",
    string FxcPath = "")
{
    public static TestDataConfig Empty { get; } = new(
        string.Empty,
        string.Empty,
        string.Empty,
        string.Empty,
        "tools/classdata.tpk",
        Array.Empty<string>(),
        "tools/spirv-val.exe",
        string.Empty);

    public static TestDataConfig Load(string? fileName = null)
    {
        string configPath = Path.Combine(AppContext.BaseDirectory, fileName ?? "testdata.json");
        if (!File.Exists(configPath))
        {
            return Empty;
        }

        string json = File.ReadAllText(configPath);
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        return new TestDataConfig(
            GetOptionalString(root, "sampleBuildsPath"),
            GetOptionalString(root, "unityEditorsPath"),
            GetOptionalString(root, "sourceProjectsPath"),
            GetOptionalString(root, "bundles"),
            GetOptionalString(root, "classDataTpkPath", "tools/classdata.tpk"),
            GetOptionalStringArray(root, "gamePaths"),
            GetOptionalString(root, "spirvValPath", "tools/spirv-val.exe"),
            GetOptionalString(root, "fxcPath"));
    }

    private static string GetOptionalString(JsonElement root, string propertyName, string fallback = "") =>
        root.TryGetProperty(propertyName, out JsonElement prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString() ?? fallback
            : fallback;

    private static IReadOnlyList<string> GetOptionalStringArray(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement prop) || prop.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        var list = new List<string>();
        foreach (JsonElement item in prop.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                string? s = item.GetString();
                if (!string.IsNullOrWhiteSpace(s))
                {
                    list.Add(s);
                }
            }
        }
        return list;
    }
}
