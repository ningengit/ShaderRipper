using System.Runtime.InteropServices;
using ShaderRipper.Core.Logging;

namespace ShaderRipper.Core.Configuration;

public sealed record ToolLocationResult(
    bool Found,
    string ResolvedPath,
    string Source,
    string Rid,
    bool NativeToolsSupported,
    IReadOnlyList<string> SearchedLocations,
    string? MissingReason);

/// <summary>
/// Cross-platform locator for external shader tools (<c>dxbc_compiler</c>, <c>spirv-cross</c>,
/// <c>glslangValidator</c>, <c>spirv-val</c>).
/// Search order:
/// 1. <c>tools/&lt;rid&gt;/&lt;name&gt;</c>
/// 2. <c>tools/&lt;name&gt;</c>
/// 3. Configured Settings path
/// 4. <c>PATH</c>
/// </summary>
public static class ToolLocator
{
    public const string DxbcCompiler = "dxbc_compiler";
    public const string SpirvCross = "spirv-cross";
    public const string GlslangValidator = "glslangValidator";
    public const string SpirvVal = "spirv-val";

    public static readonly IReadOnlyList<string> AllToolBaseNames =
    [
        DxbcCompiler,
        SpirvCross,
        GlslangValidator,
        SpirvVal
    ];

    public static readonly IReadOnlySet<string> SupportedNativeToolRids = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "win-x64",
        "linux-x64",
        "osx-arm64",
        "osx-x64"
    };

    public static string GetCurrentRid(OSPlatform? osOverride = null, Architecture? archOverride = null)
    {
        Architecture arch = archOverride ?? RuntimeInformation.OSArchitecture;
        string archPart = arch switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            Architecture.Arm => "arm",
            _ => arch.ToString().ToLowerInvariant()
        };

        string osPart;
        if (osOverride.HasValue)
        {
            OSPlatform os = osOverride.Value;
            osPart = os == OSPlatform.Windows ? "win"
                : os == OSPlatform.OSX ? "osx"
                : os == OSPlatform.Linux ? "linux"
                : os.ToString().ToLowerInvariant();
        }
        else if (OperatingSystem.IsWindows())
        {
            osPart = "win";
        }
        else if (OperatingSystem.IsMacOS())
        {
            osPart = "osx";
        }
        else if (OperatingSystem.IsLinux())
        {
            osPart = "linux";
        }
        else
        {
            osPart = "unknown";
        }

        return $"{osPart}-{archPart}";
    }

    public static bool IsNativeToolRidSupported(string? rid) =>
        !string.IsNullOrWhiteSpace(rid) && SupportedNativeToolRids.Contains(rid);

    public static string GetExecutableName(string toolBaseName, bool? isWindowsOverride = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolBaseName);
        bool isWindows = isWindowsOverride ?? OperatingSystem.IsWindows();
        string trimmed = toolBaseName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? toolBaseName[..^4]
            : toolBaseName;
        return isWindows ? trimmed + ".exe" : trimmed;
    }

    public static string GetDefaultRelativeToolPath(string toolBaseName, bool? isWindowsOverride = null) =>
        $"tools/{GetExecutableName(toolBaseName, isWindowsOverride)}";

    public static string GetDefaultRidRelativeToolPath(string toolBaseName, string? ridOverride = null, bool? isWindowsOverride = null)
    {
        string rid = string.IsNullOrWhiteSpace(ridOverride) ? GetCurrentRid() : ridOverride;
        bool isWindows = isWindowsOverride ?? rid.StartsWith("win-", StringComparison.OrdinalIgnoreCase);
        return $"tools/{rid}/{GetExecutableName(toolBaseName, isWindows)}";
    }

    public static ToolLocationResult Locate(
        string toolBaseName,
        string? settingsPath,
        string? baseDirectory = null,
        string? currentDirectory = null,
        string? pathEnvironment = null,
        string? ridOverride = null,
        bool? isWindowsOverride = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolBaseName);

        string rid = string.IsNullOrWhiteSpace(ridOverride) ? GetCurrentRid() : ridOverride;
        bool isWindows = isWindowsOverride ?? (string.IsNullOrWhiteSpace(ridOverride)
            ? OperatingSystem.IsWindows()
            : rid.StartsWith("win-", StringComparison.OrdinalIgnoreCase));
        bool nativeSupported = IsNativeToolRidSupported(rid);
        string exeName = GetExecutableName(toolBaseName, isWindows);

        string baseDir = baseDirectory ?? AppContext.BaseDirectory;
        string cwd = currentDirectory ?? Directory.GetCurrentDirectory();
        var searched = new List<string>();

        // 1. tools/<rid>/<name>
        if (nativeSupported)
        {
            foreach (string root in UniqueRoots(baseDir, cwd))
            {
                string candidate = Path.GetFullPath(Path.Combine(root, "tools", rid, exeName));
                searched.Add(candidate);
                if (File.Exists(candidate))
                {
                    return new ToolLocationResult(true, candidate, $"tools/{rid}", rid, nativeSupported, searched, null);
                }
            }
        }

        // 2. tools/<name>
        foreach (string root in UniqueRoots(baseDir, cwd))
        {
            string candidate = Path.GetFullPath(Path.Combine(root, "tools", exeName));
            searched.Add(candidate);
            if (File.Exists(candidate))
            {
                return new ToolLocationResult(true, candidate, "tools", rid, nativeSupported, searched, null);
            }
        }

        // 3. Settings path (explicitly configured)
        if (!string.IsNullOrWhiteSpace(settingsPath))
        {
            string trimmed = settingsPath.Trim();
            if (Path.IsPathRooted(trimmed))
            {
                string candidate = Path.GetFullPath(trimmed);
                searched.Add(candidate);
                if (File.Exists(candidate))
                {
                    return new ToolLocationResult(true, candidate, "Settings", rid, nativeSupported, searched, null);
                }
            }
            else
            {
                foreach (string root in UniqueRoots(baseDir, cwd))
                {
                    string candidate = Path.GetFullPath(Path.Combine(root, trimmed));
                    searched.Add(candidate);
                    if (File.Exists(candidate))
                    {
                        return new ToolLocationResult(true, candidate, "Settings", rid, nativeSupported, searched, null);
                    }
                }
            }
        }

        // 4. PATH
        string? rawPath = pathEnvironment ?? Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(rawPath))
        {
            char sep = isWindowsOverride.HasValue
                ? (isWindowsOverride.Value ? ';' : ':')
                : Path.PathSeparator;
            foreach (string entry in rawPath.Split(sep, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    string candidate = Path.GetFullPath(Path.Combine(entry, exeName));
                    searched.Add(candidate);
                    if (File.Exists(candidate))
                    {
                        return new ToolLocationResult(true, candidate, "PATH", rid, nativeSupported, searched, null);
                    }
                }
                catch
                {
                    // Skip malformed PATH entries safely.
                }
            }
        }

        string reason = nativeSupported
            ? $"{exeName} not found for {rid} (checked tools/{rid}, tools, Settings, PATH)."
            : $"No native tools available for {rid} ({exeName} not found in tools, Settings, or PATH).";

        return new ToolLocationResult(false, string.Empty, "Missing", rid, nativeSupported, searched, reason);
    }

    /// <summary>
    /// On Linux/macOS, sets the executable permission bits on bundled tools found under
    /// <c>tools/&lt;rid&gt;/</c> or <c>tools/</c> as a safety net when zip extraction strips mode bits.
    /// No-op on Windows.
    /// </summary>
    public static int EnsureBundledToolsExecutable(ShaderRipperLogger? logger = null, string? baseDirectory = null)
    {
        if (OperatingSystem.IsWindows())
        {
            return 0;
        }

        string baseDir = baseDirectory ?? AppContext.BaseDirectory;
        string rid = GetCurrentRid();
        int updated = 0;

        foreach (string tool in AllToolBaseNames)
        {
            string exeName = GetExecutableName(tool, isWindowsOverride: false);
            foreach (string dir in new[] { Path.Combine(baseDir, "tools", rid), Path.Combine(baseDir, "tools") })
            {
                string path = Path.Combine(dir, exeName);
                if (!File.Exists(path))
                {
                    continue;
                }

                try
                {
                    UnixFileMode current = File.GetUnixFileMode(path);
                    const UnixFileMode execMask = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
                    if ((current & UnixFileMode.UserExecute) == 0)
                    {
                        UnixFileMode target = current | execMask;
                        File.SetUnixFileMode(path, target);
                        updated++;
                        logger?.Info("Tools", $"Set executable bit on bundled tool '{path}' ({current} -> {target}).");
                    }
                }
                catch (Exception ex)
                {
                    logger?.Warning("Tools", $"Could not set executable bit on '{path}': {ex.Message}");
                }
            }
        }

        return updated;
    }

    private static IEnumerable<string> UniqueRoots(string baseDir, string cwd)
    {
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(baseDir))
        {
            string norm = Path.GetFullPath(baseDir);
            if (seen.Add(norm)) yield return norm;
        }
        if (!string.IsNullOrWhiteSpace(cwd))
        {
            string norm = Path.GetFullPath(cwd);
            if (seen.Add(norm)) yield return norm;
        }
    }
}
