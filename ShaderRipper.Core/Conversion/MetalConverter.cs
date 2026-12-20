using System.Text;
using ShaderRipper.Core.Interfaces;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Conversion;

/// <summary>
/// Production Metal handler: preserves MSL source text verbatim inside a commented HLSL block
/// and marks binary Metal (MTLB / non-text) payloads as unsupported.
/// </summary>
public sealed class MetalConverter : IBackendConverter
{
    public const string Id = "metal-msl";
    public const string Version = "1.0.0";

    public string ConverterId => Id;
    public string ConverterVersion => Version;
    public GraphicsBackend Backend => GraphicsBackend.Metal;

    public bool CanConvert(ShaderProgramVariant variant) =>
        variant is not null &&
        variant.GraphicsApi == GraphicsBackend.Metal &&
        IsMslText(variant.RawBlob);

    public static bool IsMslText(ReadOnlySpan<byte> rawBlob)
    {
        if (rawBlob.Length < 10)
        {
            return false;
        }

        if (rawBlob.Length >= 4 &&
            rawBlob[0] == (byte)'M' && rawBlob[1] == (byte)'T' &&
            rawBlob[2] == (byte)'L' && rawBlob[3] == (byte)'B')
        {
            return false;
        }

        string prefix = Encoding.UTF8.GetString(rawBlob[..Math.Min(rawBlob.Length, 512)]);
        return prefix.Contains("metal_stdlib", StringComparison.Ordinal) ||
               prefix.Contains("using namespace metal", StringComparison.Ordinal) ||
               prefix.Contains("vertex ", StringComparison.Ordinal) ||
               prefix.Contains("fragment ", StringComparison.Ordinal);
    }

    public Task<ConversionResult> ConvertAsync(
        ShaderProgramVariant variant,
        ConversionContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(variant);

        byte[] raw = variant.RawBlob;
        if (!IsMslText(raw))
        {
            string hexPreview = raw.Length > 0
                ? Convert.ToHexString(raw.AsSpan(0, Math.Min(32, raw.Length)))
                : string.Empty;
            const string reason = "Binary Metal (MTLB) payload is unsupported.";
            string rawInfo = $"// Binary/non-text Metal payload ({raw.Length} bytes, header hex: {hexPreview})";

            return Task.FromResult(new ConversionResult(
                Hlsl: UnsupportedBackendConverter.BuildStub(variant, reason, rawInfo),
                Success: false,
                Warnings: ["Binary Metal payloads are not decompiled; raw blob remains exportable."],
                RawDisassembly: rawInfo,
                ErrorMessage: reason,
                SourceBackend: GraphicsBackend.Metal,
                Stage: variant.Stage,
                ShaderProfile: "unsupported",
                Keywords: variant.Keywords,
                UnsupportedReason: reason,
                ConverterId: ConverterId,
                EntryPoint: "xlatMtlMain"));
        }

        string msl = Encoding.UTF8.GetString(raw).TrimEnd();
        string safeMsl = msl.Replace("*/", "* /", StringComparison.Ordinal);
        var sb = new StringBuilder();
        sb.AppendLine("// Metal Shading Language (MSL) preserved verbatim (not translated to HLSL)");
        sb.AppendLine("/*");
        sb.AppendLine(safeMsl);
        sb.AppendLine("*/");

        return Task.FromResult(new ConversionResult(
            Hlsl: sb.ToString(),
            Success: true,
            Warnings: ["MSL text preserved as commented block (no HLSL translation)."],
            RawDisassembly: msl,
            ErrorMessage: null,
            SourceBackend: GraphicsBackend.Metal,
            Stage: variant.Stage,
            ShaderProfile: "msl_comment",
            Keywords: variant.Keywords,
            UnsupportedReason: null,
            ConverterId: ConverterId,
            EntryPoint: "xlatMtlMain"));
    }
}
