using System.Text;
using ShaderRipper.Core.Configuration;
using ShaderRipper.Core.Export;
using ShaderRipper.Core.Loading;
using ShaderRipper.Core.Logging;
using ShaderRipper.Core.Models;
using Xunit;

namespace ShaderRipper.Tests;

public sealed class BundleLoaderRobustnessTests
{
    [Fact]
    public async Task LoadAsync_PathWithSpacesParenthesesAndApostrophe_LoadsFromRootDataAndSingleFile()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"SR_{Guid.NewGuid():N}");
        string gameRoot = Path.Combine(tempRoot, "Game (x86)'s Test Build");
        string dataDir = Path.Combine(gameRoot, "MyGame_Data");
        Directory.CreateDirectory(dataDir);

        try
        {
            byte[] shaderBytes = ShaderParserSelfCheckTests.BuildMinimalUnity53ShaderObject();
            byte[] assetsBytes = BundleAndClassDatabaseTests.BuildUnity53AssetsFile(shaderBytes, includeTypeTree: true);
            string assetsPath = Path.Combine(dataDir, "resources.assets");
            await File.WriteAllBytesAsync(assetsPath, assetsBytes);

            var loader = new BundleLoader(classDataTpkPath: string.Empty);

            // Also verify FileShare.ReadWrite while another process/stream holds the file open.
            using var lockStream = new FileStream(assetsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            IReadOnlyList<ParsedShader> fromRoot = await loader.LoadAsync([gameRoot]);
            IReadOnlyList<ParsedShader> fromDataDir = await loader.LoadAsync([dataDir]);
            IReadOnlyList<ParsedShader> fromFile = await loader.LoadAsync([assetsPath]);

            foreach (IReadOnlyList<ParsedShader> set in new[] { fromRoot, fromDataDir, fromFile })
            {
                ParsedShader shader = Assert.Single(set);
                Assert.Equal(ShaderStatus.Ok, shader.Status);
                Assert.Equal("Custom/HandFixture", shader.Name);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LoadDetailedAsync_FolderWithGarbageNonUnityFilesAndCorruptBundle_LoadsValidFileWithoutAborting()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SR_Garbage_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            await File.WriteAllBytesAsync(Path.Combine(tempDir, "GameAssembly.dll"), Encoding.ASCII.GetBytes("MZ\x90\x00" + new string('A', 64)));
            await File.WriteAllBytesAsync(Path.Combine(tempDir, "launcher.exe"), Encoding.ASCII.GetBytes("MZ\x90\x00" + new string('B', 64)));
            await File.WriteAllTextAsync(Path.Combine(tempDir, "config.json"), "{\"hello\":\"world\",\"version\":1}");
            await File.WriteAllBytesAsync(Path.Combine(tempDir, "sharedassets0.assets.resS"), new byte[128]);
            await File.WriteAllBytesAsync(Path.Combine(tempDir, "random_garbage.bin"), new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18 });
            await File.WriteAllBytesAsync(Path.Combine(tempDir, "corrupt_bundle.bin"), Encoding.ASCII.GetBytes("UnityFS\0corrupt_payload_here_123456"));

            byte[] shaderBytes = ShaderParserSelfCheckTests.BuildMinimalUnity53ShaderObject();
            byte[] assetsBytes = BundleAndClassDatabaseTests.BuildUnity53AssetsFile(shaderBytes, includeTypeTree: true);
            // Extensionless file — must be discovered by signature sniffing, not file extension.
            await File.WriteAllBytesAsync(Path.Combine(tempDir, "custom_asset_no_ext"), assetsBytes);

            var logger = new ShaderRipperLogger(Path.Combine(tempDir, "test.log"));
            var loader = new BundleLoader(logger, classDataTpkPath: string.Empty);

            IReadOnlyList<LoadedFileReport> reports = await loader.LoadDetailedAsync([tempDir]);

            // Valid extensionless asset file parsed cleanly.
            LoadedFileReport? validReport = reports.FirstOrDefault(r => r.FilePath.EndsWith("custom_asset_no_ext", StringComparison.Ordinal));
            Assert.NotNull(validReport);
            ParsedShader parsed = Assert.Single(validReport!.Shaders);
            Assert.Equal(ShaderStatus.Ok, parsed.Status);
            Assert.Equal("Custom/HandFixture", parsed.Name);

            // Corrupt UnityFS bundle isolated to its own error report without aborting the batch.
            LoadedFileReport? corruptReport = reports.FirstOrDefault(r => r.FilePath.EndsWith("corrupt_bundle.bin", StringComparison.Ordinal));
            Assert.NotNull(corruptReport);
            Assert.False(string.IsNullOrWhiteSpace(corruptReport!.Error));

            // Non-Unity files must NOT appear as error reports.
            Assert.DoesNotContain(reports, r =>
                r.FilePath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                r.FilePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                r.FilePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                r.FilePath.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) ||
                r.FilePath.EndsWith("random_garbage.bin", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [SkippableFact]
    public async Task ScanAndExport_ConfiguredGamePaths_ParsesAndExportsShaders()
    {
        TestDataConfig cfg = TestDataConfig.Load();
        var existingPaths = cfg.GamePaths.Where(p => Directory.Exists(p) || File.Exists(p)).ToList();
        Skip.If(existingPaths.Count == 0, "No configured gamePaths entries exist on this machine.");

        string tpkPath = AppSettings.ResolvePath(cfg.ClassDataTpkPath);
        Skip.IfNot(File.Exists(tpkPath), $"classdata.tpk not found at '{tpkPath}'.");

        var loader = new BundleLoader(classDataTpkPath: tpkPath);
        var exporter = new ShaderExporter(new ShaderLabWriter());

        foreach (string gamePath in existingPaths)
        {
            IReadOnlyList<LoadedFileReport> reports = await loader.LoadDetailedAsync([gamePath]);
            List<ParsedShader> shaders = reports.SelectMany(r => r.Shaders).ToList();

            Assert.NotEmpty(shaders);
            Assert.Equal(0, shaders.Count(s => s.Status == ShaderStatus.Failed));
            Assert.All(reports, r => Assert.Null(r.Error));

            string exportDir = Path.Combine(Path.GetTempPath(), $"SR_GameExport_{Guid.NewGuid():N}");
            try
            {
                ExportSummary summary = await exporter.ExportAsync(shaders, exportDir);
                Assert.True(summary.ExportedCount > 0);
                Assert.Equal(0, summary.FailedCount);
                Assert.NotNull(summary.ReportPath);
                Assert.True(File.Exists(summary.ReportPath!));
            }
            finally
            {
                if (Directory.Exists(exportDir))
                {
                    Directory.Delete(exportDir, recursive: true);
                }
            }
        }
    }
}
