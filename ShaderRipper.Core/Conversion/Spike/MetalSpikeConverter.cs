using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Conversion.Spike;

/// <summary>
/// Compatibility wrapper around the production <see cref="MetalConverter"/>.
/// </summary>
public static class MetalSpikeConverter
{
    public static bool IsMslText(ReadOnlySpan<byte> rawBlob) =>
        MetalConverter.IsMslText(rawBlob);

    public static SpikePathResult Convert(ShaderProgramVariant variant)
    {
        var converter = new MetalConverter();
        ConversionResult res = converter.ConvertAsync(variant, ConversionContext.CreateDefault()).GetAwaiter().GetResult();

        return new SpikePathResult(
            "Metal",
            res.Success,
            res.Success ? res.Hlsl : string.Empty,
            res.RawDisassembly,
            res.EntryPoint ?? "xlatMtlMain",
            res.ShaderProfile,
            res.Success ? null : (res.UnsupportedReason is not null ? $"unsupported ({res.UnsupportedReason})" : res.ErrorMessage),
            res.Warnings);
    }
}
