using System.Runtime.InteropServices;
using ShaderRipper.Core.Configuration;
using ShaderRipper.Core.Conversion;
using ShaderRipper.Core.Export;
using ShaderRipper.Core.Models;
using Xunit;

namespace ShaderRipper.Tests;

public sealed class Stage6aTests
{
    [Fact]
    public void ToolLocator_MapsRidsAndNativeSupport()
    {
        Assert.Equal("win-x64", ToolLocator.GetCurrentRid(OSPlatform.Windows, Architecture.X64));
        Assert.Equal("linux-x64", ToolLocator.GetCurrentRid(OSPlatform.Linux, Architecture.X64));
        Assert.Equal("osx-arm64", ToolLocator.GetCurrentRid(OSPlatform.OSX, Architecture.Arm64));
        Assert.Equal("osx-x64", ToolLocator.GetCurrentRid(OSPlatform.OSX, Architecture.X64));
        Assert.Equal("win-arm64", ToolLocator.GetCurrentRid(OSPlatform.Windows, Architecture.Arm64));
        Assert.Equal("linux-arm64", ToolLocator.GetCurrentRid(OSPlatform.Linux, Architecture.Arm64));

        Assert.True(ToolLocator.IsNativeToolRidSupported("win-x64"));
        Assert.True(ToolLocator.IsNativeToolRidSupported("linux-x64"));
        Assert.True(ToolLocator.IsNativeToolRidSupported("osx-arm64"));
        Assert.True(ToolLocator.IsNativeToolRidSupported("osx-x64"));
        Assert.False(ToolLocator.IsNativeToolRidSupported("win-arm64"));
        Assert.False(ToolLocator.IsNativeToolRidSupported("linux-arm64"));
    }

    [Fact]
    public void ToolLocator_AppliesExeSuffixOnlyOnWindows()
    {
        Assert.Equal("spirv-cross.exe", ToolLocator.GetExecutableName("spirv-cross", isWindowsOverride: true));
        Assert.Equal("spirv-cross.exe", ToolLocator.GetExecutableName("spirv-cross.exe", isWindowsOverride: true));
        Assert.Equal("spirv-cross", ToolLocator.GetExecutableName("spirv-cross", isWindowsOverride: false));
        Assert.Equal("spirv-cross", ToolLocator.GetExecutableName("spirv-cross.exe", isWindowsOverride: false));
    }

