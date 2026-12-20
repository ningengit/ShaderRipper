namespace ShaderRipper.Core.Conversion;

/// <summary>
/// Creates and owns a per-run temporary directory for external shader compiler artifacts,
/// guaranteeing best-effort cleanup on dispose, cancellation, or process exit.
/// </summary>
public sealed class ConversionTempScope : IDisposable
{
    private readonly object _gate = new();
    private bool _disposed;

    public string DirectoryPath { get; }

    public ConversionTempScope(string? rootDirectory = null)
    {
        string baseRoot = string.IsNullOrWhiteSpace(rootDirectory)
            ? Path.Combine(Path.GetTempPath(), "ShaderRipper")
            : rootDirectory;

        DirectoryPath = Path.Combine(baseRoot, $"run_{Environment.ProcessId}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(DirectoryPath);
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    public string CreateFilePath(string prefix, string extension)
    {
        string ext = extension.StartsWith('.') ? extension : "." + extension;
        string name = $"{prefix}_{Guid.NewGuid():N}{ext}";
        return Path.Combine(DirectoryPath, name);
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        CleanupDirectory();
    }

    private void CleanupDirectory()
    {
        try
        {
            if (Directory.Exists(DirectoryPath))
            {
                Directory.Delete(DirectoryPath, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup; never throw during Dispose or ProcessExit.
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
        }

        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        CleanupDirectory();
    }
}
