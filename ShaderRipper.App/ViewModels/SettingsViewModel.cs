using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ShaderRipper.Core.Configuration;
using ShaderRipper.Core.Conversion;

namespace ShaderRipper.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly ShaderConversionService? _conversionService;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DxbcCompilerStatus))]
    [NotifyPropertyChangedFor(nameof(DxbcCompilerFound))]
    private string _dxbcCompilerPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpirvCrossStatus))]
    [NotifyPropertyChangedFor(nameof(SpirvCrossFound))]
    private string _spirvCrossPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GlslangStatus))]
    [NotifyPropertyChangedFor(nameof(GlslangFound))]
    private string _glslangValidatorPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpirvValStatus))]
    [NotifyPropertyChangedFor(nameof(SpirvValFound))]
    private string _spirvValPath;

    [ObservableProperty]
    private bool _validateSpirv;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ClassDataTpkStatus))]
    [NotifyPropertyChangedFor(nameof(ClassDataTpkFound))]
    private string _classDataTpkPath;

    [ObservableProperty]
    private bool _enableConversionCache;

    [ObservableProperty]
    private string _cacheDirectory;

    [ObservableProperty]
    private string _cacheStatusText = string.Empty;

    [ObservableProperty]
    private int _maxParallelism;

    [ObservableProperty]
    private ReadabilityMode _readabilityMode;

    [ObservableProperty]
    private int _maxExpressionDepth;

    [ObservableProperty]
    private bool _enableMacroRefolding;

    public IReadOnlyList<ReadabilityMode> ReadabilityModes { get; } =
    [
        ReadabilityMode.Off,
        ReadabilityMode.Conservative,
        ReadabilityMode.Readable
    ];

    public ObservableCollection<string> BackendPriority { get; } = new();

    [ObservableProperty]
    private string? _selectedBackend;

    public bool DxbcCompilerFound => File.Exists(AppSettings.ResolvePath(DxbcCompilerPath));
    public bool SpirvCrossFound => File.Exists(AppSettings.ResolvePath(SpirvCrossPath));
    public bool GlslangFound => File.Exists(AppSettings.ResolvePath(GlslangValidatorPath));
    public bool SpirvValFound => File.Exists(AppSettings.ResolvePath(SpirvValPath));
    public bool ClassDataTpkFound => File.Exists(AppSettings.ResolvePath(ClassDataTpkPath));

    public string DxbcCompilerStatus => DxbcCompilerFound
        ? $"Found: {AppSettings.ResolvePath(DxbcCompilerPath)}"
        : $"Missing (will fall back to disassembly): {AppSettings.ResolvePath(DxbcCompilerPath)}";

    public string SpirvCrossStatus => SpirvCrossFound
        ? $"Found: {AppSettings.ResolvePath(SpirvCrossPath)}"
        : $"Missing: {AppSettings.ResolvePath(SpirvCrossPath)}";

    public string GlslangStatus => GlslangFound
        ? $"Found: {AppSettings.ResolvePath(GlslangValidatorPath)}"
        : $"Missing: {AppSettings.ResolvePath(GlslangValidatorPath)}";

    public string SpirvValStatus => SpirvValFound
        ? $"Found: {AppSettings.ResolvePath(SpirvValPath)}"
        : $"Not found (optional): {AppSettings.ResolvePath(SpirvValPath)}";

    public string ClassDataTpkStatus => ClassDataTpkFound
        ? $"Found: {AppSettings.ResolvePath(ClassDataTpkPath)}"
        : $"Not configured/missing (optional): {AppSettings.ResolvePath(ClassDataTpkPath)}";

    public SettingsViewModel(AppSettings settings, ShaderConversionService? conversionService = null)
    {
        _settings = settings;
        _conversionService = conversionService;
        _dxbcCompilerPath = settings.DxbcCompilerPath;
        _spirvCrossPath = settings.SpirvCrossPath;
        _glslangValidatorPath = settings.GlslangValidatorPath;
        _spirvValPath = settings.SpirvValPath;
        _validateSpirv = settings.ValidateSpirv;
        _classDataTpkPath = settings.ClassDataTpkPath;
        _enableConversionCache = settings.EnableConversionCache;
        _cacheDirectory = string.IsNullOrWhiteSpace(settings.CacheDirectory)
            ? AppSettings.GetDefaultCacheDirectory()
            : settings.CacheDirectory;
        _maxParallelism = settings.MaxParallelism;
        _readabilityMode = Enum.TryParse(settings.ReadabilityMode, ignoreCase: true, out ReadabilityMode rm)
            ? rm
            : ReadabilityMode.Conservative;
        _maxExpressionDepth = settings.MaxExpressionDepth > 0
            ? settings.MaxExpressionDepth
            : HlslReadabilityTransforms.DefaultMaxExpressionDepth;
        _enableMacroRefolding = settings.EnableMacroRefolding;

        foreach (Core.Models.GraphicsBackend b in ConversionOptions.ParseBackendPriorityOrder(settings.BackendPriorityOrder))
        {
            BackendPriority.Add(b.ToString());
        }
        SelectedBackend = BackendPriority.FirstOrDefault();
        RefreshCacheStatus();
    }

    [RelayCommand]
    private void MoveBackendUp()
    {
        if (SelectedBackend is null) return;
        int idx = BackendPriority.IndexOf(SelectedBackend);
        if (idx > 0)
        {
            BackendPriority.Move(idx, idx - 1);
            SelectedBackend = BackendPriority[idx - 1];
        }
    }

    [RelayCommand]
    private void MoveBackendDown()
    {
        if (SelectedBackend is null) return;
        int idx = BackendPriority.IndexOf(SelectedBackend);
        if (idx >= 0 && idx < BackendPriority.Count - 1)
        {
            BackendPriority.Move(idx, idx + 1);
            SelectedBackend = BackendPriority[idx + 1];
        }
    }

    [RelayCommand]
    private void ClearCache()
    {
        var cache = new ConversionCache(CacheDirectory, EnableConversionCache);
        int removed = cache.Clear();
        _conversionService?.ResetCacheStats();
        CacheStatusText = $"Cleared {removed} cached file(s).";
    }

    [RelayCommand]
    private void ResetDefaults()
    {
        DxbcCompilerPath = AppSettings.DefaultDxbcCompilerPath;
        SpirvCrossPath = AppSettings.DefaultSpirvCrossPath;
        GlslangValidatorPath = AppSettings.DefaultGlslangValidatorPath;
        SpirvValPath = AppSettings.DefaultSpirvValPath;
        ValidateSpirv = false;
        ClassDataTpkPath = AppSettings.DefaultClassDataTpkPath;
        EnableConversionCache = true;
        CacheDirectory = AppSettings.GetDefaultCacheDirectory();
        MaxParallelism = 0;
        ReadabilityMode = ReadabilityMode.Conservative;
        MaxExpressionDepth = HlslReadabilityTransforms.DefaultMaxExpressionDepth;
        EnableMacroRefolding = false;

        BackendPriority.Clear();
        foreach (Core.Models.GraphicsBackend b in ConversionOptions.DefaultBackendPriorityOrder)
        {
            BackendPriority.Add(b.ToString());
        }
        SelectedBackend = BackendPriority.FirstOrDefault();
        RefreshCacheStatus();
    }

    private void RefreshCacheStatus()
    {
        if (_conversionService is not null)
        {
            CacheStats stats = _conversionService.GetCacheStats();
            CacheStatusText = $"{stats.FilesOnDisk} cached file(s) • session hit rate {stats.HitRatePercent:0.0}% ({stats.Hits}/{stats.TotalLookups})";
        }
        else
        {
            var cache = new ConversionCache(CacheDirectory, EnableConversionCache);
            CacheStats stats = cache.GetStats();
            CacheStatusText = $"{stats.FilesOnDisk} cached file(s)";
        }
    }

    public AppSettings ApplyAndSave()
    {
        _settings.DxbcCompilerPath = DxbcCompilerPath.Trim();
        _settings.SpirvCrossPath = SpirvCrossPath.Trim();
        _settings.GlslangValidatorPath = GlslangValidatorPath.Trim();
        _settings.SpirvValPath = SpirvValPath.Trim();
        _settings.ValidateSpirv = ValidateSpirv;
        _settings.ClassDataTpkPath = ClassDataTpkPath.Trim();
        _settings.EnableConversionCache = EnableConversionCache;
        _settings.CacheDirectory = CacheDirectory.Trim();
        _settings.MaxParallelism = Math.Max(0, MaxParallelism);
        _settings.ReadabilityMode = ReadabilityMode.ToString();
        _settings.MaxExpressionDepth = Math.Max(1, MaxExpressionDepth);
        _settings.BackendPriorityOrder = BackendPriority.ToList();
        _settings.EnableMacroRefolding = EnableMacroRefolding;
        _settings.Save();
        return _settings;
    }
}
