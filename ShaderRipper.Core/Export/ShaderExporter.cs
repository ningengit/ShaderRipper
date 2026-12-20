using System.Diagnostics;
using System.Globalization;
using System.Text;
using ShaderRipper.Core.Conversion;
using ShaderRipper.Core.Interfaces;
using ShaderRipper.Core.Logging;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Export;

/// <summary>
/// Exports reconstructed ShaderLab (.shader) files to sanitized paths, optionally converts
/// default pass variants in parallel, resolves name collisions, excludes failed shaders,
/// and emits export_report.txt.
/// </summary>
public sealed class ShaderExporter : IShaderExporter
{
    private readonly IShaderLabWriter _writer;
    private readonly ShaderConversionService? _conversionService;
    private readonly ShaderRipperLogger? _logger;

    public ShaderExporter(
        IShaderLabWriter? writer = null,
        ShaderRipperLogger? logger = null,
        ShaderConversionService? conversionService = null)
    {
        _writer = writer ?? new ShaderLabWriter();
        _logger = logger;
        _conversionService = conversionService;
    }

    public async Task<ExportSummary> ExportAsync(
        IEnumerable<ParsedShader> shaders,
        string outputDirectory,
        IProgress<LoadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(shaders);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);

        Directory.CreateDirectory(outputDirectory);

        var shaderList = shaders.ToList();
        var writtenFiles = new List<string>();
        var errors = new List<string>();
        var collisions = new List<string>();
        var usedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var canonicalDirs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var exportedEntries = new List<string>();
        var skippedEntries = new List<string>();
        var failedEntries = new List<string>();

        int exported = 0;
        int skipped = 0;
        int failed = 0;
        int convertedShaders = 0;
        int fallbackShaders = 0;
        int unsupportedShaders = 0;
        CacheStats? cacheStats = null;
        TimeSpan conversionElapsed = TimeSpan.Zero;

        if (_conversionService is not null)
        {
            List<ParsedShader> toConvert = shaderList
                .Where(s => s.Status is ShaderStatus.Ok or ShaderStatus.Partial &&
                            !string.Equals(s.ParseMode, "Fake", StringComparison.Ordinal))
                .ToList();

            if (toConvert.Count > 0)
            {
                _conversionService.ResetCacheStats();
                var sw = Stopwatch.StartNew();
                cacheStats = await _conversionService.ConvertShadersAsync(toConvert, progress, cancellationToken).ConfigureAwait(false);
                sw.Stop();
                conversionElapsed = sw.Elapsed;
                _logger?.Info(
                    "Export",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Converted passes for {toConvert.Count} shader(s) in {conversionElapsed.TotalSeconds:0.00}s (cache hits: {cacheStats.Hits}/{cacheStats.TotalLookups}, {cacheStats.HitRatePercent:0.0}%)."));
            }
        }

        for (int i = 0; i < shaderList.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ParsedShader shader = shaderList[i];
            progress?.Report(new LoadProgress(i + 1, shaderList.Count, $"Exporting {shader.Name}..."));

            if (shader.Status == ShaderStatus.Failed)
            {
                failed++;
                string reason = string.IsNullOrWhiteSpace(shader.FailureReason) ? "Parse failed" : shader.FailureReason!;
                string loc = !string.IsNullOrWhiteSpace(shader.FailingField)
                    ? $" ({shader.FailingField} @ {shader.FailingOffset}/{shader.ExpectedByteSize})"
                    : string.Empty;
                string entry = $"{shader.Name} [{shader.SourceFile}]{loc}: {reason}";
                errors.Add(entry);
                failedEntries.Add($"- {entry}");
                _logger?.Error("Export", $"Not exporting failed shader '{shader.Name}': {reason}");
                continue;
            }

            if (shader.Status is ShaderStatus.Skipped or ShaderStatus.Unsupported)
            {
                skipped++;
                string reason = string.IsNullOrWhiteSpace(shader.FailureReason) ? shader.Status.ToString() : shader.FailureReason!;
                skippedEntries.Add($"- [{shader.Status}] {shader.Name} [{shader.SourceFile}]: {reason}");
                _logger?.Info("Export", $"Skipped {shader.Status} shader '{shader.Name}': {reason}");
                continue;
            }

            try
            {
                string baseRelativePath = CanonicalizeDirectoryCasing(
                    ShaderPathSanitizer.ToSafeRelativeShaderPath(shader.Name),
                    canonicalDirs);
                string resolvedRelativePath = ResolveUniqueRelativePath(baseRelativePath, usedPaths, out bool collided);
                if (collided)
                {
                    string collisionMsg = $"Name collision for '{shader.Name}': '{baseRelativePath}' -> '{resolvedRelativePath}' (source: {shader.SourceFile})";
                    collisions.Add(collisionMsg);
                    _logger?.Warning("Export", collisionMsg);
                }

                string fullPath = Path.Combine(outputDirectory, resolvedRelativePath);
                string? parentDir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(parentDir))
                {
                    Directory.CreateDirectory(parentDir);
                }

                string content = GenerateContent(shader);
                shader.ReconstructedShaderLab = content;
                await File.WriteAllTextAsync(fullPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken).ConfigureAwait(false);
                writtenFiles.Add(fullPath);
                exported++;

                var (convLabel, convReason) = ClassifyShaderConversionOutcome(shader);
                if (convLabel == "converted") convertedShaders++;
                else if (convLabel == "fallback stub" || convLabel == "partial fallback") fallbackShaders++;
                else if (convLabel == "unsupported") unsupportedShaders++;

                string notes = $" [{convLabel}]";
                if (!string.IsNullOrWhiteSpace(convReason)) notes += $" ({convReason})";
                if (collided) notes += $" [renamed from {baseRelativePath}]";
                if (shader.Status == ShaderStatus.Partial) notes += " [PartialParse]";
                exportedEntries.Add($"- {shader.Name} -> {resolvedRelativePath}{notes} (source: {shader.SourceFile})");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                string err = $"{shader.Name}: {ex.Message}";
                errors.Add(err);
                failedEntries.Add($"- {shader.Name} [{shader.SourceFile}]: {ex.Message}");
                _logger?.Error("Export", err);
            }
        }

