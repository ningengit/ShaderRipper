using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Conversion.Spike;

/// <summary>
/// Compatibility wrapper around the production <see cref="SpirvConverter"/>.
/// </summary>
public static class SpirvSpikeConverter
{
    public static bool TrySplitContainer(
        byte[] rawBlob,
        ShaderStage stage,
        out byte[] smolvSlice,
        out string containerDebug,
        out string? error) =>
        SpirvConverter.TrySplitContainer(rawBlob, stage, out smolvSlice, out containerDebug, out error);

    public static bool IsSm6MultiViewError(string? errorText) =>
        SpirvConverter.IsSm6MultiViewError(errorText);

    public static async Task<SpikePathResult> ConvertAsync(
        ShaderProgramVariant variant,
        string spirvCrossPath,
        CancellationToken cancellationToken = default)
    {
        using var tempScope = new ConversionTempScope();
        var options = new ConversionOptions
        {
            SpirvCrossPath = spirvCrossPath,
            ValidateSpirv = false,
            EnableCache = false
        };

        var converter = new SpirvConverter();
        ConversionResult res = await converter.ConvertAsync(
            variant,
            new ConversionContext(options, tempScope.DirectoryPath),
            cancellationToken).ConfigureAwait(false);

        return new SpikePathResult(
            "SPIRV",
            res.Success,
            res.Success ? res.Hlsl : string.Empty,
            res.RawDisassembly,
            res.EntryPoint ?? "main",
            res.ShaderProfile,
            res.ErrorMessage,
            res.Warnings);
    }

    internal static string? ExtractHlslEntryPoint(string hlsl) =>
        DxbcConverter.ExtractHlslEntryPoint(hlsl);
}
