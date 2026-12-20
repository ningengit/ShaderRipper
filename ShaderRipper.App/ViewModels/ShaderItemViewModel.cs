using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using ShaderRipper.Core.Models;

namespace ShaderRipper.App.ViewModels;

public sealed partial class ShaderItemViewModel : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected = true;

    [ObservableProperty]
    private bool _isConvertingShaderLab;

    [ObservableProperty]
    private string _reconstructedShaderLab;

    public ParsedShader Model { get; }
    public string Name => Model.Name;
    public string UnityVersion => Model.UnityVersion;
    public string SourceFile => Model.SourceFile;
    public int VariantCount => Model.Variants.Count;
    public ShaderStatus Status => Model.Status;
    public IReadOnlyList<ProgramVariantViewModel> Variants { get; }

    public bool HasDx => Model.BackendsPresent.Contains(GraphicsBackend.Dxbc);
    public bool HasVk => Model.BackendsPresent.Contains(GraphicsBackend.Spirv);
    public bool HasGl => Model.BackendsPresent.Contains(GraphicsBackend.Glsl);
    public bool HasGles => Model.BackendsPresent.Contains(GraphicsBackend.Gles);
    public bool HasMetal => Model.BackendsPresent.Contains(GraphicsBackend.Metal);
    public bool HasConsole => Model.BackendsPresent.Contains(GraphicsBackend.Console);

    public string OriginBadgeText => Model.Classification.Origin switch
    {
        ShaderOrigin.ShaderGraph => "SG",
        ShaderOrigin.SrpHandwritten => "SRP",
        ShaderOrigin.BuiltInRP => "Built-in",
        ShaderOrigin.HDRP => "HDRP",
        _ => "Unknown"
    };

    public IBrush OriginBadgeBrush => Model.Classification.Origin switch
    {
        ShaderOrigin.ShaderGraph => SolidColorBrush.Parse("#0369A1"),
        ShaderOrigin.SrpHandwritten => SolidColorBrush.Parse("#4338CA"),
        ShaderOrigin.BuiltInRP => SolidColorBrush.Parse("#374151"),
        ShaderOrigin.HDRP => SolidColorBrush.Parse("#6D28D9"),
        _ => SolidColorBrush.Parse("#27272A")
    };

    public string OriginTooltip => Model.Classification.Signals.Count > 0
        ? $"{Model.Classification.Summary}\nSignals: {string.Join(", ", Model.Classification.Signals)}"
        : Model.Classification.Summary;

    public string StatusIcon => Model.Status switch
    {
        ShaderStatus.Ok => "✓",
        ShaderStatus.Partial => "!",
        ShaderStatus.Skipped => "–",
        ShaderStatus.Unsupported => "⊘",
        ShaderStatus.Failed => "✕",
        _ => "?"
    };

    public IBrush StatusBrush => Model.Status switch
    {
        ShaderStatus.Ok => SolidColorBrush.Parse("#34D399"),
        ShaderStatus.Partial => SolidColorBrush.Parse("#FBBF24"),
        ShaderStatus.Skipped => SolidColorBrush.Parse("#9CA3AF"),
        ShaderStatus.Unsupported => SolidColorBrush.Parse("#A78BFA"),
        ShaderStatus.Failed => SolidColorBrush.Parse("#F87171"),
        _ => Brushes.Gray
    };

    public string MetadataSummary
    {
        get
        {
            if (Model.Status == ShaderStatus.Skipped)
            {
                return $"{UnityVersion} • SKIPPED ({Model.FailureReason ?? "empty"}) • {Path.GetFileName(SourceFile)}";
            }

            if (Model.Status == ShaderStatus.Unsupported)
            {
                return $"{UnityVersion} • UNSUPPORTED ({Model.FailureReason ?? "unsupported version"}) • {Path.GetFileName(SourceFile)}";
            }

            if (Model.Status == ShaderStatus.Failed && !string.IsNullOrWhiteSpace(Model.FailureReason))
            {
                return $"{UnityVersion} • FAILED ({Model.FailingField}) • {Path.GetFileName(SourceFile)}";
            }

            string counts = Model.VariantCountsByBackend.Count > 0
                ? string.Join(", ", Model.VariantCountsByBackend.Select(kv => $"{FormatBackendShort(kv.Key)}:{kv.Value}"))
                : "0";

            return $"{UnityVersion} • {VariantCount} var ({counts}) • {Path.GetFileName(SourceFile)}";
        }
    }

    private static string FormatBackendShort(GraphicsBackend backend) => backend switch
    {
        GraphicsBackend.Dxbc => "DX",
        GraphicsBackend.Spirv => "VK",
        GraphicsBackend.Glsl => "GL",
        GraphicsBackend.Gles => "GLES",
        GraphicsBackend.Metal => "Metal",
        GraphicsBackend.Console => "Console",
        _ => "Unk"
    };

    public ShaderItemViewModel(ParsedShader model)
    {
        Model = model;
        _reconstructedShaderLab = model.ReconstructedShaderLab;
        Variants = model.Variants.Select(v => new ProgramVariantViewModel(v)).ToList();
    }

    public void RefreshShaderLabFromModel()
    {
        ReconstructedShaderLab = Model.ReconstructedShaderLab;
        foreach (ProgramVariantViewModel v in Variants)
        {
            v.RefreshFromModel();
        }
    }
}
