using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ShaderRipper.App.Views;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        LoadNotices();
    }

    private void LoadNotices()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "THIRD_PARTY_NOTICES.txt");
        if (File.Exists(path))
        {
            NoticesTextBox.Text = File.ReadAllText(path);
        }
        else
        {
            NoticesTextBox.Text = $"THIRD_PARTY_NOTICES.txt was not found at '{path}'.";
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}
