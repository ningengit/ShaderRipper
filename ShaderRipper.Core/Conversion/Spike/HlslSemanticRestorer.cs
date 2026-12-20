using DXDecompiler;

namespace ShaderRipper.Core.Conversion.Spike;

/// <summary>
/// Compatibility forwarder to <see cref="Conversion.HlslSemanticRestorer"/>.
/// </summary>
public static class HlslSemanticRestorer
{
    public sealed record RestoreResult(
        string Hlsl,
        int InputSemanticsReplaced,
        int OutputSemanticsReplaced,
        IReadOnlyList<string> Notes);

    public static RestoreResult RestoreSemantics(string hlsl, BytecodeContainer originalDxbc)
    {
        Conversion.HlslSemanticRestorer.RestoreResult r = Conversion.HlslSemanticRestorer.RestoreSemantics(hlsl, originalDxbc);
        return new RestoreResult(r.Hlsl, r.InputSemanticsReplaced, r.OutputSemanticsReplaced, r.Notes);
    }
}
