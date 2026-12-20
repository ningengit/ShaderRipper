using System.Text;
using ShaderRipper.Core.Interfaces;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Conversion;

/// <summary>
/// Fallback converter for unsupported backends (#version 100 GLES2, binary Metal, console, unknown).
/// Never crashes; always emits an annotated stub with the raw payload size and reason.
/// </summary>
public sealed class UnsupportedBackendConverter : IBackendConverter
{
    public const string Id = "unsupported";
    public const string Version = "1.0.0";

    public string ConverterId => Id;
    public string ConverterVersion => Version;
    public GraphicsBackend Backend => GraphicsBackend.Unknown;

    public bool CanConvert(ShaderProgramVariant variant) => variant is not null;

    public static string DescribeUnsupportedReason(ShaderProgramVariant variant)
    {
        if (variant.RawBlob.Length == 0)
        {
            return "Empty shader program payload (0 bytes).";
        }

        return variant.GraphicsApi switch
        {
            GraphicsBackend.Gles when GlslConverter.IsGles2Version100(variant) =>
                "GLES 2.0 (#version 100) is unsupported (requires attribute/varying/texture2D syntax lowering).",
            GraphicsBackend.Metal when !MetalConverter.IsMslText(variant.RawBlob) =>
                "Binary Metal (MTLB) payload is unsupported.",
            GraphicsBackend.Console =>
                $"Console shader format ({variant.GraphicsApiLabel} / {variant.GpuProgramTypeName}) is unsupported; raw blob preserved.",
            _ =>
                $"Backend '{variant.GraphicsApi}' ({variant.GpuProgramTypeName}) is unsupported."
        };
    }

    public static string BuildStub(ShaderProgramVariant variant, string? reason, string? rawPreview)
    {
        var sb = new StringBuilder();
        string effectiveReason = string.IsNullOrWhiteSpace(reason)
            ? DescribeUnsupportedReason(variant)
            : reason;

        sb.AppendLine($"// [UNSUPPORTED] Stage: {variant.Stage} | Backend: {variant.GraphicsApi} ({variant.GpuProgramTypeName}) | Raw payload: {variant.RawBlob.Length} bytes");
        sb.AppendLine($"// Reason: {effectiveReason}");

        if (!string.IsNullOrWhiteSpace(rawPreview))
        {
            sb.AppendLine("/*");
            sb.AppendLine(rawPreview.Replace("*/", "* /", StringComparison.Ordinal).TrimEnd());
            sb.AppendLine("*/");
        }
        else if (variant.RawBlob.Length > 0)
        {
            int previewLen = Math.Min(64, variant.RawBlob.Length);
            string hex = Convert.ToHexString(variant.RawBlob.AsSpan(0, previewLen));
            sb.AppendLine($"// Header hex (first {previewLen} B): {hex}");
        }

        return sb.ToString();
    }

    public Task<ConversionResult> ConvertAsync(
        ShaderProgramVariant variant,
        ConversionContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(variant);

        string reason = DescribeUnsupportedReason(variant);
        string rawDisasm = !string.IsNullOrWhiteSpace(variant.RawDisassembly)
            ? variant.RawDisassembly
            : variant.GraphicsApi == GraphicsBackend.Gles && GlslConverter.IsGles2Version100(variant)
                ? Encoding.UTF8.GetString(variant.RawBlob)
                : $"// Raw payload ({variant.RawBlob.Length} bytes, backend={variant.GraphicsApi}, type={variant.GpuProgramTypeName})";

        return Task.FromResult(new ConversionResult(
            Hlsl: BuildStub(variant, reason, null),
            Success: false,
            Warnings: [reason],
            RawDisassembly: rawDisasm,
            ErrorMessage: reason,
            SourceBackend: variant.GraphicsApi,
            Stage: variant.Stage,
            ShaderProfile: "unsupported",
            Keywords: variant.Keywords,
            UnsupportedReason: reason,
            ConverterId: ConverterId,
            EntryPoint: "main"));
    }
}
