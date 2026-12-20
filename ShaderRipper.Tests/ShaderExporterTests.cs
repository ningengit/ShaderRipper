using ShaderRipper.Core.Export;
using ShaderRipper.Core.Logging;
using ShaderRipper.Core.Models;
using Xunit;

namespace ShaderRipper.Tests;

public sealed class ShaderExporterTests
{
    [Fact]
    public async Task ExportAsync_HandlesNameCollisionsWithSuffixesAndLogs()
    {
        var logger = new ShaderRipperLogger();
        var logEntries = new List<LogEntry>();
        logger.EntryLogged += logEntries.Add;

        var shaders = new List<ParsedShader>
        {
            new()
            {
                Name = "Custom/Duplicate",
                SourceFile = "buildA/resources.assets",
                Status = ShaderStatus.Ok
            },
            new()
            {
                Name = "custom/duplicate",
                SourceFile = "buildB/resources.assets",
                Status = ShaderStatus.Ok
            },
            new()
            {
                Name = "Custom/Duplicate",
                SourceFile = "buildC/resources.assets",
                Status = ShaderStatus.Ok
            }
        };

        string tempOut = Path.Combine(Path.GetTempPath(), "ShaderRipperExportTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var exporter = new ShaderExporter(new ShaderLabWriter(), logger);
            ExportSummary summary = await exporter.ExportAsync(shaders, tempOut);

            Assert.Equal(3, summary.ExportedCount);
            Assert.Equal(0, summary.FailedCount);
            Assert.Equal(0, summary.SkippedCount);
            Assert.NotNull(summary.Collisions);
            Assert.Equal(2, summary.Collisions!.Count);

            string first = Path.Combine(tempOut, "Custom", "Duplicate.shader");
            string second = Path.Combine(tempOut, "Custom", "duplicate_2.shader");
            string third = Path.Combine(tempOut, "Custom", "Duplicate_3.shader");

            Assert.True(File.Exists(first));
            Assert.True(File.Exists(second));
            Assert.True(File.Exists(third));
            Assert.Contains(logEntries, e => e.Level == LogLevel.Warning && e.Message.Contains("Name collision"));

            Assert.NotNull(summary.ReportPath);
            string report = await File.ReadAllTextAsync(summary.ReportPath!);
            Assert.Contains("Name Collisions: 2", report);
            Assert.Contains("Custom/Duplicate", report);
        }
        finally
        {
            if (Directory.Exists(tempOut))
            {
                Directory.Delete(tempOut, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ExportAsync_ExcludesFailedSkippedAndUnsupportedAndWritesReport()
    {
        var shaders = new List<ParsedShader>
        {
            new()
            {
                Name = "Custom/GoodShader",
                SourceFile = "good.assets",
                Status = ShaderStatus.Ok
            },
            new()
            {
                Name = "Custom/PartialShader",
                SourceFile = "partial.assets",
                Status = ShaderStatus.Partial,
                Warnings = ["No code in one entry"]
            },
            new()
            {
                Name = "Shader_99",
                SourceFile = "empty.assets",
                Status = ShaderStatus.Skipped,
                FailureReason = "Skipped (empty object)"
            },
            new()
            {
                Name = "Custom/FutureShader",
                SourceFile = "future.assets",
                Status = ShaderStatus.Unsupported,
                FailureReason = "Unsupported Unity version (pre-release): 7000.0.0a1"
            },
            new()
            {
                Name = "Custom/BrokenShader",
                SourceFile = "broken.assets",
                Status = ShaderStatus.Failed,
                FailingField = "Shader.EndOfObject",
                FailingOffset = 100,
                ExpectedByteSize = 128,
                FailureReason = "Byte-size mismatch"
            }
        };

        string tempOut = Path.Combine(Path.GetTempPath(), "ShaderRipperExportTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var exporter = new ShaderExporter(new ShaderLabWriter());
            ExportSummary summary = await exporter.ExportAsync(shaders, tempOut);

            Assert.Equal(2, summary.ExportedCount);
            Assert.Equal(2, summary.SkippedCount);
            Assert.Equal(1, summary.FailedCount);
            Assert.Single(summary.Errors);

            Assert.True(File.Exists(Path.Combine(tempOut, "Custom", "GoodShader.shader")));
            Assert.True(File.Exists(Path.Combine(tempOut, "Custom", "PartialShader.shader")));
            Assert.False(File.Exists(Path.Combine(tempOut, "Custom", "BrokenShader.shader")));
            Assert.False(File.Exists(Path.Combine(tempOut, "Custom", "FutureShader.shader")));
            Assert.False(File.Exists(Path.Combine(tempOut, "Shader_99.shader")));

            string goodContent = await File.ReadAllTextAsync(Path.Combine(tempOut, "Custom", "GoodShader.shader"));
            Assert.StartsWith(ShaderLabWriter.ReconstructionHeaderComment, goodContent);

            Assert.NotNull(summary.ReportPath);
            Assert.True(File.Exists(summary.ReportPath!));
            string report = await File.ReadAllTextAsync(summary.ReportPath!);
            Assert.Contains("Exported: 2", report);
            Assert.Contains("Skipped / Unsupported: 2", report);
            Assert.Contains("Failed (Not Exported): 1", report);
            Assert.Contains("Custom/BrokenShader", report);
            Assert.Contains("Byte-size mismatch", report);
            Assert.Contains("Custom/FutureShader", report);
            Assert.Contains("Shader_99", report);
        }
        finally
        {
            if (Directory.Exists(tempOut))
            {
                Directory.Delete(tempOut, recursive: true);
            }
        }
    }
}
