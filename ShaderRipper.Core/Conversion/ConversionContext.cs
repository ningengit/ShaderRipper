using ShaderRipper.Core.Logging;

namespace ShaderRipper.Core.Conversion;

/// <summary>
/// Runtime context passed to <see cref="Interfaces.IBackendConverter"/> instances for a conversion call.
/// </summary>
public sealed record ConversionContext(
    ConversionOptions Options,
    string TempDirectory,
    ShaderRipperLogger? Logger = null)
{
    public string CreateTempFilePath(string prefix, string extension)
    {
        string dir = string.IsNullOrWhiteSpace(TempDirectory) ? Path.GetTempPath() : TempDirectory;
        Directory.CreateDirectory(dir);
        string ext = extension.StartsWith('.') ? extension : "." + extension;
        return Path.Combine(dir, $"{prefix}_{Guid.NewGuid():N}{ext}");
    }

    public static ConversionContext CreateDefault(ConversionOptions? options = null, ShaderRipperLogger? logger = null)
    {
        ConversionOptions opts = options ?? new ConversionOptions();
        return new ConversionContext(opts, Path.Combine(Path.GetTempPath(), "ShaderRipper", "adhoc"), logger);
    }
}
