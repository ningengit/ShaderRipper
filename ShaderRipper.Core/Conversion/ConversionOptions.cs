using System.Security.Cryptography;
using System.Text;
using ShaderRipper.Core.Configuration;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Conversion;

/// <summary>
/// Immutable configuration snapshot driving backend converters, caching, and parallel conversion.
/// </summary>
public sealed record ConversionOptions
{
    public static string DefaultDxbcCompilerPath => ToolLocator.GetDefaultRelativeToolPath(ToolLocator.DxbcCompiler);

    public static readonly IReadOnlyList<GraphicsBackend> DefaultBackendPriorityOrder =
    [
        GraphicsBackend.Dxbc,
        GraphicsBackend.Spirv,
        GraphicsBackend.Glsl,
        GraphicsBackend.Gles,
        GraphicsBackend.Metal
    ];

    public string DxbcCompilerPath { get; init; } = AppSettings.ResolvePath(DefaultDxbcCompilerPath);
    public string SpirvCrossPath { get; init; } = AppSettings.ResolvePath(AppSettings.DefaultSpirvCrossPath);
    public string GlslangValidatorPath { get; init; } = AppSettings.ResolvePath(AppSettings.DefaultGlslangValidatorPath);
    public string SpirvValPath { get; init; } = AppSettings.ResolvePath(AppSettings.DefaultSpirvValPath);
    public bool ValidateSpirv { get; init; }
    public bool EnableCache { get; init; } = true;
    public string CacheDirectory { get; init; } = GetDefaultCacheDirectory();
    public int MaxParallelism { get; init; }
    public IReadOnlyList<GraphicsBackend> BackendPriorityOrder { get; init; } = DefaultBackendPriorityOrder;
    public TimeSpan ProcessTimeout { get; init; } = ExternalProcessRunner.DefaultTimeout;
    public ReadabilityMode ReadabilityMode { get; init; } = ReadabilityMode.Conservative;
    public int MaxExpressionDepth { get; init; } = HlslReadabilityTransforms.DefaultMaxExpressionDepth;

    public int EffectiveMaxParallelism =>
        MaxParallelism > 0 ? MaxParallelism : Math.Max(1, Environment.ProcessorCount - 1);

    public static string GetDefaultCacheDirectory() => AppSettings.GetDefaultCacheDirectory();

    public string ComputeOptionsHash()
    {
        string canonical = $"validateSpirv={ValidateSpirv};spirvCrossModel=50;readability={ReadabilityMode};maxDepth={MaxExpressionDepth}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    public static ConversionOptions FromAppSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var priority = ParseBackendPriorityOrder(settings.BackendPriorityOrder);
        string cacheDir = string.IsNullOrWhiteSpace(settings.CacheDirectory)
            ? GetDefaultCacheDirectory()
            : settings.CacheDirectory.Trim();

        return new ConversionOptions
        {
            DxbcCompilerPath = ToolLocator.Locate(ToolLocator.DxbcCompiler, settings.DxbcCompilerPath).ResolvedPath,
            SpirvCrossPath = ToolLocator.Locate(ToolLocator.SpirvCross, settings.SpirvCrossPath).ResolvedPath,
            GlslangValidatorPath = ToolLocator.Locate(ToolLocator.GlslangValidator, settings.GlslangValidatorPath).ResolvedPath,
            SpirvValPath = ToolLocator.Locate(ToolLocator.SpirvVal, settings.SpirvValPath).ResolvedPath,
            ValidateSpirv = settings.ValidateSpirv,
            EnableCache = settings.EnableConversionCache,
            CacheDirectory = cacheDir,
            MaxParallelism = settings.MaxParallelism,
            BackendPriorityOrder = priority,
            ProcessTimeout = ExternalProcessRunner.DefaultTimeout,
            ReadabilityMode = Enum.TryParse(settings.ReadabilityMode, ignoreCase: true, out ReadabilityMode rm)
                ? rm
                : ReadabilityMode.Conservative,
            MaxExpressionDepth = settings.MaxExpressionDepth > 0
                ? settings.MaxExpressionDepth
                : HlslReadabilityTransforms.DefaultMaxExpressionDepth
        };
    }

    public static IReadOnlyList<GraphicsBackend> ParseBackendPriorityOrder(IEnumerable<string>? names)
    {
        var list = new List<GraphicsBackend>();
        if (names is not null)
        {
            foreach (string raw in names)
            {
                if (Enum.TryParse(raw.Trim(), ignoreCase: true, out GraphicsBackend backend) &&
                    backend is GraphicsBackend.Dxbc or GraphicsBackend.Spirv or GraphicsBackend.Glsl or GraphicsBackend.Gles or GraphicsBackend.Metal &&
                    !list.Contains(backend))
                {
                    list.Add(backend);
                }
            }
        }

        foreach (GraphicsBackend def in DefaultBackendPriorityOrder)
        {
            if (!list.Contains(def))
            {
                list.Add(def);
            }
        }

        return list;
    }
}
