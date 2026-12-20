using System.Buffers.Binary;
using System.Text;
using ShaderRipper.Core.Decoding;
using ShaderRipper.Core.Interfaces;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Conversion;

/// <summary>
/// Production SPIR-V converter: splits Unity's Vulkan container, decodes SMOL-V to SPIR-V,
/// optionally runs spirv-val, and invokes spirv-cross.exe --hlsl --shader-model 50.
/// </summary>
public sealed class SpirvConverter : IBackendConverter
{
    public const string Id = "smolv-spirv";
    public const string Version = "1.1.1";

    public string ConverterId => Id;
    public string ConverterVersion => Version;
    public GraphicsBackend Backend => GraphicsBackend.Spirv;

    public bool CanConvert(ShaderProgramVariant variant) =>
        variant is not null &&
        variant.GraphicsApi == GraphicsBackend.Spirv &&
        variant.RawBlob.Length >= 20;

    public static bool TrySplitContainer(
        byte[] rawBlob,
        ShaderStage stage,
        out byte[] smolvSlice,
        out string containerDebug,
        out string? error)
    {
        smolvSlice = Array.Empty<byte>();
        containerDebug = string.Empty;

        if (rawBlob.Length < 20)
        {
            error = $"Vulkan container too short ({rawBlob.Length} bytes).";
            return false;
        }

        uint headerFlags = BinaryPrimitives.ReadUInt32LittleEndian(rawBlob.AsSpan(0, 4));
        int minOffset = rawBlob.Length;
        int targetOffset = 0;
        int targetLength = 0;

        ReadOnlySpan<(ShaderStage Stage, int PairByteOffset)> slots =
        [
            (ShaderStage.Vertex, 4),
            (ShaderStage.Fragment, 12),
            (ShaderStage.Geometry, 20),
            (ShaderStage.Hull, 28),
            (ShaderStage.Domain, 36)
        ];

        var slotSummary = new List<string>();
        foreach (var (slotStage, pairOffset) in slots)
        {
            if (pairOffset + 8 > rawBlob.Length)
            {
                break;
            }

            int off = BinaryPrimitives.ReadInt32LittleEndian(rawBlob.AsSpan(pairOffset, 4));
            int len = BinaryPrimitives.ReadInt32LittleEndian(rawBlob.AsSpan(pairOffset + 4, 4));
            if (len > 0 && off > 0)
            {
                if (off < minOffset)
                {
                    minOffset = off;
                }
                slotSummary.Add($"{slotStage}=({off},{len})");
            }

            if (slotStage == stage)
            {
                targetOffset = off;
                targetLength = len;
            }
        }

        int unknownHeaderStart = Math.Min(44, minOffset);
        int unknownHeaderLen = Math.Max(0, minOffset - unknownHeaderStart);
        string unknownHex = unknownHeaderLen > 0
            ? Convert.ToHexString(rawBlob.AsSpan(unknownHeaderStart, Math.Min(32, unknownHeaderLen))) + (unknownHeaderLen > 32 ? "..." : "")
            : "";

        containerDebug = $"flags=0x{headerFlags:X8}, firstPayloadOff={minOffset}, slots=[{string.Join(", ", slotSummary)}]" +
                         (unknownHeaderLen > 0 ? $", unknownHdrBytes[{unknownHeaderStart}..{minOffset}]={unknownHeaderLen}B({unknownHex})" : "");

        if (targetLength <= 0 || targetOffset < 0 || (long)targetOffset + targetLength > rawBlob.Length)
        {
            error = $"No valid {stage} SMOL-V slice in Vulkan container ({containerDebug}).";
            return false;
        }

        smolvSlice = rawBlob.AsSpan(targetOffset, targetLength).ToArray();
        error = null;
        return true;
    }

