namespace ShaderRipper.Core.Conversion.Spike;

/// <summary>
/// Compatibility forwarder to <see cref="Conversion.HlslReadabilityTransforms"/>.
/// </summary>
public static class HlslReadabilityTransforms
{
    public sealed record ReadabilityMetrics(
        int LineCount,
        int TempCount,
        int MaxExprNestingDepth);

    public static ReadabilityMetrics Measure(string hlsl)
    {
        Conversion.HlslReadabilityTransforms.ReadabilityMetrics m = Conversion.HlslReadabilityTransforms.Measure(hlsl);
        return new ReadabilityMetrics(m.LineCount, m.TempCount, m.MaxExprNestingDepth);
    }

    public static string StripPrecise(string hlsl) =>
        Conversion.HlslReadabilityTransforms.StripPrecise(hlsl);

    public static string InlineSingleUseTemps(string hlsl, int maxExpressionDepth = 0) =>
        Conversion.HlslReadabilityTransforms.InlineSingleUseTemps(hlsl, maxExpressionDepth);
}
