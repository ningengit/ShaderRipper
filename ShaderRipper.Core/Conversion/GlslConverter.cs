using System.Globalization;
using System.Text;
using ShaderRipper.Core.Interfaces;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Conversion;

/// <summary>
/// Production GLSL/GLES converter: splits Unity's combined stage text, rewrites #version
/// deterministically for glslangValidator -G, and translates SPIR-V to HLSL via spirv-cross.
/// GLES 2.0 (#version 100) is reported as unsupported without invoking glslangValidator.
/// </summary>
public sealed class GlslConverter : IBackendConverter
{
    public const string GlslId = "glsl-glslang";
    public const string GlesId = "gles-glslang";
    public const string Version = "1.1.1";

    private readonly GraphicsBackend _targetBackend;

    public GlslConverter(GraphicsBackend targetBackend = GraphicsBackend.Glsl)
    {
        if (targetBackend is not GraphicsBackend.Glsl and not GraphicsBackend.Gles)
        {
            throw new ArgumentOutOfRangeException(nameof(targetBackend), targetBackend, "Expected Glsl or Gles.");
        }
        _targetBackend = targetBackend;
    }

    public string ConverterId => _targetBackend == GraphicsBackend.Gles ? GlesId : GlslId;
    public string ConverterVersion => Version;
    public GraphicsBackend Backend => _targetBackend;

    public bool CanConvert(ShaderProgramVariant variant) =>
        variant is not null &&
        variant.GraphicsApi == _targetBackend &&
        variant.RawBlob.Length > 0 &&
        !IsGles2Version100(variant);

    public static bool IsGles2Version100(ShaderProgramVariant variant)
    {
        if (variant.RawBlob.Length == 0)
        {
            return false;
        }

        if (variant.GpuProgramTypeName.Contains("GLES20", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string text = Encoding.UTF8.GetString(variant.RawBlob);
        if (TrySplitStageGlsl(text, variant.Stage, out string stageGlsl, out _))
        {
            return StartsWithVersion100(stageGlsl);
        }

        return StartsWithVersion100(text);
    }

    private static bool StartsWithVersion100(string glsl)
    {
        foreach (string rawLine in glsl.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }
            if (trimmed.StartsWith("#version ", StringComparison.Ordinal))
            {
                string[] parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                return parts.Length >= 2 && parts[1] == "100";
            }
            break;
        }
        return false;
    }

    private static bool HasDefaultFloatPrecision(string glsl) =>
        glsl.Contains("precision highp float;", StringComparison.Ordinal) ||
        glsl.Contains("precision mediump float;", StringComparison.Ordinal) ||
        glsl.Contains("precision lowp float;", StringComparison.Ordinal);

    public static string RewriteVersionForGlslang(string glsl, out string? rewriteNote) =>
        RewriteVersionForGlslang(glsl, ShaderStage.Vertex, out rewriteNote);

    public static string RewriteVersionForGlslang(string glsl, ShaderStage stage, out string? rewriteNote)
    {
        rewriteNote = null;
        if (string.IsNullOrEmpty(glsl))
        {
            return glsl;
        }

        string normalized = glsl.Replace("\r\n", "\n").Replace('\r', '\n');
        int firstNewline = normalized.IndexOf('\n');
        string firstLine = firstNewline >= 0 ? normalized[..firstNewline] : normalized;
        string rest = firstNewline >= 0 ? normalized[firstNewline..] : string.Empty;

        string trimmed = firstLine.Trim();
        if (!trimmed.StartsWith("#version ", StringComparison.Ordinal))
        {
            return glsl;
        }

        string[] parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int ver))
        {
            return glsl;
        }

        bool isEs = parts.Length >= 3 && string.Equals(parts[2], "es", StringComparison.OrdinalIgnoreCase);
        string firstLineReplaced = firstLine;

