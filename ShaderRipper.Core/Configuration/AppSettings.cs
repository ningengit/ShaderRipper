using System.Text.Json;

namespace ShaderRipper.Core.Configuration;

/// <summary>
/// User-configurable paths for external shader conversion tools and export state.
/// </summary>
public sealed class AppSettings
{
    public const string DefaultSpirvCrossPath = "tools/spirv-cross.exe";
    public const string DefaultGlslangValidatorPath = "tools/glslangValidator.exe";
    public const string DefaultSpirvValPath = "tools/spirv-val.exe";
    public const string DefaultDxbcCompilerPath = "tools/dxbc_compiler.exe";
    public const string DefaultClassDataTpkPath = "tools/classdata.tpk";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public string DxbcCompilerPath { get; set; } = DefaultDxbcCompilerPath;
    public string SpirvCrossPath { get; set; } = DefaultSpirvCrossPath;
    public string GlslangValidatorPath { get; set; } = DefaultGlslangValidatorPath;
    public string SpirvValPath { get; set; } = DefaultSpirvValPath;
    public bool ValidateSpirv { get; set; }
    public bool EnableConversionCache { get; set; } = true;
    public string CacheDirectory { get; set; } = GetDefaultCacheDirectory();
    public int MaxParallelism { get; set; }
    public List<string> BackendPriorityOrder { get; set; } = ["Dxbc", "Spirv", "Glsl", "Gles", "Metal"];
    public string FxcPath { get; set; } = string.Empty;
    public string ClassDataTpkPath { get; set; } = DefaultClassDataTpkPath;
    public string ReadabilityMode { get; set; } = nameof(Conversion.ReadabilityMode.Conservative);
    public int MaxExpressionDepth { get; set; } = Conversion.HlslReadabilityTransforms.DefaultMaxExpressionDepth;
    public bool EnableMacroRefolding { get; set; }
    public string? LastExportDirectory { get; set; }

    /// <summary>
    /// Returns the OS-appropriate default conversion cache directory inside %LOCALAPPDATA%\ShaderRipper\cache.
    /// </summary>
    public static string GetDefaultCacheDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "ShaderRipper", "cache");
    }

    /// <summary>
    /// Returns the OS-appropriate settings file path inside %APPDATA%\ShaderRipper.
    /// </summary>
    public static string GetSettingsFilePath()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "ShaderRipper", "settings.json");
    }

    /// <summary>
    /// Resolves a configured tool path against <see cref="AppContext.BaseDirectory"/> when relative.
    /// </summary>
    public static string ResolvePath(string configuredPath)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            return string.Empty;
        }

        if (Path.IsPathRooted(configuredPath))
        {
            return Path.GetFullPath(configuredPath);
        }

        string baseCandidate = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, configuredPath));
        if (File.Exists(baseCandidate))
        {
            return baseCandidate;
        }

        string cwdCandidate = Path.GetFullPath(configuredPath);
        return File.Exists(cwdCandidate) ? cwdCandidate : baseCandidate;
    }

    /// <summary>
    /// Resolves <c>fxc.exe</c> from a configured path or by scanning Windows SDK 10 installations
    /// under Program Files (x86) for the highest available SDK version.
    /// </summary>
    public static string ResolveFxcPath(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            string resolved = ResolvePath(configuredPath);
            if (!string.IsNullOrEmpty(resolved) && File.Exists(resolved))
            {
                return resolved;
            }
        }

        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (string.IsNullOrWhiteSpace(programFilesX86))
        {
            return string.Empty;
        }

        string kitsBinRoot = Path.Combine(programFilesX86, "Windows Kits", "10", "bin");
        if (!Directory.Exists(kitsBinRoot))
        {
            return string.Empty;
        }

        var versionDirs = Directory.GetDirectories(kitsBinRoot)
            .Select(dir => (Path: dir, Name: Path.GetFileName(dir)))
            .OrderByDescending(x => Version.TryParse(x.Name, out Version? v) ? v : new Version(0, 0, 0, 0))
            .ThenByDescending(x => x.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var (dir, _) in versionDirs)
        {
            string x64 = Path.Combine(dir, "x64", "fxc.exe");
            if (File.Exists(x64))
            {
                return x64;
            }

            string x86 = Path.Combine(dir, "x86", "fxc.exe");
            if (File.Exists(x86))
            {
                return x86;
            }
        }

        string fallbackX64 = Path.Combine(kitsBinRoot, "x64", "fxc.exe");
        if (File.Exists(fallbackX64))
        {
            return fallbackX64;
        }

        string fallbackX86 = Path.Combine(kitsBinRoot, "x86", "fxc.exe");
        return File.Exists(fallbackX86) ? fallbackX86 : string.Empty;
    }

    public static AppSettings Load()
    {
        string path = GetSettingsFilePath();
        if (!File.Exists(path))
        {
            return new AppSettings();
        }

        try
        {
            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        string path = GetSettingsFilePath();
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string json = JsonSerializer.Serialize(this, JsonOptions);
        File.WriteAllText(path, json);
    }
}
