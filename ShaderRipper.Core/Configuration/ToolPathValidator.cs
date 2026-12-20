namespace ShaderRipper.Core.Configuration;

/// <summary>
/// Validation outcome for required external shader tools.
/// </summary>
public sealed record ToolValidationResult(
    bool SpirvCrossExists,
    string ResolvedSpirvCrossPath,
    bool GlslangExists,
    string ResolvedGlslangPath,
    IReadOnlyList<string> Warnings,
    bool DxbcCompilerExists = true,
    string ResolvedDxbcCompilerPath = "",
    bool SpirvValExists = true,
    string ResolvedSpirvValPath = "",
    string Rid = "",
    bool NativeToolsSupported = true)
{
    public bool AllToolsAvailable => SpirvCrossExists && GlslangExists && DxbcCompilerExists && SpirvValExists;
}

/// <summary>
/// Verifies whether external shader conversion tools can be located via <see cref="ToolLocator"/>.
/// </summary>
public static class ToolPathValidator
{
    public static ToolValidationResult Validate(
        AppSettings settings,
        string? baseDirectory = null,
        string? currentDirectory = null,
        string? pathEnvironment = null,
        string? ridOverride = null,
        bool? isWindowsOverride = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        ToolLocationResult dxbc = ToolLocator.Locate(ToolLocator.DxbcCompiler, settings.DxbcCompilerPath, baseDirectory, currentDirectory, pathEnvironment, ridOverride, isWindowsOverride);
        ToolLocationResult spirv = ToolLocator.Locate(ToolLocator.SpirvCross, settings.SpirvCrossPath, baseDirectory, currentDirectory, pathEnvironment, ridOverride, isWindowsOverride);
        ToolLocationResult glslang = ToolLocator.Locate(ToolLocator.GlslangValidator, settings.GlslangValidatorPath, baseDirectory, currentDirectory, pathEnvironment, ridOverride, isWindowsOverride);
        ToolLocationResult spirvVal = ToolLocator.Locate(ToolLocator.SpirvVal, settings.SpirvValPath, baseDirectory, currentDirectory, pathEnvironment, ridOverride, isWindowsOverride);

        bool spirvValOk = !settings.ValidateSpirv || spirvVal.Found;
        var warnings = new List<string>();

        if (!dxbc.NativeToolsSupported && (!dxbc.Found || !spirv.Found || !glslang.Found))
        {
            warnings.Add($"No native tools available for {dxbc.Rid}. Configure tool paths manually in Settings or on PATH; missing converters will degrade to disassembly stubs / unsupported.");
        }

        if (!dxbc.Found)
        {
            warnings.Add($"{dxbc.MissingReason} DXBC conversion will fall back to disassembly until configured in Settings.");
        }

        if (!spirv.Found)
        {
            warnings.Add($"{spirv.MissingReason} DXBC/Vulkan/GLSL conversion will fall back until configured in Settings.");
        }

        if (!glslang.Found)
        {
            warnings.Add($"{glslang.MissingReason} GLSL/GLES conversion will fail until configured in Settings.");
        }

        if (settings.ValidateSpirv && !spirvValOk)
        {
            warnings.Add($"{spirvVal.MissingReason} (optional SPIR-V validation enabled).");
        }

        return new ToolValidationResult(
            spirv.Found,
            spirv.ResolvedPath,
            glslang.Found,
            glslang.ResolvedPath,
            warnings,
            dxbc.Found,
            dxbc.ResolvedPath,
            spirvValOk,
            spirvVal.ResolvedPath,
            dxbc.Rid,
            dxbc.NativeToolsSupported);
    }
}
