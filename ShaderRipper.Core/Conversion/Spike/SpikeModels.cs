namespace ShaderRipper.Core.Conversion.Spike;

public sealed record SpikePathResult(
    string PathName,
    bool ConversionSucceeded,
    string Hlsl,
    string RawDisassembly,
    string EntryPoint,
    string TargetProfile,
    string? ErrorMessage,
    IReadOnlyList<string> Warnings,
    byte[]? OriginalDxbc = null,
    byte[]? DecodedSpirv = null,
    string? WrapperSummary = null);

public sealed record FxcCompileResult(
    bool Succeeded,
    string TargetProfile,
    string EntryPoint,
    byte[]? CompiledDxbc,
    string StdErr,
    string? ErrorCategory);

public sealed record DxbcReflectionComparison(
    bool ParsedBoth,
    bool InputSignatureMatch,
    bool OutputSignatureMatch,
    bool ResourceBindingsSlotMatch,
    bool ResourceBindingsStrictMatch,
    bool ConstantBuffersMatch,
    IReadOnlyList<string> Differences,
    string? ParseError = null,
    bool InputSemanticsNameMatch = false,
    bool OutputSemanticsNameMatch = false,
    bool OriginalRdefStripped = false,
    bool ShexResourceSlotsMatch = false);
