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
    string ResolvedSpirvValPath = "")
{
    public bool AllToolsAvailable => SpirvCrossExists && GlslangExists && DxbcCompilerExists && SpirvValExists;
}

/// <summary>
/// Verifies whether configured external executables exist on disk.
/// </summary>
public static class ToolPathValidator
{
    public static ToolValidationResult Validate(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string resolvedDxbcCompiler = AppSettings.ResolvePath(settings.DxbcCompilerPath);
        string resolvedSpirvCross = AppSettings.ResolvePath(settings.SpirvCrossPath);
        string resolvedGlslang = AppSettings.ResolvePath(settings.GlslangValidatorPath);
        string resolvedSpirvVal = AppSettings.ResolvePath(settings.SpirvValPath);

        bool dxbcExists = !string.IsNullOrEmpty(resolvedDxbcCompiler) && File.Exists(resolvedDxbcCompiler);
        bool spirvExists = !string.IsNullOrEmpty(resolvedSpirvCross) && File.Exists(resolvedSpirvCross);
        bool glslangExists = !string.IsNullOrEmpty(resolvedGlslang) && File.Exists(resolvedGlslang);
        bool spirvValExists = !settings.ValidateSpirv || (!string.IsNullOrEmpty(resolvedSpirvVal) && File.Exists(resolvedSpirvVal));

        var warnings = new List<string>();
        if (!dxbcExists)
        {
            warnings.Add($"dxbc_compiler.exe not found at '{resolvedDxbcCompiler}'. DXBC conversion will fall back to disassembly until configured in Settings.");
        }

        if (!spirvExists)
        {
            warnings.Add($"spirv-cross.exe not found at '{resolvedSpirvCross}'. DXBC/Vulkan/GLSL conversion will fall back until configured in Settings.");
        }

        if (!glslangExists)
        {
            warnings.Add($"glslangValidator.exe not found at '{resolvedGlslang}'. GLSL/GLES conversion will fail until configured in Settings.");
        }

        if (settings.ValidateSpirv && !spirvValExists)
        {
            warnings.Add($"spirv-val.exe not found at '{resolvedSpirvVal}' (optional SPIR-V validation enabled).");
        }

        return new ToolValidationResult(
            spirvExists,
            resolvedSpirvCross,
            glslangExists,
            resolvedGlslang,
            warnings,
            dxbcExists,
            resolvedDxbcCompiler,
            spirvValExists,
            resolvedSpirvVal);
    }
}