    public static bool IsSm6MultiViewError(string? errorText)
    {
        if (string.IsNullOrWhiteSpace(errorText))
        {
            return false;
        }

        return errorText.Contains("SV_ViewID", StringComparison.OrdinalIgnoreCase) ||
               errorText.Contains("ViewIndex", StringComparison.OrdinalIgnoreCase) ||
               errorText.Contains("MultiView", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<ConversionResult> ConvertAsync(
        ShaderProgramVariant variant,
        ConversionContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(variant);
        ArgumentNullException.ThrowIfNull(context);

        var warnings = new List<string>();
        string profile = DefaultProfile50(variant.Stage);

        if (!TrySplitContainer(variant.RawBlob, variant.Stage, out byte[] smolvSlice, out string containerDebug, out string? splitErr))
        {
            return new ConversionResult(
                Hlsl: UnsupportedBackendConverter.BuildStub(variant, splitErr, null),
                Success: false,
                Warnings: warnings,
                RawDisassembly: variant.RawDisassembly,
                ErrorMessage: splitErr,
                SourceBackend: GraphicsBackend.Spirv,
                Stage: variant.Stage,
                ShaderProfile: profile,
                Keywords: variant.Keywords,
                ConverterId: ConverterId,
                EntryPoint: "main");
        }

        warnings.Add($"Vulkan container ({containerDebug})");

        if (!SmolVDecoder.TryDecode(smolvSlice, out byte[] spirvBytes, out string? decodeErr))
        {
            string fallback = BuildSpirvFallbackText(smolvSlice, null, decodeErr);
            string err = $"SMOL-V decode failed: {decodeErr}";
            return new ConversionResult(
                Hlsl: DxbcConverter.BuildDisassemblyStub(variant, fallback, err, null),
                Success: false,
                Warnings: warnings,
                RawDisassembly: fallback,
                ErrorMessage: err,
                SourceBackend: GraphicsBackend.Spirv,
                Stage: variant.Stage,
                ShaderProfile: profile,
                Keywords: variant.Keywords,
                ConverterId: ConverterId,
                EntryPoint: "main");
        }

        string disasmFallback = BuildSpirvFallbackText(smolvSlice, spirvBytes, null);

        string spirvCrossPath = context.Options.SpirvCrossPath;
        if (string.IsNullOrWhiteSpace(spirvCrossPath) || !File.Exists(spirvCrossPath))
        {
            string err = $"spirv-cross.exe not found at '{spirvCrossPath}'.";
            warnings.Add(err);
            return new ConversionResult(
                Hlsl: DxbcConverter.BuildDisassemblyStub(variant, disasmFallback, err, null),
                Success: false,
                Warnings: warnings,
                RawDisassembly: disasmFallback,
                ErrorMessage: err,
                SourceBackend: GraphicsBackend.Spirv,
                Stage: variant.Stage,
                ShaderProfile: profile,
                Keywords: variant.Keywords,
                ConverterId: ConverterId,
                EntryPoint: "main");
        }

        string tempSpv = context.CreateTempFilePath("spv", ".spv");
        try
        {
            await File.WriteAllBytesAsync(tempSpv, spirvBytes, cancellationToken).ConfigureAwait(false);

            if (context.Options.ValidateSpirv)
            {
                string spirvValPath = context.Options.SpirvValPath;
                if (!string.IsNullOrWhiteSpace(spirvValPath) && File.Exists(spirvValPath))
                {
                    ExternalProcessResult val = await ExternalProcessRunner.RunAsync(
                        spirvValPath,
                        [tempSpv],
                        context.Options.ProcessTimeout,
                        cancellationToken).ConfigureAwait(false);
                    if (!val.Succeeded)
                    {
                        warnings.Add($"spirv-val warning: {(string.IsNullOrWhiteSpace(val.ExceptionMessage) ? val.StdErr.Trim() : val.ExceptionMessage)}");
                    }
                }
            }

            ExternalProcessResult cross = await ExternalProcessRunner.RunAsync(
                spirvCrossPath,
                [tempSpv, "--hlsl", "--shader-model", "50"],
                context.Options.ProcessTimeout,
                cancellationToken).ConfigureAwait(false);

            if (!cross.Succeeded || string.IsNullOrWhiteSpace(cross.StdOut))
            {
                string err = !string.IsNullOrWhiteSpace(cross.ExceptionMessage)
                    ? cross.ExceptionMessage
                    : string.IsNullOrWhiteSpace(cross.StdErr)
                        ? $"spirv-cross exited with code {cross.ExitCode}."
                        : cross.StdErr.Trim();
                string? unsupported = IsSm6MultiViewError(err)
                    ? "SM 6.1+ MultiView (ViewIndex / SV_ViewID) is unsupported in SM 5.0."
                    : null;

                return new ConversionResult(
                    Hlsl: DxbcConverter.BuildDisassemblyStub(variant, disasmFallback, err, unsupported),
                    Success: false,
                    Warnings: warnings,
                    RawDisassembly: disasmFallback + Environment.NewLine + "// spirv-cross stderr:" + Environment.NewLine + err,
                    ErrorMessage: $"spirv-cross failed: {err}",
                    SourceBackend: GraphicsBackend.Spirv,
                    Stage: variant.Stage,
                    ShaderProfile: profile,
                    Keywords: variant.Keywords,
                    UnsupportedReason: unsupported,
                    ConverterId: ConverterId,
                    EntryPoint: "main");
            }

            if (!string.IsNullOrWhiteSpace(cross.StdErr))
            {
                warnings.Add(cross.StdErr.Trim());
            }

            string hlsl = cross.StdOut;
            HlslNonDxbcSemanticRestorer.NonDxbcRestoreResult semRes = HlslNonDxbcSemanticRestorer.RestoreSemantics(hlsl, variant.Stage);
            hlsl = semRes.Hlsl;
            if (semRes.UnresolvedCount > 0)
            {
                warnings.Add($"{semRes.UnresolvedCount} input/output semantic(s) unresolved (kept generic TEXCOORD).");
            }

            var (readableHlsl, readabilityNote) = HlslReadabilityTransforms.Apply(
                hlsl, context.Options.ReadabilityMode, context.Options.MaxExpressionDepth);
            hlsl = readableHlsl;
            if (readabilityNote is not null)
            {
                warnings.Add(readabilityNote);
            }

            string? multiViewReason = IsSm6MultiViewError(hlsl)
                ? "SM 6.1+ MultiView (ViewIndex / SV_ViewID) is unsupported in SM 5.0."
                : null;
            if (multiViewReason is not null)
            {
                warnings.Add(multiViewReason);
            }

            string entryPoint = DxbcConverter.ExtractHlslEntryPoint(hlsl) ?? "main";
            return new ConversionResult(
                Hlsl: hlsl,
                Success: true,
                Warnings: warnings,
                RawDisassembly: disasmFallback,
                ErrorMessage: null,
                SourceBackend: GraphicsBackend.Spirv,
                Stage: variant.Stage,
                ShaderProfile: profile,
                Keywords: variant.Keywords,
                UnsupportedReason: multiViewReason,
                ConverterId: ConverterId,
                EntryPoint: entryPoint,
                UnresolvedSemanticsCount: semRes.UnresolvedCount);
        }
        finally
        {
            TryDeleteFile(tempSpv);
        }
    }

    internal static string DefaultProfile50(ShaderStage stage) => stage switch
    {
        ShaderStage.Fragment => "ps_5_0",
        ShaderStage.Geometry => "gs_5_0",
        ShaderStage.Hull => "hs_5_0",
        ShaderStage.Domain => "ds_5_0",
        _ => "vs_5_0"
    };

    private static string BuildSpirvFallbackText(byte[] smolvSlice, byte[]? spirvBytes, string? decodeError)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"// SMOL-V payload: {smolvSlice.Length} bytes");
        sb.AppendLine($"// SMOL-V header hex: {Convert.ToHexString(smolvSlice.AsSpan(0, Math.Min(32, smolvSlice.Length)))}");
        if (spirvBytes is { Length: >= 20 })
        {
            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(spirvBytes.AsSpan(0, 4));
            uint ver = BinaryPrimitives.ReadUInt32LittleEndian(spirvBytes.AsSpan(4, 4));
            uint gen = BinaryPrimitives.ReadUInt32LittleEndian(spirvBytes.AsSpan(8, 4));
            uint bound = BinaryPrimitives.ReadUInt32LittleEndian(spirvBytes.AsSpan(12, 4));
            sb.AppendLine($"// Decoded SPIR-V: {spirvBytes.Length} bytes ({spirvBytes.Length / 4} words), Magic=0x{magic:X8}, Version=0x{ver:X8}, Generator=0x{gen:X8}, Bound={bound}");
        }
        else if (!string.IsNullOrEmpty(decodeError))
        {
            sb.AppendLine($"// SMOL-V error: {decodeError}");
        }
        return sb.ToString();
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }
}
