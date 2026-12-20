using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DXDecompiler;
using DXDecompiler.Chunks.Common;
using ShaderRipper.Core.Interfaces;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Conversion;

/// <summary>
/// Production DXBC converter:
/// Unity wrapper strip -> patched dxbc_compiler.exe --logical -> optional spirv-val
/// -> spirv-cross.exe --hlsl --shader-model 50 -> HlslSemanticRestorer.
/// Falls back to a commented DXDecompiler disassembly stub when dxbc_compiler/spirv-cross
/// is missing or fails.
/// </summary>
public sealed partial class DxbcConverter : IBackendConverter
{
    public const string Id = "dxbc-spirv";
    public const string Version = "1.1.0";

    private static readonly string[] Sm5IntrinsicMarkers =
    [
        "ddx_coarse(",
        "ddy_coarse(",
        "ddx_fine(",
        "ddy_fine(",
        "firstbithigh(",
        "firstbitlow(",
        "countbits(",
        "reversebits(",
        "f16tof32(",
        "f32tof16(",
        "EvaluateAttribute",
        "Interlocked",
        ".Gather("
    ];

    public string ConverterId => Id;
    public string ConverterVersion => Version;
    public GraphicsBackend Backend => GraphicsBackend.Dxbc;

    public bool CanConvert(ShaderProgramVariant variant) =>
        variant is not null &&
        variant.GraphicsApi == GraphicsBackend.Dxbc &&
        variant.RawBlob.Length >= 4;

    public static int FindDxbcOffset(ReadOnlySpan<byte> rawBlob)
    {
        int scanLimit = Math.Min(64, rawBlob.Length - 3);
        for (int i = 0; i < scanLimit; i++)
        {
            if (rawBlob[i] == (byte)'D' &&
                rawBlob[i + 1] == (byte)'X' &&
                rawBlob[i + 2] == (byte)'B' &&
                rawBlob[i + 3] == (byte)'C')
            {
                return i;
            }
        }
        return -1;
    }

