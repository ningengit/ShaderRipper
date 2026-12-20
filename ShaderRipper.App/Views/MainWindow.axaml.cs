using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ShaderRipper.App.ViewModels;

namespace ShaderRipper.App.Views;

public partial class MainWindow : Window
{
    private static readonly IBrush NormalDropBrush = SolidColorBrush.Parse("#3B4252");
    private static readonly IBrush ActiveDropBrush = SolidColorBrush.Parse("#3B82F6");

    public MainWindow()
    {
        InitializeComponent();

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (e.Data.Contains(DataFormats.Files))
        {
            e.DragEffects = DragDropEffects.Copy;
            DropZoneBorder.BorderBrush = ActiveDropBrush;
        }
        else
        {
            e.DragEffects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        DropZoneBorder.BorderBrush = NormalDropBrush;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        DropZoneBorder.BorderBrush = NormalDropBrush;

        if (ViewModel is null || !e.Data.Contains(DataFormats.Files))
        {
            return;
        }

        IEnumerable<IStorageItem>? items = e.Data.GetFiles();
        if (items is null)
        {
            return;
        }

        List<string> paths = items
            .Select(TryResolveLocalPath)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Cast<string>()
            .ToList();

        if (paths.Count > 0)
        {
            await ViewModel.LoadPathsAsync(paths);
        }
    }

    private async void OnOpenFilesClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null || StorageProvider is null)
        {
            return;
        }

        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open Unity AssetBundles or Serialized Files",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("Unity Assets & Bundles")
                {
                    Patterns = ["*.bundle", "*.unity3d", "*.assets", "*.resS", "CAB-*", "*.*"]
                }
            ]
        });

        List<string> paths = files
            .Select(TryResolveLocalPath)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>()
            .ToList();

        if (paths.Count > 0)
        {
            await ViewModel.LoadPathsAsync(paths);
        }
    }

    private async void OnOpenFolderClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null || StorageProvider is null)
        {
            return;
        }

        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Open Unity Build or Asset Folder",
            AllowMultiple = false
        });

        List<string> paths = folders
            .Select(TryResolveLocalPath)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>()
            .ToList();

        if (paths.Count > 0)
        {
            await ViewModel.LoadPathsAsync(paths);
        }
    }

    private static string? TryResolveLocalPath(IStorageItem item)
    {
        string? local = item.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(local))
        {
            return local;
        }

        Uri? uri = item.Path;
        if (uri is { IsFile: true })
        {
            return Uri.UnescapeDataString(uri.LocalPath);
        }

        return null;
    }

    private async void OnExportSelectedClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        string? folder = await PickExportFolderAsync();
        if (!string.IsNullOrWhiteSpace(folder))
        {
            await ViewModel.ExportSelectedAsync(folder);
        }
    }

    private async void OnExportAllClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        string? folder = await PickExportFolderAsync();
        if (!string.IsNullOrWhiteSpace(folder))
        {
            await ViewModel.ExportAllAsync(folder);
        }
    }

    private async Task<string?> PickExportFolderAsync()
    {
        if (StorageProvider is null)
        {
            return null;
        }

        IStorageFolder? suggested = null;
        if (!string.IsNullOrWhiteSpace(ViewModel?.Settings.LastExportDirectory) &&
            Directory.Exists(ViewModel.Settings.LastExportDirectory))
        {
            suggested = await StorageProvider.TryGetFolderFromPathAsync(ViewModel.Settings.LastExportDirectory);
        }

        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Output Folder for Exported .shader Files",
            AllowMultiple = false,
            SuggestedStartLocation = suggested
        });

        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    private async void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        var settingsVm = new SettingsViewModel(ViewModel.Settings, ViewModel.ConversionService);
        var dialog = new SettingsWindow
        {
            DataContext = settingsVm
        };

        bool? saved = await dialog.ShowDialog<bool?>(this);
        if (saved == true)
        {
            ViewModel.RefreshToolValidation(ViewModel.Settings);
        }
    }

    private async void OnAboutClick(object? sender, RoutedEventArgs e)
    {
        var dialog = new AboutWindow();
        await dialog.ShowDialog(this);
    }
}
