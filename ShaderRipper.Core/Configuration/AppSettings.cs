using System.Text.Json;

namespace ShaderRipper.Core.Configuration;

/// <summary>
/// User-configurable paths for external shader conversion tools and export state.
/// </summary>
public sealed class AppSettings
{
    public static string DefaultSpirvCrossPath => ToolLocator.GetDefaultRelativeToolPath(ToolLocator.SpirvCross);
    public static string DefaultGlslangValidatorPath => ToolLocator.GetDefaultRelativeToolPath(ToolLocator.GlslangValidator);
    public static string DefaultSpirvValPath => ToolLocator.GetDefaultRelativeToolPath(ToolLocator.SpirvVal);
    public static string DefaultDxbcCompilerPath => ToolLocator.GetDefaultRelativeToolPath(ToolLocator.DxbcCompiler);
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
    /// Returns the OS-appropriate local data root directory:
    /// Windows: %LOCALAPPDATA%\ShaderRipper
    /// Linux:   $XDG_DATA_HOME/ShaderRipper (defaults to ~/.local/share/ShaderRipper)
    /// macOS:   ~/Library/Application Support/ShaderRipper
    /// Falls back to a temp subdirectory if the OS reports an empty LocalApplicationData path.
    /// </summary>
    public static string GetLocalDataRoot()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            return Path.Combine(Path.GetTempPath(), "ShaderRipper");
        }
        return Path.Combine(localAppData, "ShaderRipper");
    }

    /// <summary>
    /// Returns the OS-appropriate roaming/config root directory:
    /// Windows: %APPDATA%\ShaderRipper
    /// Linux:   $XDG_CONFIG_HOME/ShaderRipper (defaults to ~/.config/ShaderRipper)
    /// macOS:   ~/Library/Application Support/ShaderRipper
    /// Falls back to <see cref="GetLocalDataRoot"/> if empty.
    /// </summary>
    public static string GetConfigRoot()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
        {
            return GetLocalDataRoot();
        }
        return Path.Combine(appData, "ShaderRipper");
    }

    /// <summary>
    /// Returns the OS-appropriate default conversion cache directory.
    /// </summary>
    public static string GetDefaultCacheDirectory() =>
        Path.Combine(GetLocalDataRoot(), "cache");

    /// <summary>
    /// Returns the OS-appropriate default log directory.
    /// </summary>
    public static string GetDefaultLogDirectory() =>
        Path.Combine(GetLocalDataRoot(), "logs");

    /// <summary>
    /// Returns the OS-appropriate settings file path.
    /// </summary>
    public static string GetSettingsFilePath() =>
        Path.Combine(GetConfigRoot(), "settings.json");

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

        if (!OperatingSystem.IsWindows())
        {
            return string.Empty;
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
