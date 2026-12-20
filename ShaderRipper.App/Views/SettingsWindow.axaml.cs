using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ShaderRipper.App.ViewModels;

namespace ShaderRipper.App.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
    }

    private SettingsViewModel? ViewModel => DataContext as SettingsViewModel;

    private async void OnBrowseDxbcCompilerClick(object? sender, RoutedEventArgs e)
    {
        string? file = await PickExecutableAsync("Select dxbc_compiler");
        if (!string.IsNullOrWhiteSpace(file) && ViewModel is not null)
        {
            ViewModel.DxbcCompilerPath = file;
        }
    }

    private async void OnBrowseSpirvCrossClick(object? sender, RoutedEventArgs e)
    {
        string? file = await PickExecutableAsync("Select spirv-cross");
        if (!string.IsNullOrWhiteSpace(file) && ViewModel is not null)
        {
            ViewModel.SpirvCrossPath = file;
        }
    }

    private async void OnBrowseGlslangClick(object? sender, RoutedEventArgs e)
    {
        string? file = await PickExecutableAsync("Select glslangValidator");
        if (!string.IsNullOrWhiteSpace(file) && ViewModel is not null)
        {
            ViewModel.GlslangValidatorPath = file;
        }
    }

    private async void OnBrowseSpirvValClick(object? sender, RoutedEventArgs e)
    {
        string? file = await PickExecutableAsync("Select spirv-val");
        if (!string.IsNullOrWhiteSpace(file) && ViewModel is not null)
        {
            ViewModel.SpirvValPath = file;
        }
    }

    private async void OnBrowseClassDataTpkClick(object? sender, RoutedEventArgs e)
    {
        string? file = await PickFileAsync("Select classdata.tpk", "TypeTree Package", ["*.tpk", "*"]);
        if (!string.IsNullOrWhiteSpace(file) && ViewModel is not null)
        {
            ViewModel.ClassDataTpkPath = file;
        }
    }

    private async void OnBrowseCacheDirClick(object? sender, RoutedEventArgs e)
    {
        if (StorageProvider is null || ViewModel is null)
        {
            return;
        }

        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Conversion Cache Directory",
            AllowMultiple = false
        });

        string? dir = folders.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(dir))
        {
            ViewModel.CacheDirectory = dir;
        }
    }

    private Task<string?> PickExecutableAsync(string title) =>
        PickFileAsync(title, "Executable", OperatingSystem.IsWindows() ? ["*.exe", "*"] : ["*"]);

    private async Task<string?> PickFileAsync(string title, string filterName, string[] patterns)
    {
        if (StorageProvider is null)
        {
            return null;
        }

        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(filterName) { Patterns = patterns }
            ]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        ViewModel?.ApplyAndSave();
        Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close(false);
    }
}
