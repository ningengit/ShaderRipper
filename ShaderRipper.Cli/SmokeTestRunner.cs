using System.Text;
using ShaderRipper.Core.Configuration;
using ShaderRipper.Core.Conversion;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Cli;

/// <summary>
/// Runs end-to-end native toolchain smoke tests against original fixtures under
/// <c>tests/fixtures/</c> without requiring Unity data or testdata.json.
/// </summary>
internal static class SmokeTestRunner
{
    public static async Task<int> RunAsync(string fixturesDir)
    {
        if (!Directory.Exists(fixturesDir))
        {
            Console.Error.WriteLine($"FAIL: Fixtures directory not found: '{fixturesDir}'");
            return 1;
        }

        string dxbcPath = Path.Combine(fixturesDir, "smoke_vs.dxbc");
        string spvPath = Path.Combine(fixturesDir, "smoke_vs.spv");
        string glslPath = Path.Combine(fixturesDir, "smoke_combined.glsl");

        var settings = new AppSettings { ValidateSpirv = true };
        ToolValidationResult validation = ToolPathValidator.Validate(settings);
        Console.WriteLine($"Smoke test RID={validation.Rid} | dxbc_compiler={validation.DxbcCompilerExists} | spirv-cross={validation.SpirvCrossExists} | glslang={validation.GlslangExists} | spirv-val={validation.SpirvValExists}");

        var options = ConversionOptions.FromAppSettings(settings);
        using var tempScope = new ConversionTempScope();
        var ctx = new ConversionContext(options, tempScope.DirectoryPath);

        int failures = 0;

        // 1. DXBC route (stripped RDEF -> dxbc_compiler --logical -> spirv-val -> spirv-cross -> semantic + name restoration)
        try
        {
            byte[] dxbcBytes = await File.ReadAllBytesAsync(dxbcPath);
            var paramsTable = new ShaderProgramParameters(
                VectorParams: [],
                MatrixParams: [],
                TextureParams: [],
                BufferParams: [],
                ConstantBuffers:
                [
                    new ShaderConstantBuffer(
                        "SmokeParams", 0, 80, false,
                        MatrixParams: [new ShaderMatrixParam("_Mvp", 0, 0, 1, 0, 4)],
                        VectorParams: [new ShaderVectorParam("_Tint", 0, 64, 1, 0, 4)],
                        StructParams: [])
                ],
                ConstantBufferBindings: [new ShaderConstantBufferBinding("SmokeParams", 0, 0, 1)],
                UavParams: [],
                Samplers: []);

            var variant = new ShaderProgramVariant
            {
                Stage = ShaderStage.Vertex,
                GraphicsApi = GraphicsBackend.Dxbc,
                GpuProgramTypeName = "DX11VertexSM40",
                RawBlob = dxbcBytes,
                Parameters = paramsTable
            };

            var converter = new DxbcConverter();
            ConversionResult res = await converter.ConvertAsync(variant, ctx);
            if (!res.Success)
            {
                Console.Error.WriteLine($"FAIL [DXBC]: {res.ErrorMessage}");
                failures++;
            }
            else if (!res.Hlsl.Contains("SV_Position", StringComparison.OrdinalIgnoreCase) ||
                     !res.Hlsl.Contains("cbuffer SmokeParams", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("FAIL [DXBC]: Missing expected SV_Position or 'cbuffer SmokeParams' in HLSL output.");
                failures++;
            }
            else
            {
                Console.WriteLine("PASS [DXBC]: stripped DXBC -> logical SPIR-V -> HLSL (SV_Position + cbuffer SmokeParams)");
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL [DXBC]: {ex.Message}");
            failures++;
        }

        // 2. Direct SPIR-V fixture (spirv-val + spirv-cross --hlsl --shader-model 50)
        try
        {
            if (string.IsNullOrEmpty(options.SpirvValPath) || string.IsNullOrEmpty(options.SpirvCrossPath))
            {
                Console.Error.WriteLine("FAIL [SPIR-V]: spirv-val or spirv-cross not found.");
                failures++;
            }
            else
            {
                ExternalProcessResult val = await ExternalProcessRunner.RunAsync(options.SpirvValPath, [spvPath]);
                if (!val.Succeeded)
                {
                    Console.Error.WriteLine($"FAIL [SPIR-V]: spirv-val failed: {val.StdErr} {val.ExceptionMessage}");
                    failures++;
                }
                else
                {
                    ExternalProcessResult cross = await ExternalProcessRunner.RunAsync(
                        options.SpirvCrossPath,
                        ["--hlsl", "--shader-model", "50", spvPath]);
                    if (!cross.Succeeded)
                    {
                        Console.Error.WriteLine($"FAIL [SPIR-V]: spirv-cross failed: {cross.StdErr} {cross.ExceptionMessage}");
                        failures++;
                    }
                    else if (!cross.StdOut.Contains("SV_Position", StringComparison.OrdinalIgnoreCase) ||
                             !cross.StdOut.Contains("SmokeUniforms", StringComparison.Ordinal))
                    {
                        Console.Error.WriteLine("FAIL [SPIR-V]: Missing expected SV_Position or SmokeUniforms in HLSL output.");
                        failures++;
                    }
                    else
                    {
                        Console.WriteLine("PASS [SPIR-V]: spirv-val + spirv-cross -> HLSL (SV_Position + SmokeUniforms)");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL [SPIR-V]: {ex.Message}");
            failures++;
        }

        // 3. Combined GLSL ES 3.00 route (stage split + precision insert + glslangValidator + spirv-val + spirv-cross + semantic restoration)
        try
        {
            byte[] glslBytes = await File.ReadAllBytesAsync(glslPath);
            var glslConverter = new GlslConverter(GraphicsBackend.Gles);

            var vsVariant = new ShaderProgramVariant
            {
                Stage = ShaderStage.Vertex,
                GraphicsApi = GraphicsBackend.Gles,
                GpuProgramTypeName = "GLES3",
                RawBlob = glslBytes
            };
            var fsVariant = new ShaderProgramVariant
            {
                Stage = ShaderStage.Fragment,
                GraphicsApi = GraphicsBackend.Gles,
                GpuProgramTypeName = "GLES3",
                RawBlob = glslBytes
            };

            ConversionResult vsRes = await glslConverter.ConvertAsync(vsVariant, ctx);
            ConversionResult fsRes = await glslConverter.ConvertAsync(fsVariant, ctx);

            if (!vsRes.Success || !fsRes.Success)
            {
                Console.Error.WriteLine($"FAIL [GLSL]: VS={vsRes.Success} ({vsRes.ErrorMessage}) | FS={fsRes.Success} ({fsRes.ErrorMessage})");
                failures++;
            }
            else if (!vsRes.Hlsl.Contains("SV_Position", StringComparison.OrdinalIgnoreCase) ||
                     !vsRes.Hlsl.Contains("POSITION", StringComparison.Ordinal) ||
                     !vsRes.Hlsl.Contains("SmokeUniforms", StringComparison.Ordinal) ||
                     !fsRes.Hlsl.Contains("SV_Target0", StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine("FAIL [GLSL]: Missing expected SV_Position/POSITION/SmokeUniforms/SV_Target0 in HLSL output.");
                failures++;
            }
            else
            {
                Console.WriteLine("PASS [GLSL]: combined ES 3.0 -> glslang + spirv-val + spirv-cross -> HLSL (SV_Position + POSITION + SmokeUniforms + SV_Target0)");
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL [GLSL]: {ex.Message}");
            failures++;
        }

        return failures == 0 ? 0 : 1;
    }
}
