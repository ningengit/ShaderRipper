namespace ShaderRipper.Core.Export;

/// <summary>
/// Converts Unity shader paths (e.g. "Custom/MyShader") into safe relative filesystem paths.
/// </summary>
public static class ShaderPathSanitizer
{
    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly HashSet<char> ExtraInvalidChars = new()
    {
        '<', '>', ':', '"', '|', '?', '*'
    };

    /// <summary>
    /// Converts a Unity shader name into a sanitized relative path ending with <c>.shader</c>.
    /// </summary>
    public static string ToSafeRelativeShaderPath(string shaderName)
    {
        if (string.IsNullOrWhiteSpace(shaderName))
        {
            return "UnnamedShader.shader";
        }

        string[] rawSegments = shaderName.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        var cleanSegments = new List<string>(rawSegments.Length);

        foreach (string raw in rawSegments)
        {
            string trimmed = raw.Trim();
            if (trimmed is "" or "." or "..")
            {
                continue;
            }

            string sanitized = SanitizeSegment(trimmed);
            if (!string.IsNullOrEmpty(sanitized))
            {
                cleanSegments.Add(sanitized);
            }
        }

        if (cleanSegments.Count == 0)
        {
            return "UnnamedShader.shader";
        }

        int lastIdx = cleanSegments.Count - 1;
        if (!cleanSegments[lastIdx].EndsWith(".shader", StringComparison.OrdinalIgnoreCase))
        {
            cleanSegments[lastIdx] += ".shader";
        }

        return Path.Combine(cleanSegments.ToArray());
    }

    private static string SanitizeSegment(string segment)
    {
        char[] invalidChars = Path.GetInvalidFileNameChars();
        var buffer = new char[segment.Length];

        for (int i = 0; i < segment.Length; i++)
        {
            char c = segment[i];
            bool invalid = char.IsControl(c) || ExtraInvalidChars.Contains(c) || Array.IndexOf(invalidChars, c) >= 0;
            buffer[i] = invalid ? '_' : c;
        }

        string result = new string(buffer).Trim().TrimEnd('.');
        if (string.IsNullOrEmpty(result))
        {
            return "_";
        }

        string stem = result.EndsWith(".shader", StringComparison.OrdinalIgnoreCase)
            ? result[..^".shader".Length]
            : result;

        if (WindowsReservedNames.Contains(stem))
        {
            result = "_" + result;
        }

        return result;
    }
}
