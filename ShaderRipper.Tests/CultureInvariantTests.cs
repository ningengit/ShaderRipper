using System.Globalization;
using ShaderRipper.Core.Conversion.Spike;
using ShaderRipper.Core.Export;
using ShaderRipper.Core.Models;
using Xunit;

namespace ShaderRipper.Tests;

public sealed class CultureInvariantTests
{
    // Minimal ps_4_0 DXBC returning pos * float4(0.5, 0.0, 0.5, 0.5) + float4(0.25, 0.0, 0.0, 1.0).
    private const string MinimalDxbcWithHalfLiteralBase64 =
        "RFhCQztoWMdid8dAx9nmck9bSKgBAAAAzAEAAAUAAAA0AAAAgAAAALQAAADoAAAAUAEAAFJERUZEAAAAAAAAAAAAAAAAAAAAHAAAAAAE//8AAQAAHAAAAE1pY3Jvc29mdCAoUikgSExTTCBTaGFkZXIgQ29tcGlsZXIgMTAuMQBJU0dOLAAAAAEAAAAIAAAAIAAAAAAAAAAAAAAAAwAAAAAAAAAPDwAAUE9TSVRJT04Aq6urT1NHTiwAAAABAAAACAAAACAAAAAAAAAAAAAAAAMAAAAAAAAADwAAAFNWX1RhcmdldACrq1NIRFJgAAAAQAAAABgAAABiEAAD8hAQAAAAAABlAAAD8iAQAAAAAAAyAAAP8iAQAAAAAABGHhAAAAAAAAJAAAAAAAA/AAAAAAAAAD8AAAA/AkAAAAAAgD4AAAAAAAAAAAAAgD8+AAABU1RBVHQAAAACAAAAAAAAAAAAAAACAAAAAQAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==";

    [Fact]
    public void ShaderLabWriter_UnderGermanCulture_UsesDotDecimals()
    {
        var shader = new ParsedShader
        {
            Name = "Test/CultureCheck",
            UnityVersion = "2020.3.49f1",
            Status = ShaderStatus.Ok,
            Properties =
            [
                new ShaderProperty("_FloatVal", "Float Val", "Float", "0.5", []),
                new ShaderProperty("_RangeVal", "Range Val", "Range(-0.75, 1.25)", "0.5", []),
                new ShaderProperty("_ColorVal", "Color Val", "Color", "(0.5,0.25,1.25,1)", [])
            ],
            SubShaders =
            [
                new ShaderSubShader
                {
                    Lod = 200,
                    Passes =
                    [
                        new ShaderPass
                        {
                            Name = "Forward",
                            RenderState = ShaderRenderState.Default with
                            {
                                OffsetFactor = new ShaderFloatValue(-0.5f),
                                OffsetUnits = new ShaderFloatValue(1.5f)
                            }
                        }
                    ]
                }
            ]
        };

        var writer = new ShaderLabWriter();
        CultureInfo prevCulture = Thread.CurrentThread.CurrentCulture;
        CultureInfo prevUi = Thread.CurrentThread.CurrentUICulture;
        try
        {
            var german = new CultureInfo("de-DE");
            Thread.CurrentThread.CurrentCulture = german;
            Thread.CurrentThread.CurrentUICulture = german;

            string output = writer.Write(shader);

            Assert.Contains("Range(-0.75, 1.25)", output, StringComparison.Ordinal);
            Assert.Contains("Offset -0.5, 1.5", output, StringComparison.Ordinal);
            Assert.DoesNotContain("0,5", output, StringComparison.Ordinal);
            Assert.DoesNotContain("0,75", output, StringComparison.Ordinal);
            Assert.DoesNotContain("1,25", output, StringComparison.Ordinal);
            Assert.DoesNotContain("1,5", output, StringComparison.Ordinal);
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = prevCulture;
            Thread.CurrentThread.CurrentUICulture = prevUi;
        }
    }

    [Fact]
    public void DxbcSpikeConverter_UnderGermanCulture_UsesDotDecimalsInDisassembly()
    {
        byte[] dxbc = Convert.FromBase64String(MinimalDxbcWithHalfLiteralBase64);
        var variant = new ShaderProgramVariant
        {
            Stage = ShaderStage.Fragment,
            GraphicsApi = GraphicsBackend.Dxbc,
            GpuProgramTypeName = "DX11PixelSM40",
            RawBlob = dxbc
        };

        CultureInfo prevCulture = Thread.CurrentThread.CurrentCulture;
        CultureInfo prevUi = Thread.CurrentThread.CurrentUICulture;
        try
        {
            var german = new CultureInfo("de-DE");
            Thread.CurrentThread.CurrentCulture = german;
            Thread.CurrentThread.CurrentUICulture = german;

            SpikePathResult res = DxbcSpikeConverter.Convert(variant);

            Assert.True(res.RawDisassembly.Length > 0, $"Empty disassembly. Warnings: {string.Join(" | ", res.Warnings)}; Error: {res.ErrorMessage}");
            Assert.Contains("0.5", res.RawDisassembly, StringComparison.Ordinal);
            Assert.Contains("0.25", res.RawDisassembly, StringComparison.Ordinal);
            Assert.DoesNotContain("0,5", res.RawDisassembly, StringComparison.Ordinal);
            Assert.DoesNotContain("0,25", res.RawDisassembly, StringComparison.Ordinal);
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = prevCulture;
            Thread.CurrentThread.CurrentUICulture = prevUi;
        }
    }
}
