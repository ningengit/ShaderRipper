using ShaderRipper.Core.Configuration;

namespace ShaderRipper.Core.Logging;

public enum LogLevel
{
    Debug,
    Info,
    Warning,
    Error
}

public sealed record LogEntry(
    DateTime Timestamp,
    LogLevel Level,
    string Category,
    string Message)
{
    public string FormattedLine => $"[{Timestamp:HH:mm:ss}] [{Level}] [{Category}] {Message}";
}

/// <summary>
/// Thread-safe structured logger that buffers entries in memory, notifies UI subscribers,
/// and appends lines to a log file under the application directory.
/// </summary>
public sealed class ShaderRipperLogger
{
    private readonly object _sync = new();
    private readonly List<LogEntry> _entries = new();

    public string LogFilePath { get; }

    public event Action<LogEntry>? EntryLogged;

    public ShaderRipperLogger(string? logFilePath = null)
    {
        LogFilePath = logFilePath ?? Path.Combine(AppSettings.GetDefaultLogDirectory(), "shaderripper.log");
    }

    public IReadOnlyList<LogEntry> GetEntries()
    {
        lock (_sync)
        {
            return _entries.ToArray();
        }
    }

    public void Debug(string category, string message) => Log(LogLevel.Debug, category, message);
    public void Info(string category, string message) => Log(LogLevel.Info, category, message);
    public void Warning(string category, string message) => Log(LogLevel.Warning, category, message);
    public void Error(string category, string message) => Log(LogLevel.Error, category, message);

    public void Log(LogLevel level, string category, string message)
    {
        var entry = new LogEntry(DateTime.Now, level, category, message);
        lock (_sync)
        {
            _entries.Add(entry);
            TryAppendToFile(entry.FormattedLine);
        }

        EntryLogged?.Invoke(entry);
    }

    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
        }
    }

    private void TryAppendToFile(string line)
    {
        try
        {
            string? dir = Path.GetDirectoryName(LogFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.AppendAllText(LogFilePath, line + Environment.NewLine);
        }
        catch
        {
            // Logging to disk must never crash the application.
        }
    }
}