        string reportPath = Path.Combine(outputDirectory, "export_report.txt");
        string reportText = BuildExportReport(
            shaderList.Count,
            exported,
            skipped,
            failed,
            convertedShaders,
            fallbackShaders,
            unsupportedShaders,
            cacheStats,
            conversionElapsed,
            collisions,
            exportedEntries,
            skippedEntries,
            failedEntries);
        await File.WriteAllTextAsync(reportPath, reportText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken).ConfigureAwait(false);
        _logger?.Info("Export", $"Export report written to {reportPath}");

        return new ExportSummary(exported, failed, writtenFiles, errors, skipped, reportPath, collisions);
    }

    private static (string Label, string? Reason) ClassifyShaderConversionOutcome(ParsedShader shader)
    {
        var assembled = shader.SubShaders
            .SelectMany(s => s.Passes)
            .Where(p => string.Equals(p.PassType, "Pass", StringComparison.Ordinal) && p.AssembledPass is not null)
            .Select(p => p.AssembledPass!)
            .ToList();

        if (assembled.Count == 0)
        {
            return ("skeleton only", null);
        }

        int conv = assembled.Count(a => a.Outcome == PassAssemblyOutcome.Converted);
        int partial = assembled.Count(a => a.Outcome == PassAssemblyOutcome.PartialFallback);
        int stub = assembled.Count(a => a.Outcome == PassAssemblyOutcome.FallbackStub);
        int unsup = assembled.Count(a => a.Outcome == PassAssemblyOutcome.Unsupported);

        if (conv == assembled.Count)
        {
            return ("converted", $"{conv}/{assembled.Count} pass(es)");
        }

        string? firstReason = assembled
            .Select(a => a.FailureOrUnsupportedReason)
            .FirstOrDefault(r => !string.IsNullOrWhiteSpace(r));

        if (conv > 0 || partial > 0)
        {
            return ("partial fallback", $"{conv} converted, {partial} partial, {stub} stub, {unsup} unsupported" + (firstReason is not null ? $"; {firstReason}" : string.Empty));
        }

        if (unsup > 0 && stub == 0)
        {
            return ("unsupported", firstReason);
        }

        return ("fallback stub", firstReason);
    }

    private string GenerateContent(ParsedShader shader)
    {
        if (string.Equals(shader.ParseMode, "Fake", StringComparison.Ordinal) &&
            shader.SubShaders.Count == 0 &&
            string.IsNullOrWhiteSpace(shader.LegacyScript) &&
            !string.IsNullOrWhiteSpace(shader.ReconstructedShaderLab))
        {
            return EnsureHeaderComment(shader.ReconstructedShaderLab);
        }

        return EnsureHeaderComment(_writer.Write(shader));
    }

    private static string EnsureHeaderComment(string text)
    {
        if (text.StartsWith(ShaderLabWriter.ReconstructionHeaderComment, StringComparison.Ordinal))
        {
            return text;
        }
        return $"{ShaderLabWriter.ReconstructionHeaderComment}\n{text}";
    }

    private static string CanonicalizeDirectoryCasing(
        string relativePath,
        Dictionary<string, string> canonicalDirs)
    {
        string? dir = Path.GetDirectoryName(relativePath);
        if (string.IsNullOrEmpty(dir))
        {
            return relativePath;
        }

        string fileName = Path.GetFileName(relativePath);
        string[] segments = dir.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        string current = string.Empty;

        for (int i = 0; i < segments.Length; i++)
        {
            string seg = segments[i];
            string key = string.IsNullOrEmpty(current) ? seg : Path.Combine(current, seg);
            if (!canonicalDirs.TryGetValue(key, out string? canonical))
            {
                canonical = key;
                canonicalDirs[key] = canonical;
            }
            current = canonical;
        }

        return Path.Combine(current, fileName);
    }

    private static string ResolveUniqueRelativePath(string baseRelativePath, HashSet<string> usedPaths, out bool collided)
    {
        if (usedPaths.Add(baseRelativePath))
        {
            collided = false;
            return baseRelativePath;
        }

        collided = true;
        string? dir = Path.GetDirectoryName(baseRelativePath);
        string stem = Path.GetFileNameWithoutExtension(baseRelativePath);
        string ext = Path.GetExtension(baseRelativePath);

        int suffix = 2;
        while (true)
        {
            string candidateName = $"{stem}_{suffix}{ext}";
            string candidatePath = string.IsNullOrEmpty(dir) ? candidateName : Path.Combine(dir, candidateName);
            if (usedPaths.Add(candidatePath))
            {
                return candidatePath;
            }
            suffix++;
        }
    }

    private static string BuildExportReport(
        int total,
        int exported,
        int skipped,
        int failed,
        int convertedShaders,
        int fallbackShaders,
        int unsupportedShaders,
        CacheStats? cacheStats,
        TimeSpan conversionElapsed,
        List<string> collisions,
        List<string> exportedEntries,
        List<string> skippedEntries,
        List<string> failedEntries)
    {
        var sb = new StringBuilder();
        sb.AppendLine("ShaderRipper Export Report");
        sb.AppendLine("==========================");
        sb.AppendLine($"Timestamp: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"Total Selected: {total}");
        sb.AppendLine($"Exported: {exported}");
        sb.AppendLine($"  - Converted: {convertedShaders}");
        sb.AppendLine($"  - Partial / Fallback Stub: {fallbackShaders}");
        sb.AppendLine($"  - Unsupported: {unsupportedShaders}");
        sb.AppendLine($"Skipped / Unsupported: {skipped}");
        sb.AppendLine($"Failed (Not Exported): {failed}");
        sb.AppendLine($"Name Collisions: {collisions.Count}");
        if (cacheStats is not null)
        {
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"Conversion Time: {conversionElapsed.TotalSeconds:0.00}s | Cache Hits: {cacheStats.Hits}/{cacheStats.TotalLookups} ({cacheStats.HitRatePercent:0.0}%)"));
        }
        sb.AppendLine();

        sb.AppendLine("Exported Shaders");
        sb.AppendLine("----------------");
        if (exportedEntries.Count == 0)
        {
            sb.AppendLine("(none)");
        }
        else
        {
            foreach (string line in exportedEntries) sb.AppendLine(line);
        }
        sb.AppendLine();

        if (collisions.Count > 0)
        {
            sb.AppendLine("Name Collisions");
            sb.AppendLine("---------------");
            foreach (string c in collisions) sb.AppendLine($"- {c}");
            sb.AppendLine();
        }

        sb.AppendLine("Skipped / Unsupported Shaders (Not Exported)");
        sb.AppendLine("--------------------------------------------");
        if (skippedEntries.Count == 0)
        {
            sb.AppendLine("(none)");
        }
        else
        {
            foreach (string line in skippedEntries) sb.AppendLine(line);
        }
        sb.AppendLine();

        sb.AppendLine("Failed Shaders (Not Exported)");
        sb.AppendLine("-----------------------------");
        if (failedEntries.Count == 0)
        {
            sb.AppendLine("(none)");
        }
        else
        {
            foreach (string line in failedEntries) sb.AppendLine(line);
        }

        return sb.ToString();
    }
}
