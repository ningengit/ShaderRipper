using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ShaderRipper.Core.Configuration;
using ShaderRipper.Core.Conversion;
using ShaderRipper.Core.Export;
using ShaderRipper.Core.Interfaces;
using ShaderRipper.Core.Loading;
using ShaderRipper.Core.Logging;
using ShaderRipper.Core.Models;

namespace ShaderRipper.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly IBundleLoader _bundleLoader;
    private readonly IBundleLoader _demoLoader;
    private readonly IShaderExporter _shaderExporter;
    private readonly ShaderRipperLogger _logger;
    private readonly ShaderConversionService? _conversionService;
    private readonly ShaderLabWriter _shaderLabWriter;
    private CancellationTokenSource? _activeCts;
    private CancellationTokenSource? _variantConvertCts;
    private CancellationTokenSource? _shaderPreviewCts;

    public AppSettings Settings { get; private set; }
    public ShaderConversionService? ConversionService => _conversionService;

    public ObservableCollection<ShaderItemViewModel> AllShaders { get; } = new();
    public ObservableCollection<ShaderItemViewModel> FilteredShaders { get; } = new();
    public ObservableCollection<LogEntryViewModel> LogEntries { get; } = new();

    [ObservableProperty]
    private bool _hasAttemptedLoad;

    [ObservableProperty]
    private bool _hasLoadedShaders;

    [ObservableProperty]
    private bool _hasLoadBanner;

    [ObservableProperty]
    private bool _loadBannerIsError;

    [ObservableProperty]
    private string _loadBannerMessage = string.Empty;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private ShaderItemViewModel? _selectedShader;

    [ObservableProperty]
    private ProgramVariantViewModel? _selectedVariant;

    [ObservableProperty]
    private int _selectedTabIndex;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private double _progressValue;

    [ObservableProperty]
    private double _progressMax = 100;

    [ObservableProperty]
    private bool _progressIsIndeterminate;

    [ObservableProperty]
    private string _statusMessage = "Ready. Drop Unity bundles, .assets files, or build folders to begin.";

    [ObservableProperty]
    private bool _hasToolWarning;

    [ObservableProperty]
    private string _toolWarningMessage = string.Empty;

    [ObservableProperty]
    private ReadabilityMode _selectedReadabilityMode = ReadabilityMode.Conservative;

    public IReadOnlyList<ReadabilityMode> ReadabilityModes { get; } =
    [
        ReadabilityMode.Off,
        ReadabilityMode.Conservative,
        ReadabilityMode.Readable
    ];

    public string LogFilePath => _logger.LogFilePath;

    public MainWindowViewModel(
        IBundleLoader bundleLoader,
        IBundleLoader demoLoader,
        IShaderExporter shaderExporter,
        ShaderRipperLogger logger,
        ShaderConversionService? conversionService = null,
        ShaderLabWriter? shaderLabWriter = null,
        AppSettings? initialSettings = null)
    {
        _bundleLoader = bundleLoader;
        _demoLoader = demoLoader;
        _shaderExporter = shaderExporter;
        _logger = logger;
        _conversionService = conversionService;
        _shaderLabWriter = shaderLabWriter ?? new ShaderLabWriter();

        _logger.EntryLogged += OnLogEntryAdded;

        Settings = initialSettings ?? AppSettings.Load();
        RefreshToolValidation(Settings);
        _logger.Info("Startup", "ShaderRipper initialized (Stage 5a end-to-end conversion, caching, stage assembly & ShaderLab export).");
    }

    partial void OnSearchQueryChanged(string value)
    {
        ApplyFilter();
    }

    partial void OnSelectedShaderChanged(ShaderItemViewModel? value)
    {
        SelectedVariant = value?.Variants.FirstOrDefault();
        _ = EnsureShaderPreviewConvertedAsync(value);
    }

    partial void OnSelectedVariantChanged(ProgramVariantViewModel? value)
    {
        _ = EnsureVariantConvertedAsync(value);
    }

    private async Task EnsureShaderPreviewConvertedAsync(ShaderItemViewModel? shaderVm)
    {
        _shaderPreviewCts?.Cancel();
        _shaderPreviewCts?.Dispose();
        _shaderPreviewCts = null;

        if (_conversionService is null ||
            shaderVm is null ||
            shaderVm.Status is not (ShaderStatus.Ok or ShaderStatus.Partial) ||
            string.Equals(shaderVm.Model.ParseMode, "Fake", StringComparison.Ordinal))
        {
            return;
        }

        bool needsAssembly = shaderVm.Model.SubShaders
            .SelectMany(s => s.Passes)
            .Any(p => string.Equals(p.PassType, "Pass", StringComparison.Ordinal) &&
                      p.Variants.Count > 0 &&
                      p.AssembledPass is null);
        if (!needsAssembly)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _shaderPreviewCts = cts;
        shaderVm.IsConvertingShaderLab = true;

        try
        {
            await Task.Run(async () =>
            {
                await _conversionService.ConvertShadersAsync([shaderVm.Model], null, cts.Token).ConfigureAwait(false);
                shaderVm.Model.ReconstructedShaderLab = _shaderLabWriter.Write(shaderVm.Model);
            }, cts.Token);

            if (!cts.IsCancellationRequested)
            {
                Dispatcher.UIThread.Post(shaderVm.RefreshShaderLabFromModel);
            }
        }
        catch (OperationCanceledException)
        {
            // User switched shader selection.
        }
        catch (Exception ex)
        {
            _logger.Error("Preview", $"ShaderLab preview conversion failed for '{shaderVm.Name}': {ex.Message}");
        }
        finally
        {
            Dispatcher.UIThread.Post(() => shaderVm.IsConvertingShaderLab = false);
            if (ReferenceEquals(_shaderPreviewCts, cts))
            {
                _shaderPreviewCts = null;
            }
            cts.Dispose();
        }
    }

    private async Task EnsureVariantConvertedAsync(ProgramVariantViewModel? variantVm)
    {
        _variantConvertCts?.Cancel();
        _variantConvertCts?.Dispose();
        _variantConvertCts = null;

        if (_conversionService is null || variantVm is null || variantVm.IsConverted)
        {
            return;
        }

        if (variantVm.Model.RawBlob.Length == 0)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _variantConvertCts = cts;
        variantVm.IsConverting = true;

        try
        {
            await Task.Run(
                () => _conversionService.ConvertVariantAsync(variantVm.Model, null, cts.Token),
                cts.Token);

            if (!cts.IsCancellationRequested)
            {
                Dispatcher.UIThread.Post(variantVm.RefreshFromModel);
            }
        }
        catch (OperationCanceledException)
        {
            // User switched variant selection.
        }
        catch (Exception ex)
        {
            _logger.Error("Convert", $"Variant conversion failed: {ex.Message}");
        }
        finally
        {
            Dispatcher.UIThread.Post(() => variantVm.IsConverting = false);
            if (ReferenceEquals(_variantConvertCts, cts))
            {
                _variantConvertCts = null;
            }
            cts.Dispose();
        }
    }

    partial void OnSelectedReadabilityModeChanged(ReadabilityMode value)
    {
        if (Settings is null)
        {
            return;
        }
        Settings.ReadabilityMode = value.ToString();
        _conversionService?.UpdateOptions(ConversionOptions.FromAppSettings(Settings));
    }

    public void RefreshToolValidation(AppSettings settings)
    {
        Settings = settings;
        if (Enum.TryParse(settings.ReadabilityMode, ignoreCase: true, out ReadabilityMode rm))
        {
            SelectedReadabilityMode = rm;
        }
        if (_bundleLoader is BundleLoader realLoader)
        {
            realLoader.SetClassDataTpkPath(settings.ClassDataTpkPath);
        }

        _conversionService?.UpdateOptions(ConversionOptions.FromAppSettings(settings));

        ToolValidationResult validation = ToolPathValidator.Validate(settings);
        HasToolWarning = !validation.AllToolsAvailable;
        ToolWarningMessage = string.Join(" ", validation.Warnings);

        if (HasToolWarning)
        {
            foreach (string w in validation.Warnings)
            {
                _logger.Warning("Tools", w);
            }
        }
        else
        {
            _logger.Info("Tools", $"Verified tools: dxbc_compiler='{validation.ResolvedDxbcCompilerPath}', spirv-cross='{validation.ResolvedSpirvCrossPath}', glslangValidator='{validation.ResolvedGlslangPath}'.");
        }
    }

    public Task LoadPathsAsync(IEnumerable<string> paths) => LoadWithLoaderAsync(_bundleLoader, paths);

    [RelayCommand]
    private Task LoadSampleDataAsync() => LoadWithLoaderAsync(_demoLoader, ["demo_shaders.bundle"]);

    private async Task LoadWithLoaderAsync(IBundleLoader loader, IEnumerable<string> paths)
    {
        var inputList = paths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (inputList.Count == 0 || IsBusy)
        {
            return;
        }

        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();
        CancellationToken ct = _activeCts.Token;

        IsBusy = true;
        HasAttemptedLoad = true;
        HasLoadBanner = false;
        LoadBannerIsError = false;
        LoadBannerMessage = string.Empty;
        ProgressIsIndeterminate = false;
        ProgressValue = 0;
        ProgressMax = 100;
        StatusMessage = $"Loading {inputList.Count} input(s)...";
        _logger.Info("Loader", $"Loading inputs: {string.Join(", ", inputList)}");

        var progress = new Progress<LoadProgress>(p =>
        {
            ProgressMax = Math.Max(1, p.Total);
            ProgressValue = p.Completed;
            StatusMessage = p.Message;
        });

        try
        {
            IReadOnlyList<LoadedFileReport>? detailedReports = null;
            IReadOnlyList<ParsedShader> loaded;

            if (loader is BundleLoader realBundleLoader)
            {
                detailedReports = await Task.Run(
                    () => realBundleLoader.LoadDetailedAsync(inputList, progress, ct),
                    ct);
                loaded = detailedReports.SelectMany(r => r.Shaders).ToList();
                LogPerFileSummary(detailedReports);
            }
            else
            {
                loaded = await Task.Run(
                    () => loader.LoadAsync(inputList, progress, ct),
                    ct);
            }

            AllShaders.Clear();
            foreach (ParsedShader shader in loaded)
            {
                AllShaders.Add(new ShaderItemViewModel(shader));
            }

            HasLoadedShaders = AllShaders.Count > 0;
            ApplyFilter();
            SelectedShader = FilteredShaders.FirstOrDefault();

            int okCount = AllShaders.Count(s => s.Status == ShaderStatus.Ok);
            int partialCount = AllShaders.Count(s => s.Status == ShaderStatus.Partial);
            int skippedCount = AllShaders.Count(s => s.Status == ShaderStatus.Skipped);
            int unsupportedCount = AllShaders.Count(s => s.Status == ShaderStatus.Unsupported);
            int failCount = AllShaders.Count(s => s.Status == ShaderStatus.Failed);
            int fileErrorCount = detailedReports?.Count(r => !string.IsNullOrWhiteSpace(r.Error)) ?? 0;
            int unsupportedContainerCount = detailedReports?.Count(r => !string.IsNullOrWhiteSpace(r.UnsupportedContainerReason)) ?? 0;

            var extraParts = new List<string>();
            if (partialCount > 0) extraParts.Add($"{partialCount} partial");
            if (skippedCount > 0) extraParts.Add($"{skippedCount} skipped");
            if (unsupportedCount > 0) extraParts.Add($"{unsupportedCount} unsupported");
            if (fileErrorCount > 0) extraParts.Add($"{fileErrorCount} file error(s)");

            string summary = extraParts.Count > 0
                ? $"Loaded {AllShaders.Count} shader(s) ({okCount} OK, {string.Join(", ", extraParts)}, {failCount} failed)."
                : $"Loaded {AllShaders.Count} shader(s) ({okCount} OK, {failCount} failed).";

            if (AllShaders.Count == 0)
            {
                string emptyMsg = BuildEmptyLoadMessage(inputList, detailedReports);
                StatusMessage = emptyMsg;
                HasLoadBanner = true;
                LoadBannerIsError = fileErrorCount > 0 || unsupportedContainerCount > 0;
                LoadBannerMessage = emptyMsg;
                SelectedTabIndex = 2; // Log tab
                _logger.Warning("Loader", emptyMsg);
            }
            else
            {
                StatusMessage = summary;
                if (fileErrorCount > 0 || failCount > 0 || (okCount == 0 && unsupportedCount > 0))
                {
                    HasLoadBanner = true;
                    LoadBannerIsError = failCount > 0 || fileErrorCount > 0;
                    LoadBannerMessage = summary + " See the Log tab for per-file details.";
                }
                if (okCount == 0 && partialCount == 0)
                {
                    SelectedTabIndex = 2;
                }
                _logger.Info("Loader", $"{summary} Source inputs: {inputList.Count}.");
            }
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Load canceled.";
            HasLoadBanner = true;
            LoadBannerIsError = false;
            LoadBannerMessage = "Load operation was canceled by user.";
            _logger.Warning("Loader", "Loading operation canceled by user.");
        }
        catch (Exception ex)
        {
            StatusMessage = $"Load failed: {ex.Message}";
            HasLoadBanner = true;
            LoadBannerIsError = true;
            LoadBannerMessage = $"Failed to open input: {ex.Message}";
            SelectedTabIndex = 2;
            _logger.Error("Loader", $"Load failed: {ex}");
        }
        finally
        {
            IsBusy = false;
            _activeCts?.Dispose();
            _activeCts = null;
        }
    }

    public async Task ExportSelectedAsync(string outputDirectory)
    {
        List<ParsedShader> selected = AllShaders
            .Where(s => s.IsSelected)
            .Select(s => s.Model)
            .ToList();

        await ExportInternalAsync(selected, outputDirectory, "selected");
    }

    public async Task ExportAllAsync(string outputDirectory)
    {
        List<ParsedShader> all = AllShaders
            .Select(s => s.Model)
            .ToList();

        await ExportInternalAsync(all, outputDirectory, "all");
    }

    private async Task ExportInternalAsync(List<ParsedShader> shaders, string outputDirectory, string scopeLabel)
    {
        if (shaders.Count == 0)
        {
            StatusMessage = $"No {scopeLabel} shaders to export.";
            _logger.Warning("Export", StatusMessage);
            return;
        }

        if (IsBusy)
        {
            return;
        }

        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();
        CancellationToken ct = _activeCts.Token;

        IsBusy = true;
        ProgressIsIndeterminate = false;
        ProgressValue = 0;
        ProgressMax = shaders.Count;
        StatusMessage = $"Exporting {shaders.Count} shader(s)...";
        _logger.Info("Export", $"Exporting {shaders.Count} {scopeLabel} shader(s) to '{outputDirectory}'.");

        Settings.LastExportDirectory = outputDirectory;
        Settings.Save();

        var progress = new Progress<LoadProgress>(p =>
        {
            ProgressMax = Math.Max(1, p.Total);
            ProgressValue = p.Completed;
            StatusMessage = p.Message;
        });

        try
        {
            ExportSummary summary = await Task.Run(
                () => _shaderExporter.ExportAsync(shaders, outputDirectory, progress, ct),
                ct);

            foreach (string file in summary.WrittenFiles)
            {
                _logger.Info("Export", $"Wrote {file}");
            }

            if (summary.Collisions is not null)
            {
                foreach (string collision in summary.Collisions)
                {
                    _logger.Warning("Export", collision);
                }
            }

            if (!string.IsNullOrWhiteSpace(summary.ReportPath))
            {
                _logger.Info("Export", $"Wrote export report: {summary.ReportPath}");
            }

            foreach (string error in summary.Errors)
            {
                _logger.Error("Export", error);
            }

            var statusParts = new List<string> { $"Exported {summary.ExportedCount} shader(s)" };
            if (summary.SkippedCount > 0) statusParts.Add($"{summary.SkippedCount} skipped/unsupported");
            if (summary.FailedCount > 0) statusParts.Add($"{summary.FailedCount} failed");
            if (summary.Collisions is { Count: > 0 }) statusParts.Add($"{summary.Collisions.Count} renamed collision(s)");
            StatusMessage = $"{string.Join(", ", statusParts)} to {outputDirectory} (report written to export_report.txt)";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Export canceled.";
            _logger.Warning("Export", "Export operation canceled by user.");
        }
        catch (Exception ex)
        {
            StatusMessage = $"Export failed: {ex.Message}";
            _logger.Error("Export", $"Export failed: {ex}");
        }
        finally
        {
            IsBusy = false;
            _activeCts?.Dispose();
            _activeCts = null;
        }
    }

    [RelayCommand]
    private void CancelOperation()
    {
        _activeCts?.Cancel();
        StatusMessage = "Canceling...";
    }

    [RelayCommand]
    private void SelectAll()
    {
        foreach (ShaderItemViewModel shader in FilteredShaders)
        {
            shader.IsSelected = true;
        }
    }

    [RelayCommand]
    private void SelectNone()
    {
        foreach (ShaderItemViewModel shader in FilteredShaders)
        {
            shader.IsSelected = false;
        }
    }

    [RelayCommand]
    private void OpenLogTab() => SelectedTabIndex = 2;

    [RelayCommand]
    private void ClearLog()
    {
        _logger.Clear();
        LogEntries.Clear();
    }

    private void ApplyFilter()
    {
        ShaderItemViewModel? previousSelection = SelectedShader;
        FilteredShaders.Clear();

        string query = SearchQuery.Trim();
        foreach (ShaderItemViewModel shader in AllShaders)
        {
            if (string.IsNullOrEmpty(query) ||
                shader.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                shader.UnityVersion.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                FilteredShaders.Add(shader);
            }
        }

        if (previousSelection is not null && FilteredShaders.Contains(previousSelection))
        {
            SelectedShader = previousSelection;
        }
        else
        {
            SelectedShader = FilteredShaders.FirstOrDefault();
        }
    }

    private void LogPerFileSummary(IReadOnlyList<LoadedFileReport> reports)
    {
        foreach (LoadedFileReport rep in reports)
        {
            string fileName = Path.GetFileName(rep.FilePath);
            if (!string.IsNullOrWhiteSpace(rep.Error))
            {
                _logger.Error("FileStatus", $"[{fileName}] Error: {rep.Error}");
            }
            else if (!string.IsNullOrWhiteSpace(rep.UnsupportedContainerReason))
            {
                _logger.Warning("FileStatus", $"[{fileName}] {rep.UnsupportedContainerReason}");
            }
            else if (rep.Shaders.Count == 0)
            {
                _logger.Info("FileStatus", $"[{fileName}] Unity {rep.UnityVersion} — 0 shaders.");
            }
            else
            {
                int ok = rep.Shaders.Count(s => s.Status == ShaderStatus.Ok);
                int fail = rep.Shaders.Count(s => s.Status == ShaderStatus.Failed);
                int unsup = rep.Shaders.Count(s => s.Status == ShaderStatus.Unsupported);
                _logger.Info("FileStatus", $"[{fileName}] Unity {rep.UnityVersion} — {rep.Shaders.Count} shader(s) ({ok} OK, {unsup} unsupported, {fail} failed).");
            }
        }
    }

    private static string BuildEmptyLoadMessage(List<string> inputList, IReadOnlyList<LoadedFileReport>? reports)
    {
        if (reports is null || reports.Count == 0)
        {
            return $"No Unity AssetBundles or serialized .assets files found in '{inputList[0]}'.";
        }

        LoadedFileReport? firstError = reports.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.Error));
        if (firstError is not null)
        {
            return $"Load completed with 0 shaders. First file error ({Path.GetFileName(firstError.FilePath)}): {firstError.Error}";
        }

        LoadedFileReport? firstUnsup = reports.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.UnsupportedContainerReason));
        if (firstUnsup is not null)
        {
            return $"No shaders loaded ({Path.GetFileName(firstUnsup.FilePath)}): {firstUnsup.UnsupportedContainerReason}";
        }

        return $"Scanned {reports.Count} Unity file(s), but none contained any Shader objects.";
    }

    private void OnLogEntryAdded(LogEntry entry)
    {
        if (entry.Level == LogLevel.Debug)
        {
            return;
        }

        Dispatcher.UIThread.Post(() => LogEntries.Add(new LogEntryViewModel(entry)));
    }
}
