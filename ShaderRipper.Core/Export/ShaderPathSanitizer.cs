namespace ShaderRipper.Core.Export;

/// <summary>
/// Converts Unity shader paths (e.g. "Custom/MyShader") into safe relative filesystem paths.
/// Enforces Windows-invalid-character rules and reserved device names on every OS so an
/// export produced on Linux or macOS never clashes or fails on Windows.
/// </summary>
public static class ShaderPathSanitizer
{
    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly HashSet<char> WindowsInvalidChars = new()
    {
        '<', '>', ':', '"', '/', '\\', '|', '?', '*'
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
        char[] osInvalidChars = Path.GetInvalidFileNameChars();
        var buffer = new char[segment.Length];

        for (int i = 0; i < segment.Length; i++)
        {
            char c = segment[i];
            bool invalid = c < 0x20 || char.IsControl(c) || WindowsInvalidChars.Contains(c) || Array.IndexOf(osInvalidChars, c) >= 0;
            buffer[i] = invalid ? '_' : c;
        }

        string result = new string(buffer).Trim().TrimEnd('.', ' ');
        if (string.IsNullOrEmpty(result))
        {
            return "_";
        }

        // Windows reserves device names regardless of extensions (e.g. CON, CON.txt, COM1.shader, LPT9.foo.bar).
        int firstDot = result.IndexOf('.');
        string deviceStem = firstDot >= 0 ? result[..firstDot] : result;
        if (WindowsReservedNames.Contains(deviceStem.TrimEnd(' ')))
        {
            result = "_" + result;
        }

        return result;
    }
}