        if (isEs)
        {
            if (ver == 300)
            {
                const string replacement = "#version 310 es";
                rewriteNote = $"Rewrote '{trimmed}' -> '{replacement}' for glslangValidator -G";
                firstLineReplaced = replacement;
            }
            else if (ver == 100)
            {
                // Leave #version 100 (GLES2) as-is because attribute/varying/gl_FragColor/texture2D
                // require full syntax lowering rather than a safe version bump.
                return glsl;
            }
        }
        else if (ver is >= 130 and < 430)
        {
            bool needs430 = rest.Contains("location", StringComparison.Ordinal) &&
                            rest.Contains("uniform", StringComparison.Ordinal) &&
                            rest.Contains("layout(", StringComparison.Ordinal);
            if (needs430 || ver < 330)
            {
                string replacement = needs430 ? "#version 430" : "#version 330";
                rewriteNote = $"Rewrote '{trimmed}' -> '{replacement}' for glslangValidator -G";
                firstLineReplaced = replacement;
            }
        }

        if (isEs && stage == ShaderStage.Fragment && !HasDefaultFloatPrecision(normalized))
        {
            const string precisionLine = "\nprecision highp float;";
            string note = "Inserted missing 'precision highp float;' for GLSL ES fragment shader (explicit qualifiers still override).";
            rewriteNote = rewriteNote is null ? note : $"{rewriteNote}; {note}";
            return firstLineReplaced + precisionLine + rest;
        }

