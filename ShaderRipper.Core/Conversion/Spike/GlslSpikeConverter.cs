using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Conversion.Spike;

/// <summary>
/// Compatibility wrapper around the production <see cref="GlslConverter"/>.
/// </summary>
public static class GlslSpikeConverter
{
    public static string RewriteVersionForGlslang(string glsl, out string? rewriteNote) =>
        GlslConverter.RewriteVersionForGlslang(glsl, out rewriteNote);

    public static bool TrySplitStageGlsl(
        string combinedSource,
        ShaderStage stage,
        out string stageGlsl,
        out string? error) =>
        GlslConverter.TrySplitStageGlsl(combinedSource, stage, out stageGlsl, out error);

    public static async Task<SpikePathResult> ConvertAsync(
        ShaderProgramVariant variant,
        string glslangValidatorPath,
        string spirvCrossPath,
        CancellationToken cancellationToken = default)
    {
        using var tempScope = new ConversionTempScope();
        var options = new ConversionOptions
        {
            GlslangValidatorPath = glslangValidatorPath,
            SpirvCrossPath = spirvCrossPath,
            ValidateSpirv = false,
            EnableCache = false
        };

        GraphicsBackend target = variant.GraphicsApi == GraphicsBackend.Gles
            ? GraphicsBackend.Gles
            : GraphicsBackend.Glsl;
        var converter = new GlslConverter(target);
        ConversionResult res = await converter.ConvertAsync(
            variant,
            new ConversionContext(options, tempScope.DirectoryPath),
            cancellationToken).ConfigureAwait(false);

        return new SpikePathResult(
            "GLSL",
            res.Success,
            res.Success ? res.Hlsl : string.Empty,
            res.RawDisassembly,
            res.EntryPoint ?? "main",
            res.ShaderProfile,
            res.ErrorMessage,
            res.Warnings);
    }
}
