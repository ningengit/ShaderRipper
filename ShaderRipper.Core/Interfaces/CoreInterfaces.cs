using ShaderRipper.Core.Conversion;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Interfaces;

/// <summary>
/// Loads Unity asset bundles, serialized asset files, or directories and extracts parsed shaders.
/// </summary>
public interface IBundleLoader
{
    Task<IReadOnlyList<ParsedShader>> LoadAsync(
        IEnumerable<string> paths,
        IProgress<LoadProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Marker/contract for parsing raw Unity Shader assets into <see cref="ParsedShader"/> models.
/// </summary>
public interface IShaderParser
{
    ParsedShader Parse(ReadOnlySpan<byte> assetData, string unityVersion, string sourceFile, bool hasTypeTree);
}

/// <summary>
/// Converts a compiled GPU program variant into functionally equivalent HLSL.
/// </summary>
public interface IBackendConverter
{
    string ConverterId { get; }
    string ConverterVersion { get; }
    GraphicsBackend Backend { get; }
    bool CanConvert(ShaderProgramVariant variant);
    Task<ConversionResult> ConvertAsync(
        ShaderProgramVariant variant,
        ConversionContext context,
        CancellationToken cancellationToken = default);

    Task<ConversionResult> ConvertAsync(
        ShaderProgramVariant variant,
        CancellationToken cancellationToken = default) =>
        ConvertAsync(variant, ConversionContext.CreateDefault(), cancellationToken);
}

/// <summary>
/// Picks the best available converter and variant for a shader program slot.
/// </summary>
public interface IBackendSelector
{
    IBackendConverter? SelectConverter(
        IEnumerable<ShaderProgramVariant> variants,
        out ShaderProgramVariant? chosenVariant);
}

/// <summary>
/// Cleans up generated HLSL, restores Unity builtins/cbuffers, and prepares pragma directives.
/// </summary>
public interface IHlslPostProcessor
{
    string Process(string hlsl, ShaderStage stage, IReadOnlyList<string> keywords);
}

/// <summary>
/// Assembles a complete ShaderLab .shader source file from a <see cref="ParsedShader"/>.
/// </summary>
public interface IShaderLabWriter
{
    string Write(ParsedShader shader);
}

/// <summary>
/// Writes reconstructed .shader files to disk while preserving sanitized shader subpaths.
/// </summary>
public interface IShaderExporter
{
    Task<ExportSummary> ExportAsync(
        IEnumerable<ParsedShader> shaders,
        string outputDirectory,
        IProgress<LoadProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
