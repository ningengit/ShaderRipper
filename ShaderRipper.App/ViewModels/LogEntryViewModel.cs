using Avalonia.Media;
using ShaderRipper.Core.Logging;

namespace ShaderRipper.App.ViewModels;

public sealed class LogEntryViewModel
{
    public LogEntry Entry { get; }
    public string FormattedLine => Entry.FormattedLine;

    public IBrush LevelBrush => Entry.Level switch
    {
        LogLevel.Debug => Brushes.Gray,
        LogLevel.Warning => Brushes.Goldenrod,
        LogLevel.Error => Brushes.IndianRed,
        _ => Brushes.LightGray
    };

    public LogEntryViewModel(LogEntry entry)
    {
        Entry = entry;
    }
}