    [Fact]
    public void ToolLocator_FollowsExactSearchOrder_RidThenToolsThenSettingsThenPath()
    {
        string temp = Path.Combine(Path.GetTempPath(), "ShaderRipperToolLocator_" + Guid.NewGuid().ToString("N"));
        try
        {
            string baseDir = Path.Combine(temp, "app");
            string ridDir = Path.Combine(baseDir, "tools", "linux-x64");
            string flatDir = Path.Combine(baseDir, "tools");
            string settingsDir = Path.Combine(temp, "custom");
            string pathDir = Path.Combine(temp, "bin");
            Directory.CreateDirectory(ridDir);
            Directory.CreateDirectory(flatDir);
            Directory.CreateDirectory(settingsDir);
            Directory.CreateDirectory(pathDir);

            string ridTool = Path.Combine(ridDir, "spirv-cross");
            string flatTool = Path.Combine(flatDir, "spirv-cross");
            string settingsTool = Path.Combine(settingsDir, "my-spirv-cross");
            string pathTool = Path.Combine(pathDir, "spirv-cross");

            File.WriteAllText(pathTool, "path");
            ToolLocationResult r4 = ToolLocator.Locate("spirv-cross", settingsTool, baseDir, baseDir, pathDir, "linux-x64", isWindowsOverride: false);
            Assert.True(r4.Found);
            Assert.Equal("PATH", r4.Source);
            Assert.Equal(Path.GetFullPath(pathTool), r4.ResolvedPath);

            File.WriteAllText(settingsTool, "settings");
            ToolLocationResult r3 = ToolLocator.Locate("spirv-cross", settingsTool, baseDir, baseDir, pathDir, "linux-x64", isWindowsOverride: false);
            Assert.True(r3.Found);
            Assert.Equal("Settings", r3.Source);
            Assert.Equal(Path.GetFullPath(settingsTool), r3.ResolvedPath);

            File.WriteAllText(flatTool, "flat");
            ToolLocationResult r2 = ToolLocator.Locate("spirv-cross", settingsTool, baseDir, baseDir, pathDir, "linux-x64", isWindowsOverride: false);
            Assert.True(r2.Found);
            Assert.Equal("tools", r2.Source);
            Assert.Equal(Path.GetFullPath(flatTool), r2.ResolvedPath);

            File.WriteAllText(ridTool, "rid");
            ToolLocationResult r1 = ToolLocator.Locate("spirv-cross", settingsTool, baseDir, baseDir, pathDir, "linux-x64", isWindowsOverride: false);
            Assert.True(r1.Found);
            Assert.Equal("tools/linux-x64", r1.Source);
            Assert.Equal(Path.GetFullPath(ridTool), r1.ResolvedPath);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public void ToolLocator_ReportsUnsupportedRidWithoutCrashing()
    {
        string temp = Path.Combine(Path.GetTempPath(), "ShaderRipperToolUnsupported_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            ToolLocationResult loc = ToolLocator.Locate(
                ToolLocator.DxbcCompiler,
                settingsPath: string.Empty,
                baseDirectory: temp,
                currentDirectory: temp,
                pathEnvironment: string.Empty,
                ridOverride: "linux-arm64",
                isWindowsOverride: false);

            Assert.False(loc.Found);
            Assert.False(loc.NativeToolsSupported);
            Assert.Contains("No native tools available for linux-arm64", loc.MissingReason);

            ToolValidationResult val = ToolPathValidator.Validate(
                new AppSettings(),
                baseDirectory: temp,
                currentDirectory: temp,
                pathEnvironment: string.Empty,
                ridOverride: "win-arm64",
                isWindowsOverride: true);

            Assert.False(val.NativeToolsSupported);
            Assert.Contains(val.Warnings, w => w.Contains("No native tools available for win-arm64"));
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public void ExternalProcessRunner_FormatLaunchError_IncludesQuarantineHintOnlyOnMacOs()
    {
        var ex = new UnauthorizedAccessException("Permission denied");
        string macMsg = ExternalProcessRunner.FormatLaunchError("/Applications/ShaderRipper/tools/osx-arm64/spirv-cross", ex, isMacOs: true);
        Assert.Contains("xattr -d com.apple.quarantine", macMsg);

        string linuxMsg = ExternalProcessRunner.FormatLaunchError("/opt/shaderripper/tools/linux-x64/spirv-cross", ex, isMacOs: false);
        Assert.DoesNotContain("xattr -d com.apple.quarantine", linuxMsg);
    }

    [Theory]
    [InlineData("CON", "_CON.shader")]
    [InlineData("NUL.txt", "_NUL.txt.shader")]
    [InlineData("COM1.shader", "_COM1.shader")]
    [InlineData("LPT9.old", "_LPT9.old.shader")]
    public void ShaderPathSanitizer_EscapesWindowsReservedNamesWithOrWithoutExtension(string input, string expected)
    {
        Assert.Equal(expected, ShaderPathSanitizer.ToSafeRelativeShaderPath(input));
    }

    [Fact]
    public void ShaderPathSanitizer_SanitizesAllWindowsInvalidCharsControlCharsAndTrailingDotsSpaces()
    {
        string input = "A<B>C:D\"E|F?G*H/I\x01J . ";
        string result = ShaderPathSanitizer.ToSafeRelativeShaderPath(input);
        Assert.Equal(Path.Combine("A_B_C_D_E_F_G_H", "I_J.shader"), result);
    }

    [Fact]
    public async Task ShaderExporter_NormalizesDirectoryCasingAndDetectsCaseInsensitiveCollisions()
    {
        var shaders = new List<ParsedShader>
        {
            new() { Name = "Custom/Foo", SourceFile = "a.assets", Status = ShaderStatus.Ok },
            new() { Name = "custom/foo", SourceFile = "b.assets", Status = ShaderStatus.Ok },
            new() { Name = "CUSTOM/Bar", SourceFile = "c.assets", Status = ShaderStatus.Ok }
        };

        string tempOut = Path.Combine(Path.GetTempPath(), "ShaderRipperCaseExport_" + Guid.NewGuid().ToString("N"));
        try
        {
            var exporter = new ShaderExporter(new ShaderLabWriter());
            ExportSummary summary = await exporter.ExportAsync(shaders, tempOut);

            Assert.Equal(3, summary.ExportedCount);
            Assert.NotNull(summary.Collisions);
            Assert.Single(summary.Collisions!);

            string[] dirs = Directory.GetDirectories(tempOut);
            Assert.Single(dirs);
            Assert.Equal("Custom", Path.GetFileName(dirs[0]));
            Assert.Equal(3, Directory.GetFiles(dirs[0], "*.shader").Length);
        }
        finally
        {
            if (Directory.Exists(tempOut)) Directory.Delete(tempOut, recursive: true);
        }
    }

    [Fact]
    public void AppSettings_SpecialFolderHelpers_ReturnRootedNonEmptyPaths()
    {
        Assert.True(Path.IsPathRooted(AppSettings.GetLocalDataRoot()));
        Assert.True(Path.IsPathRooted(AppSettings.GetConfigRoot()));
        Assert.True(Path.IsPathRooted(AppSettings.GetDefaultCacheDirectory()));
        Assert.True(Path.IsPathRooted(AppSettings.GetDefaultLogDirectory()));
        Assert.True(Path.IsPathRooted(AppSettings.GetSettingsFilePath()));
    }
}
