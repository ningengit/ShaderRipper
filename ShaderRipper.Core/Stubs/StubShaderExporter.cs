using ShaderRipper.Core.Export;
using ShaderRipper.Core.Interfaces;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Stubs;

/// <summary>
/// Stage 1 stub exporter that writes reconstructed ShaderLab text to sanitized .shader paths.
/// </summary>
public sealed class StubShaderExporter : IShaderExporter
{
    public const string ReconstructionHeaderComment =
        "// Reconstructed by ShaderRipper - functionally equivalent, original names/comments are lost";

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
        int exported = 0;
        int failed = 0;

        for (int i = 0; i < shaderList.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ParsedShader shader = shaderList[i];
            progress?.Report(new LoadProgress(i + 1, shaderList.Count, $"Exporting {shader.Name}..."));

            try
            {
                string relativePath = ShaderPathSanitizer.ToSafeRelativeShaderPath(shader.Name);
                string fullPath = Path.Combine(outputDirectory, relativePath);
                string? parentDir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(parentDir))
                {
                    Directory.CreateDirectory(parentDir);
                }

                string content = EnsureHeaderComment(shader.ReconstructedShaderLab, shader.Name);
                await File.WriteAllTextAsync(fullPath, content, cancellationToken).ConfigureAwait(false);
                writtenFiles.Add(fullPath);
                exported++;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                errors.Add($"{shader.Name}: {ex.Message}");
            }
        }

        return new ExportSummary(exported, failed, writtenFiles, errors);
    }

    private static string EnsureHeaderComment(string shaderLabText, string shaderName)
    {
        if (string.IsNullOrWhiteSpace(shaderLabText))
        {
            return $"{ReconstructionHeaderComment}{Environment.NewLine}Shader \"{shaderName}\" {{}}{Environment.NewLine}";
        }

        if (shaderLabText.Contains(ReconstructionHeaderComment, StringComparison.Ordinal))
        {
            return shaderLabText;
        }

        return $"{ReconstructionHeaderComment}{Environment.NewLine}{shaderLabText}";
    }
}
