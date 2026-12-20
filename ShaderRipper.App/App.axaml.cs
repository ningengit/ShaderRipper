using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ShaderRipper.App.ViewModels;
using ShaderRipper.App.Views;
using ShaderRipper.Core.Configuration;
using ShaderRipper.Core.Conversion;
using ShaderRipper.Core.Export;
using ShaderRipper.Core.Loading;
using ShaderRipper.Core.Logging;
using ShaderRipper.Core.Stubs;

namespace ShaderRipper.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settings = AppSettings.Load();
            var logger = new ShaderRipperLogger();
            ToolLocator.EnsureBundledToolsExecutable(logger);
            var realLoader = new BundleLoader(logger);
            var demoLoader = new FakeBundleLoader();
            var conversionService = ShaderConversionService.FromAppSettings(settings, logger);
            var writer = new ShaderLabWriter();
            var exporter = new ShaderExporter(writer, logger, conversionService);
            var viewModel = new MainWindowViewModel(realLoader, demoLoader, exporter, logger, conversionService, writer, settings);

            desktop.MainWindow = new MainWindow
            {
                DataContext = viewModel
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
