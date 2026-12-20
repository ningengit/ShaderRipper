using ShaderRipper.Core.Configuration;
using ShaderRipper.Core.Conversion;
using ShaderRipper.Core.Models;
using Xunit;

namespace ShaderRipper.Tests;

public sealed class SmokeTestFixtureTests
{
    private static string? FindFixturesDir()
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8; i++)
        {
            string candidate = Path.Combine(dir, "tests", "fixtures");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
            DirectoryInfo? parent = Directory.GetParent(dir);
            if (parent is null) break;
            dir = parent.FullName;
        }
        return null;
    }

    [SkippableFact]
    public async Task SmokeFixtures_ConvertEndToEnd_WhenNativeToolsAvailable()
    {
        string? fixtures = FindFixturesDir();
        Skip.If(fixtures is null, "tests/fixtures directory not found.");

        var settings = new AppSettings { ValidateSpirv = true };
        ToolValidationResult tools = ToolPathValidator.Validate(settings);
        Skip.If(!tools.AllToolsAvailable, "One or more native shader tools are missing on this host.");

        var options = ConversionOptions.FromAppSettings(settings);
        using var scope = new ConversionTempScope();
        var ctx = new ConversionContext(options, scope.DirectoryPath);

        // 1. DXBC (stripped RDEF)
        byte[] dxbc = await File.ReadAllBytesAsync(Path.Combine(fixtures!, "smoke_vs.dxbc"));
        var dxbcVariant = new ShaderProgramVariant
        {
            Stage = ShaderStage.Vertex,
            GraphicsApi = GraphicsBackend.Dxbc,
            GpuProgramTypeName = "DX11VertexSM40",
            RawBlob = dxbc,
            Parameters = new ShaderProgramParameters(
                [], [], [], [],
                [
                    new ShaderConstantBuffer(
                        "SmokeParams", 0, 80, false,
                        [new ShaderMatrixParam("_Mvp", 0, 0, 1, 0, 4)],
                        [new ShaderVectorParam("_Tint", 0, 64, 1, 0, 4)],
                        [])
                ],
                [new ShaderConstantBufferBinding("SmokeParams", 0, 0, 1)],
                [], [])
        };
        ConversionResult dxbcRes = await new DxbcConverter().ConvertAsync(dxbcVariant, ctx);
        Assert.True(dxbcRes.Success, dxbcRes.ErrorMessage);
        Assert.Contains("SV_Position", dxbcRes.Hlsl, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("cbuffer SmokeParams", dxbcRes.Hlsl, StringComparison.Ordinal);

        // 2. Combined GLSL ES 3.00 (VS + FS)
        byte[] glsl = await File.ReadAllBytesAsync(Path.Combine(fixtures!, "smoke_combined.glsl"));
        var glslConv = new GlslConverter(GraphicsBackend.Gles);
        ConversionResult vsRes = await glslConv.ConvertAsync(
            new ShaderProgramVariant { Stage = ShaderStage.Vertex, GraphicsApi = GraphicsBackend.Gles, GpuProgramTypeName = "GLES3", RawBlob = glsl }, ctx);
        ConversionResult fsRes = await glslConv.ConvertAsync(
            new ShaderProgramVariant { Stage = ShaderStage.Fragment, GraphicsApi = GraphicsBackend.Gles, GpuProgramTypeName = "GLES3", RawBlob = glsl }, ctx);

        Assert.True(vsRes.Success, vsRes.ErrorMessage);
        Assert.True(fsRes.Success, fsRes.ErrorMessage);
        Assert.Contains("SV_Position", vsRes.Hlsl, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("POSITION", vsRes.Hlsl, StringComparison.Ordinal);
        Assert.Contains("SmokeUniforms", vsRes.Hlsl, StringComparison.Ordinal);
        Assert.Contains("SV_Target0", fsRes.Hlsl, StringComparison.OrdinalIgnoreCase);

        // 3. Direct SPIR-V
        string spvPath = Path.Combine(fixtures!, "smoke_vs.spv");
        ExternalProcessResult val = await ExternalProcessRunner.RunAsync(options.SpirvValPath, [spvPath]);
        Assert.True(val.Succeeded, val.StdErr + val.ExceptionMessage);
        ExternalProcessResult cross = await ExternalProcessRunner.RunAsync(options.SpirvCrossPath, ["--hlsl", "--shader-model", "50", spvPath]);
        Assert.True(cross.Succeeded, cross.StdErr + cross.ExceptionMessage);
        Assert.Contains("SV_Position", cross.StdOut, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SmokeUniforms", cross.StdOut, StringComparison.Ordinal);
    }
}