    public static bool NeedsSm5Escalation(string currentProfile, string hlsl)
    {
        if (string.IsNullOrWhiteSpace(currentProfile) || string.IsNullOrWhiteSpace(hlsl))
        {
            return false;
        }

        if (!currentProfile.EndsWith("_4_0", StringComparison.OrdinalIgnoreCase) &&
            !currentProfile.EndsWith("_4_1", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (string marker in Sm5IntrinsicMarkers)
        {
            if (hlsl.Contains(marker, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static string EscalateProfileToSm5(string profile)
    {
        int idx = profile.IndexOf("_4_", StringComparison.OrdinalIgnoreCase);
        return idx > 0 ? profile[..idx] + "_5_0" : profile;
    }

    public static string MapFxcProfile(ShaderVersion version, ShaderProgramVariant variant)
    {
        if (variant.GpuProgramTypeName.Contains("Level9", StringComparison.OrdinalIgnoreCase))
        {
            return version.ProgramType == ProgramType.PixelShader ? "ps_4_0_level_9_1" : "vs_4_0_level_9_1";
        }

        string prefix = version.ProgramType switch
        {
            ProgramType.VertexShader => "vs",
            ProgramType.PixelShader => "ps",
            ProgramType.GeometryShader => "gs",
            ProgramType.HullShader => "hs",
            ProgramType.DomainShader => "ds",
            ProgramType.ComputeShader => "cs",
            _ => variant.Stage == ShaderStage.Fragment ? "ps" : "vs"
        };

        return $"{prefix}_{version.MajorVersion}_{version.MinorVersion}";
    }

    public async Task<ConversionResult> ConvertAsync(
        ShaderProgramVariant variant,
        ConversionContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(variant);
        ArgumentNullException.ThrowIfNull(context);

        var warnings = new List<string>();
        string profile = FallbackProfile(variant);

        int dxbcOffset = FindDxbcOffset(variant.RawBlob);
        if (dxbcOffset < 0)
        {
            string err = "No 'DXBC' magic found within first 64 bytes of m_ProgramCode.";
            return new ConversionResult(
                Hlsl: BuildDisassemblyStub(variant, string.Empty, err, null),
                Success: false,
                Warnings: warnings,
                RawDisassembly: variant.RawDisassembly,
                ErrorMessage: err,
                SourceBackend: GraphicsBackend.Dxbc,
                Stage: variant.Stage,
                ShaderProfile: profile,
                Keywords: variant.Keywords,
                ConverterId: ConverterId,
                EntryPoint: "main");
        }

        byte prefixVer = variant.RawBlob[0];
        string prefixHex = dxbcOffset > 0 ? Convert.ToHexString(variant.RawBlob.AsSpan(0, dxbcOffset)) : string.Empty;
        warnings.Add($"DXBC wrapper (dxbcOffset={dxbcOffset}, prefixByte=0x{prefixVer:X2}, wrapperHex=[{prefixHex}])");

        byte[] dxbcBytes = variant.RawBlob.AsSpan(dxbcOffset).ToArray();
        BytecodeContainer? container = null;
        string rawDisassembly = variant.RawDisassembly;

        try
        {
            var (parsed, disasm) = RunWithInvariantCulture(() =>
            {
                var c = BytecodeContainer.Parse(dxbcBytes);
                return (c, c.ToString());
            });
            container = parsed;
            rawDisassembly = disasm;
            if (container.Version is not null)
            {
                profile = MapFxcProfile(container.Version, variant);
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"Original DXBC parse warning: {ex.Message}");
        }

        string dxbcCompilerPath = context.Options.DxbcCompilerPath;
        if (string.IsNullOrWhiteSpace(dxbcCompilerPath) || !File.Exists(dxbcCompilerPath))
        {
            string msg = $"dxbc_compiler.exe not found at '{dxbcCompilerPath}'; fell back to DXBC disassembly.";
            warnings.Add(msg);
            context.Logger?.Warning("Convert", msg);
            return new ConversionResult(
                Hlsl: BuildDisassemblyStub(variant, rawDisassembly, msg, null),
                Success: false,
                Warnings: warnings,
                RawDisassembly: rawDisassembly,
                ErrorMessage: msg,
                SourceBackend: GraphicsBackend.Dxbc,
                Stage: variant.Stage,
                ShaderProfile: profile,
                Keywords: variant.Keywords,
                ConverterId: ConverterId,
                EntryPoint: "main");
        }

        string tempDxbc = context.CreateTempFilePath("dxbc", ".dxbc");
        string tempSpv = context.CreateTempFilePath("dxbc", ".spv");

        try
        {
            await File.WriteAllBytesAsync(tempDxbc, dxbcBytes, cancellationToken).ConfigureAwait(false);

            ExternalProcessResult compile = await ExternalProcessRunner.RunAsync(
                dxbcCompilerPath,
                ["--logical", "--spv", tempSpv, tempDxbc],
                context.Options.ProcessTimeout,
                cancellationToken).ConfigureAwait(false);

            string compileErrText = CombineProcessOutput(compile);
            if (!compile.Succeeded || !File.Exists(tempSpv))
            {
                bool isPhysPtr = compileErrText.Contains("UNSUPPORTED_PHYSICAL_POINTERS", StringComparison.Ordinal);
                string? unsupported = isPhysPtr
                    ? "DXBC shader requires physical storage buffer pointers (unsupported by logical SPIR-V route)."
                    : null;
                string err = !string.IsNullOrWhiteSpace(compile.ExceptionMessage)
                    ? compile.ExceptionMessage
                    : compileErrText;

                warnings.Add(isPhysPtr ? unsupported! : $"dxbc_compiler failed: {err}");
                return new ConversionResult(
                    Hlsl: BuildDisassemblyStub(variant, rawDisassembly, err, unsupported),
                    Success: false,
                    Warnings: warnings,
                    RawDisassembly: rawDisassembly,
                    ErrorMessage: err,
                    SourceBackend: GraphicsBackend.Dxbc,
                    Stage: variant.Stage,
                    ShaderProfile: profile,
                    Keywords: variant.Keywords,
                    UnsupportedReason: unsupported,
                    ConverterId: ConverterId,
                    EntryPoint: "main");
            }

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
                        string valErr = !string.IsNullOrWhiteSpace(val.ExceptionMessage)
                            ? val.ExceptionMessage
                            : CombineProcessOutput(val);
                        warnings.Add($"spirv-val warning: {valErr}");
                    }
                }
                else
                {
                    warnings.Add($"spirv-val.exe not found at '{spirvValPath}'; skipped optional validation.");
                }
            }

            string spirvCrossPath = context.Options.SpirvCrossPath;
            if (string.IsNullOrWhiteSpace(spirvCrossPath) || !File.Exists(spirvCrossPath))
            {
                string msg = $"spirv-cross.exe not found at '{spirvCrossPath}'; fell back to DXBC disassembly.";
                warnings.Add(msg);
                context.Logger?.Warning("Convert", msg);
                return new ConversionResult(
                    Hlsl: BuildDisassemblyStub(variant, rawDisassembly, msg, null),
                    Success: false,
                    Warnings: warnings,
                    RawDisassembly: rawDisassembly,
                    ErrorMessage: msg,
                    SourceBackend: GraphicsBackend.Dxbc,
                    Stage: variant.Stage,
                    ShaderProfile: profile,
                    Keywords: variant.Keywords,
                    ConverterId: ConverterId,
                    EntryPoint: "main");
            }

            ExternalProcessResult cross = await ExternalProcessRunner.RunAsync(
                spirvCrossPath,
                [tempSpv, "--hlsl", "--shader-model", "50"],
                context.Options.ProcessTimeout,
                cancellationToken).ConfigureAwait(false);

            if (!cross.Succeeded || string.IsNullOrWhiteSpace(cross.StdOut))
            {
                string crossErr = !string.IsNullOrWhiteSpace(cross.ExceptionMessage)
                    ? cross.ExceptionMessage
                    : CombineProcessOutput(cross);
                warnings.Add($"spirv-cross failed: {crossErr}");
                return new ConversionResult(
                    Hlsl: BuildDisassemblyStub(variant, rawDisassembly, crossErr, null),
                    Success: false,
                    Warnings: warnings,
                    RawDisassembly: rawDisassembly,
                    ErrorMessage: crossErr,
                    SourceBackend: GraphicsBackend.Dxbc,
                    Stage: variant.Stage,
                    ShaderProfile: profile,
                    Keywords: variant.Keywords,
                    ConverterId: ConverterId,
                    EntryPoint: "main");
            }

            if (!string.IsNullOrWhiteSpace(cross.StdErr))
            {
                warnings.Add(cross.StdErr.Trim());
            }

            string hlsl = cross.StdOut;
            if (container is not null)
            {
                HlslSemanticRestorer.RestoreResult rr = HlslSemanticRestorer.RestoreSemantics(hlsl, container);
                hlsl = rr.Hlsl;
            }

            if (variant.Parameters is not null)
            {
                DxbcNameRestorer.NameRestoreResult nr = DxbcNameRestorer.RestoreNames(hlsl, variant.Parameters);
                hlsl = nr.Hlsl;
            }

            var (readableHlsl, readabilityNote) = HlslReadabilityTransforms.Apply(
                hlsl, context.Options.ReadabilityMode, context.Options.MaxExpressionDepth);
            hlsl = readableHlsl;
            if (readabilityNote is not null)
            {
                warnings.Add(readabilityNote);
            }

            bool escalated = false;
            if (NeedsSm5Escalation(profile, hlsl))
            {
                string oldProfile = profile;
                profile = EscalateProfileToSm5(profile);
                escalated = true;
                warnings.Add($"Escalated shader profile from {oldProfile} to {profile} (SPIRV-Cross emitted SM 5.0 intrinsics).");
            }

            string entryPoint = ExtractHlslEntryPoint(hlsl) ?? "main";
            return new ConversionResult(
                Hlsl: hlsl,
                Success: true,
                Warnings: warnings,
                RawDisassembly: rawDisassembly,
                ErrorMessage: null,
                SourceBackend: GraphicsBackend.Dxbc,
                Stage: variant.Stage,
                ShaderProfile: profile,
                EscalatedToSm5: escalated,
                Keywords: variant.Keywords,
                UnsupportedReason: null,
                ConverterId: ConverterId,
                EntryPoint: entryPoint);
        }
        finally
        {
            TryDeleteFile(tempDxbc);
            TryDeleteFile(tempSpv);
        }
    }

    public static T RunWithInvariantCulture<T>(Func<T> action)
    {
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        CultureInfo previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            return action();
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    internal static string BuildDisassemblyStub(
        ShaderProgramVariant variant,
        string rawDisassembly,
        string? errorMessage,
        string? unsupportedReason)
    {
        var sb = new StringBuilder();
        string kind = !string.IsNullOrWhiteSpace(unsupportedReason) ? "UNSUPPORTED" : "FALLBACK STUB";
        sb.AppendLine($"// [{kind}] {variant.Stage} ({variant.GraphicsApi}, {variant.GpuProgramTypeName}, {variant.RawBlob.Length} bytes)");
        if (!string.IsNullOrWhiteSpace(unsupportedReason))
        {
            sb.AppendLine($"// Reason: {unsupportedReason}");
        }
        else if (!string.IsNullOrWhiteSpace(errorMessage))
        {
            sb.AppendLine($"// Error: {errorMessage.Replace('\r', ' ').Replace('\n', ' ')}");
        }

        if (!string.IsNullOrWhiteSpace(rawDisassembly))
        {
            sb.AppendLine("/*");
            sb.AppendLine(rawDisassembly.Replace("*/", "* /", StringComparison.Ordinal).TrimEnd());
            sb.AppendLine("*/");
        }
        return sb.ToString();
    }

    internal static string? ExtractHlslEntryPoint(string hlsl)
    {
        if (hlsl.Contains(" main(", StringComparison.Ordinal))
        {
            return "main";
        }

        Match m = EntryPointRegex().Match(hlsl);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string CombineProcessOutput(ExternalProcessResult res)
    {
        string text = string.Join(Environment.NewLine,
            new[] { res.StdErr?.Trim(), res.StdOut?.Trim() }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return string.IsNullOrWhiteSpace(text) ? $"exit code {res.ExitCode}" : text;
    }

    private static string FallbackProfile(ShaderProgramVariant variant)
    {
        string stage = variant.Stage switch
        {
            ShaderStage.Fragment => "ps",
            ShaderStage.Geometry => "gs",
            ShaderStage.Hull => "hs",
            ShaderStage.Domain => "ds",
            _ => "vs"
        };

        return variant.GpuProgramTypeName.Contains("SM50", StringComparison.OrdinalIgnoreCase)
            ? $"{stage}_5_0"
            : $"{stage}_4_0";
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

    [GeneratedRegex(@"(?:SPIRV_Cross_Output|void|float4|SV_Target)\s+([A-Za-z_][A-Za-z0-9_]*)\s*\(", RegexOptions.Compiled)]
    private static partial Regex EntryPointRegex();
}
