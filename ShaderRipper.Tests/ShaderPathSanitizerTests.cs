using ShaderRipper.Core.Export;
using Xunit;

namespace ShaderRipper.Tests;

public sealed class ShaderPathSanitizerTests
{
    [Fact]
    public void PreservesNestedShaderPathAsFolders()
    {
        string result = ShaderPathSanitizer.ToSafeRelativeShaderPath("Custom/Effects/MyShader");
        Assert.Equal(Path.Combine("Custom", "Effects", "MyShader.shader"), result);
    }

    [Fact]
    public void SanitizesInvalidCharactersAndTraversalSegments()
    {
        string result = ShaderPathSanitizer.ToSafeRelativeShaderPath("../Hidden/Bad:Name*Test?");
        Assert.Equal(Path.Combine("Hidden", "Bad_Name_Test_.shader"), result);
    }

    [Fact]
    public void EscapesWindowsReservedDeviceNames()
    {
        string result = ShaderPathSanitizer.ToSafeRelativeShaderPath("Folder/CON");
        Assert.Equal(Path.Combine("Folder", "_CON.shader"), result);
    }

    [Fact]
    public void HandlesEmptyOrWhitespaceNames()
    {
        Assert.Equal("UnnamedShader.shader", ShaderPathSanitizer.ToSafeRelativeShaderPath("   "));
    }
}
