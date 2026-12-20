using ShaderRipper.Core.Configuration;
using ShaderRipper.Core.Models;
using ShaderRipper.Core.Stubs;
using Xunit;

namespace ShaderRipper.Tests;

public sealed class StubExporterAndLoaderTests
{
    [Fact]
    public async Task FakeBundleLoader_ReturnsRepresentativeShadersAndReportsProgress()
    {
        var loader = new FakeBundleLoader();
        var reports = new List<LoadProgress>();
        var progress = new Progress<LoadProgress>(p => reports.Add(p));

        IReadOnlyList<ParsedShader> shaders = await loader.LoadAsync(["test.bundle"], progress);

        Assert.NotEmpty(shaders);
        Assert.Contains(shaders, s => s.Status == ShaderStatus.Ok);
        Assert.Contains(shaders, s => s.Status == ShaderStatus.Partial);
        Assert.Contains(shaders, s => s.Status == ShaderStatus.Failed);
        Assert.All(shaders, s => Assert.Contains(StubShaderExporter.ReconstructionHeaderComment, s.ReconstructedShaderLab));
    }

    [Fact]
    public async Task FakeBundleLoader_SupportsCancellation()
    {
        var loader = new FakeBundleLoader();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => loader.LoadAsync(["test.bundle"], cancellationToken: cts.Token));
    }

    [Fact]
    public async Task StubShaderExporter_WritesNestedShaderFilesWithHeaderComment()
    {
        var loader = new FakeBundleLoader();
        IReadOnlyList<ParsedShader> shaders = await loader.LoadAsync(["test.bundle"]);

        string tempOut = Path.Combine(Path.GetTempPath(), "ShaderRipperTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var exporter = new StubShaderExporter();
            ExportSummary summary = await exporter.ExportAsync(shaders, tempOut);

            Assert.Equal(shaders.Count, summary.ExportedCount);
            Assert.Equal(0, summary.FailedCount);
            Assert.Empty(summary.Errors);

            string expectedNested = Path.Combine(tempOut, "Custom", "WaterRipple.shader");
            Assert.True(File.Exists(expectedNested), $"Expected file '{expectedNested}' was not created.");
            string contents = await File.ReadAllTextAsync(expectedNested);
            Assert.StartsWith(StubShaderExporter.ReconstructionHeaderComment, contents);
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
    public void ToolPathValidator_FlagsMissingExecutables()
    {
        var settings = new AppSettings
        {
            SpirvCrossPath = "nonexistent/spirv-cross.exe",
            GlslangValidatorPath = "nonexistent/glslangValidator.exe"
        };

        ToolValidationResult result = ToolPathValidator.Validate(settings);

        Assert.False(result.SpirvCrossExists);
        Assert.False(result.GlslangExists);
        Assert.False(result.AllToolsAvailable);
        Assert.Equal(2, result.Warnings.Count);
    }

    [Fact]
    public void TestDataConfig_LoadsFromJsonWithoutHardcodedPaths()
    {
        TestDataConfig example = TestDataConfig.Load("testdata.example.json");
        Assert.Equal("tools/classdata.tpk", example.ClassDataTpkPath);
        Assert.Equal("tools/spirv-val.exe", example.SpirvValPath);

        TestDataConfig missing = TestDataConfig.Load("does_not_exist.json");
        Assert.Equal(string.Empty, missing.SampleBuildsPath);
        Assert.Empty(missing.GamePaths);
    }
}
