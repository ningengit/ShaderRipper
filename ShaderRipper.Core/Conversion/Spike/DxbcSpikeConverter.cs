using System.Globalization;
using DXDecompiler;
using DXDecompiler.Chunks.Common;
using DXDecompiler.Decompiler;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Conversion.Spike;

/// <summary>
/// Thin Stage 4a Path (a) converter: scans the first 64 bytes for 'DXBC', logs prefix bytes
/// without guessing meanings, and runs DXDecompiler for HLSL + disassembly fallback.
/// </summary>
public static class DxbcSpikeConverter
{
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

    public static SpikePathResult Convert(ShaderProgramVariant variant)
    {
        byte[] raw = variant.RawBlob;
        var warnings = new List<string>();

        if (raw.Length < 4)
        {
            return new SpikePathResult(
                "DXBC",
                false,
                string.Empty,
                variant.RawDisassembly,
                "VertexShader",
                "vs_4_0",
                $"DXBC payload too short ({raw.Length} bytes).",
                warnings);
        }

        int dxbcOffset = FindDxbcOffset(raw);
        if (dxbcOffset < 0)
        {
            return new SpikePathResult(
                "DXBC",
                false,
                string.Empty,
                variant.RawDisassembly,
                variant.Stage == ShaderStage.Fragment ? "PixelShader" : "VertexShader",
                variant.Stage == ShaderStage.Fragment ? "ps_4_0" : "vs_4_0",
                "No 'DXBC' magic found within first 64 bytes of m_ProgramCode.",
                warnings);
        }

        byte prefixVer = raw[0];
        string prefixHex = dxbcOffset > 0 ? System.Convert.ToHexString(raw.AsSpan(0, dxbcOffset)) : string.Empty;
        string wrapperInfo = $"dxbcOffset={dxbcOffset}, prefixByte=0x{prefixVer:X2}, wrapperHex=[{prefixHex}]";
        warnings.Add($"DXBC wrapper ({wrapperInfo})");

        byte[] dxbcBytes = raw.AsSpan(dxbcOffset).ToArray();
        string rawDisassembly = variant.RawDisassembly;
        string entryPoint = DefaultEntryPointForStage(variant.Stage);
        string profile = FallbackProfile(variant);

        BytecodeContainer? container = null;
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
                entryPoint = container.Version.ProgramType.ToString();
                profile = MapFxcProfile(container.Version, variant);
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"BytecodeContainer.Parse warning: {ex.Message}");
        }

        try
        {
            string hlsl = RunWithInvariantCulture(() => HLSLDecompiler.Decompile(dxbcBytes));
            if (string.IsNullOrWhiteSpace(hlsl))
            {
                return new SpikePathResult(
                    "DXBC",
                    false,
                    string.Empty,
                    rawDisassembly,
                    entryPoint,
                    profile,
                    "DXDecompiler produced empty HLSL output.",
                    warnings,
                    OriginalDxbc: dxbcBytes,
                    WrapperSummary: wrapperInfo);
            }

            return new SpikePathResult(
                "DXBC",
                true,
                hlsl,
                rawDisassembly,
                entryPoint,
                profile,
                null,
                warnings,
                OriginalDxbc: dxbcBytes,
                WrapperSummary: wrapperInfo);
        }
        catch (Exception ex)
        {
            return new SpikePathResult(
                "DXBC",
                false,
                string.Empty,
                rawDisassembly,
                entryPoint,
                profile,
                $"{ex.GetType().Name}: {ex.Message}",
                warnings,
                OriginalDxbc: dxbcBytes,
                WrapperSummary: wrapperInfo);
        }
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

    private static string DefaultEntryPointForStage(ShaderStage stage) => stage switch
    {
        ShaderStage.Vertex => "VertexShader",
        ShaderStage.Fragment => "PixelShader",
        ShaderStage.Geometry => "GeometryShader",
        ShaderStage.Hull => "HullShader",
        ShaderStage.Domain => "DomainShader",
        _ => "VertexShader"
    };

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

        if (variant.GpuProgramTypeName.Contains("SM50", StringComparison.OrdinalIgnoreCase))
        {
            return $"{stage}_5_0";
        }

        return $"{stage}_4_0";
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
}