        return firstLineReplaced + rest;
    }

    public static bool TrySplitStageGlsl(
        string combinedSource,
        ShaderStage stage,
        out string stageGlsl,
        out string? error)
    {
        stageGlsl = string.Empty;
        if (string.IsNullOrWhiteSpace(combinedSource))
        {
            error = "GLSL payload is empty.";
            return false;
        }

        string targetMacro = stage switch
        {
            ShaderStage.Vertex => "VERTEX",
            ShaderStage.Fragment => "FRAGMENT",
            ShaderStage.Geometry => "GEOMETRY",
            ShaderStage.Hull => "HULL",
            ShaderStage.Domain => "DOMAIN",
            _ => "VERTEX"
        };

        string[] lines = combinedSource.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        string? topLevelVersion = null;
        string? insideStageVersion = null;
        var stageLines = new List<string>();

        int depth = 0;
        int capturingAtDepth = -1;
        bool sawAnyStageGuard = false;

        foreach (string rawLine in lines)
        {
            string trimmed = rawLine.Trim();

            if (capturingAtDepth < 0 && trimmed.StartsWith("#ifdef ", StringComparison.Ordinal))
            {
                string guard = trimmed[7..].Trim();
                if (IsStageGuard(guard))
                {
                    sawAnyStageGuard = true;
                    depth++;
                    if (string.Equals(guard, targetMacro, StringComparison.Ordinal))
                    {
                        capturingAtDepth = depth;
                    }
                    continue;
                }
            }

            if (trimmed.StartsWith("#if", StringComparison.Ordinal))
            {
                depth++;
                if (capturingAtDepth > 0 && depth > capturingAtDepth)
                {
                    stageLines.Add(rawLine);
                }
                continue;
            }

            if (trimmed.StartsWith("#endif", StringComparison.Ordinal))
            {
                if (capturingAtDepth > 0 && depth == capturingAtDepth)
                {
                    capturingAtDepth = -1;
                    depth--;
                    continue;
                }

                if (capturingAtDepth > 0 && depth > capturingAtDepth)
                {
                    stageLines.Add(rawLine);
                }

                if (depth > 0)
                {
                    depth--;
                }
                continue;
            }

            if (depth == 0 && trimmed.StartsWith("#version ", StringComparison.Ordinal))
            {
                topLevelVersion ??= trimmed;
                continue;
            }

            if (capturingAtDepth > 0)
            {
                if (trimmed.StartsWith("#version ", StringComparison.Ordinal))
                {
                    insideStageVersion ??= trimmed;
                    continue;
                }

                stageLines.Add(rawLine);
            }
        }

        if (!sawAnyStageGuard)
        {
            var normalized = new List<string>(lines.Length);
            string? foundVersion = null;
            foreach (string rawLine in lines)
            {
                string trimmed = rawLine.Trim();
                if (trimmed.StartsWith("#version ", StringComparison.Ordinal) && foundVersion is null)
                {
                    foundVersion = trimmed;
                    continue;
                }
                normalized.Add(rawLine);
            }

            var singleSb = new StringBuilder();
            if (foundVersion is not null)
            {
                singleSb.AppendLine(foundVersion);
            }
            singleSb.Append(string.Join(Environment.NewLine, normalized));
            stageGlsl = singleSb.ToString().Trim() + Environment.NewLine;
            error = null;
            return true;
        }

        if (stageLines.Count == 0)
        {
            error = $"Combined GLSL source does not contain a non-empty '#ifdef {targetMacro}' block.";
            return false;
        }

        string? effectiveVersion = insideStageVersion ?? topLevelVersion;
        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(effectiveVersion))
        {
            sb.AppendLine(effectiveVersion);
        }

        foreach (string line in stageLines)
        {
            sb.AppendLine(line);
        }

        stageGlsl = sb.ToString();
        error = null;
        return true;
    }

    public async Task<ConversionResult> ConvertAsync(
        ShaderProgramVariant variant,
        ConversionContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(variant);
        ArgumentNullException.ThrowIfNull(context);

        var warnings = new List<string>();
        string profile = SpirvConverter.DefaultProfile50(variant.Stage);
        string combined = Encoding.UTF8.GetString(variant.RawBlob);

        if (!TrySplitStageGlsl(combined, variant.Stage, out string stageGlsl, out string? splitErr))
        {
            return new ConversionResult(
                Hlsl: DxbcConverter.BuildDisassemblyStub(variant, combined, splitErr, null),
                Success: false,
                Warnings: warnings,
                RawDisassembly: combined,
                ErrorMessage: splitErr,
                SourceBackend: variant.GraphicsApi,
                Stage: variant.Stage,
                ShaderProfile: profile,
                Keywords: variant.Keywords,
                ConverterId: ConverterId,
                EntryPoint: "main");
        }

        if (StartsWithVersion100(stageGlsl))
        {
            const string reason = "GLES 2.0 (#version 100) is unsupported (requires attribute/varying/texture2D syntax lowering).";
            return new ConversionResult(
                Hlsl: UnsupportedBackendConverter.BuildStub(variant, reason, stageGlsl),
                Success: false,
                Warnings: [reason],
                RawDisassembly: stageGlsl,
                ErrorMessage: reason,
                SourceBackend: variant.GraphicsApi,
                Stage: variant.Stage,
                ShaderProfile: "unsupported",
                Keywords: variant.Keywords,
                UnsupportedReason: reason,
                ConverterId: ConverterId,
                EntryPoint: "main");
        }

        string glslangPath = context.Options.GlslangValidatorPath;
        if (string.IsNullOrWhiteSpace(glslangPath) || !File.Exists(glslangPath))
        {
            string err = $"glslangValidator.exe not found at '{glslangPath}'.";
            warnings.Add(err);
            return new ConversionResult(
                Hlsl: DxbcConverter.BuildDisassemblyStub(variant, stageGlsl, err, null),
                Success: false,
                Warnings: warnings,
                RawDisassembly: stageGlsl,
                ErrorMessage: err,
                SourceBackend: variant.GraphicsApi,
                Stage: variant.Stage,
                ShaderProfile: profile,
                Keywords: variant.Keywords,
                ConverterId: ConverterId,
                EntryPoint: "main");
        }

        string spirvCrossPath = context.Options.SpirvCrossPath;
        if (string.IsNullOrWhiteSpace(spirvCrossPath) || !File.Exists(spirvCrossPath))
        {
            string err = $"spirv-cross.exe not found at '{spirvCrossPath}'.";
            warnings.Add(err);
            return new ConversionResult(
                Hlsl: DxbcConverter.BuildDisassemblyStub(variant, stageGlsl, err, null),
                Success: false,
                Warnings: warnings,
                RawDisassembly: stageGlsl,
                ErrorMessage: err,
                SourceBackend: variant.GraphicsApi,
                Stage: variant.Stage,
                ShaderProfile: profile,
                Keywords: variant.Keywords,
                ConverterId: ConverterId,
                EntryPoint: "main");
        }

        stageGlsl = RewriteVersionForGlslang(stageGlsl, variant.Stage, out string? versionNote);
        if (versionNote is not null)
        {
            warnings.Add(versionNote);
        }

        string stageExt = variant.Stage switch
        {
            ShaderStage.Vertex => ".vert",
            ShaderStage.Fragment => ".frag",
            ShaderStage.Geometry => ".geom",
            ShaderStage.Hull => ".tesc",
            ShaderStage.Domain => ".tese",
            _ => ".vert"
        };

        string tempGlsl = context.CreateTempFilePath("glsl", stageExt);
        string tempSpv = context.CreateTempFilePath("glsl", ".spv");

        try
        {
            await File.WriteAllTextAsync(tempGlsl, stageGlsl, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken).ConfigureAwait(false);

            ExternalProcessResult glslang = await ExternalProcessRunner.RunAsync(
                glslangPath,
                ["-G", "--auto-map-bindings", "--auto-map-locations", "-o", tempSpv, tempGlsl],
                context.Options.ProcessTimeout,
                cancellationToken).ConfigureAwait(false);

            if (!glslang.Succeeded || !File.Exists(tempSpv))
            {
                string err = !string.IsNullOrWhiteSpace(glslang.ExceptionMessage)
                    ? glslang.ExceptionMessage
                    : CombineProcessOutput(glslang);
                string? unsupported = ClassifyUnsupportedGlslError(err);

                return new ConversionResult(
                    Hlsl: DxbcConverter.BuildDisassemblyStub(variant, stageGlsl, err, unsupported),
                    Success: false,
                    Warnings: warnings,
                    RawDisassembly: stageGlsl,
                    ErrorMessage: $"glslangValidator failed: {err}",
                    SourceBackend: variant.GraphicsApi,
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
                    : CombineProcessOutput(cross);
                string? unsupported = ClassifyUnsupportedGlslError(err);

                return new ConversionResult(
                    Hlsl: DxbcConverter.BuildDisassemblyStub(variant, stageGlsl, err, unsupported),
                    Success: false,
                    Warnings: warnings,
                    RawDisassembly: stageGlsl,
                    ErrorMessage: $"spirv-cross failed: {err}",
                    SourceBackend: variant.GraphicsApi,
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

            string entryPoint = DxbcConverter.ExtractHlslEntryPoint(hlsl) ?? "main";
            return new ConversionResult(
                Hlsl: hlsl,
                Success: true,
                Warnings: warnings,
                RawDisassembly: stageGlsl,
                ErrorMessage: null,
                SourceBackend: variant.GraphicsApi,
                Stage: variant.Stage,
                ShaderProfile: profile,
                Keywords: variant.Keywords,
                ConverterId: ConverterId,
                EntryPoint: entryPoint,
                UnresolvedSemanticsCount: semRes.UnresolvedCount);
        }
        finally
        {
            TryDeleteFile(tempGlsl);
            TryDeleteFile(tempSpv);
        }
    }

    private static string? ClassifyUnsupportedGlslError(string err)
    {
        if (err.Contains("GL_AMD_vertex_shader_layer", StringComparison.OrdinalIgnoreCase))
        {
            return "Requires unsupported GL extension GL_AMD_vertex_shader_layer.";
        }
        if (SpirvConverter.IsSm6MultiViewError(err))
        {
            return "SM 6.1+ MultiView (ViewIndex / SV_ViewID) is unsupported in SM 5.0.";
        }
        return null;
    }

    private static bool IsStageGuard(string macro) =>
        macro is "VERTEX" or "FRAGMENT" or "GEOMETRY" or "HULL" or "DOMAIN";

    private static string CombineProcessOutput(ExternalProcessResult res)
    {
        string text = string.Join(Environment.NewLine,
            new[] { res.StdErr?.Trim(), res.StdOut?.Trim() }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return string.IsNullOrWhiteSpace(text) ? $"exit code {res.ExitCode}" : text;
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
