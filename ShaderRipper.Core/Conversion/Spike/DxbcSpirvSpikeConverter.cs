using DXDecompiler;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Conversion.Spike;

/// <summary>
/// Compatibility wrapper around the production <see cref="DxbcConverter"/>.
/// </summary>
public static class DxbcSpirvSpikeConverter
{
    public sealed record DxbcSpirvStageResult(
        string PathName,
        string EntryPoint,
        string TargetProfile,
        string? WrapperSummary,
        byte[]? OriginalDxbc,
        BytecodeContainer? ParsedOriginalContainer,
        bool DxbcCompilerSucceeded,
        bool UnsupportedPhysicalPointers,
        string? DxbcCompilerError,
        bool SpirvValSucceeded,
        string? SpirvValError,
        bool SpirvCrossSucceeded,
        string? SpirvCrossError,
        string RawHlsl,
        string RestoredHlsl,
        int InputSemanticsReplaced,
        int OutputSemanticsReplaced,
        IReadOnlyList<string> Warnings,
        string RawDisassembly = "");

    public static async Task<DxbcSpirvStageResult> ConvertAsync(
        ShaderProgramVariant variant,
        string dxbcCompilerPath,
        string spirvValPath,
        string spirvCrossPath,
        CancellationToken cancellationToken = default)
    {
        using var tempScope = new ConversionTempScope();
        var options = new ConversionOptions
        {
            DxbcCompilerPath = dxbcCompilerPath,
            SpirvValPath = spirvValPath,
            SpirvCrossPath = spirvCrossPath,
            ValidateSpirv = !string.IsNullOrWhiteSpace(spirvValPath) && File.Exists(spirvValPath),
            EnableCache = false
        };

        var converter = new DxbcConverter();
        ConversionResult res = await converter.ConvertAsync(
            variant,
            new ConversionContext(options, tempScope.DirectoryPath),
            cancellationToken).ConfigureAwait(false);

        int dxbcOffset = DxbcConverter.FindDxbcOffset(variant.RawBlob);
        byte[]? dxbcBytes = dxbcOffset >= 0 ? variant.RawBlob.AsSpan(dxbcOffset).ToArray() : null;
        BytecodeContainer? container = null;
        if (dxbcBytes is not null)
        {
            try { container = BytecodeContainer.Parse(dxbcBytes); } catch { }
        }

        string? wrapper = res.Warnings.FirstOrDefault(w => w.StartsWith("DXBC wrapper", StringComparison.Ordinal));
        bool physPtr = res.UnsupportedReason?.Contains("physical storage buffer pointers", StringComparison.OrdinalIgnoreCase) == true;
        bool valOk = options.ValidateSpirv && !res.Warnings.Any(w => w.StartsWith("spirv-val warning:", StringComparison.Ordinal));
        string? valErr = res.Warnings.FirstOrDefault(w => w.StartsWith("spirv-val warning:", StringComparison.Ordinal));

        return new DxbcSpirvStageResult(
            "DXBC-SPIRV",
            res.EntryPoint ?? "main",
            res.ShaderProfile,
            wrapper,
            dxbcBytes,
            container,
            res.Success || (res.ErrorMessage?.StartsWith("spirv-cross", StringComparison.OrdinalIgnoreCase) == true),
            physPtr,
            res.Success ? null : res.ErrorMessage,
            valOk,
            valErr,
            res.Success,
            res.Success ? null : res.ErrorMessage,
            res.Hlsl,
            res.Hlsl,
            0,
            0,
            res.Warnings,
            res.RawDisassembly);
    }
}
