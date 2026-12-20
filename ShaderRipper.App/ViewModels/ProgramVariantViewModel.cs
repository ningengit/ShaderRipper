using CommunityToolkit.Mvvm.ComponentModel;
using ShaderRipper.Core.Models;

namespace ShaderRipper.App.ViewModels;

public sealed partial class ProgramVariantViewModel : ObservableObject
{
    public ShaderProgramVariant Model { get; }

    public ShaderStage Stage => Model.Stage;
    public GraphicsBackend GraphicsApi => Model.GraphicsApi;
    public string GraphicsApiLabel => Model.GraphicsApiLabel;
    public string KeywordsSummary => Model.Keywords.Count == 0 ? "(no keywords)" : string.Join(" ", Model.Keywords);

    [ObservableProperty]
    private bool _isConverting;

    [ObservableProperty]
    private string _convertedHlsl;

    [ObservableProperty]
    private string _rawDisassembly;

    [ObservableProperty]
    private string _statusBadge;

    [ObservableProperty]
    private bool _conversionSucceeded;

    [ObservableProperty]
    private bool _hasWarnings;

    [ObservableProperty]
    private string _warningsText;

    [ObservableProperty]
    private string _selectionInfo;

    public bool IsConverted => Model.IsConverted;
    public string DisplayTitle => $"[{Stage}] {GraphicsApiLabel}  —  {KeywordsSummary}";

    public ProgramVariantViewModel(ShaderProgramVariant model)
    {
        Model = model;
        _convertedHlsl = model.ConvertedHlsl;
        _rawDisassembly = model.RawDisassembly;
        _conversionSucceeded = model.ConversionSucceeded;
        _statusBadge = ComputeStatusBadge(model);
        _warningsText = BuildWarningsText(model);
        _hasWarnings = _warningsText.Length > 0;
        _selectionInfo = BuildSelectionInfo(model);
    }

    public void RefreshFromModel()
    {
        ConvertedHlsl = Model.ConvertedHlsl;
        RawDisassembly = Model.RawDisassembly;
        ConversionSucceeded = Model.ConversionSucceeded;
        StatusBadge = ComputeStatusBadge(Model);
        WarningsText = BuildWarningsText(Model);
        HasWarnings = WarningsText.Length > 0;
        SelectionInfo = BuildSelectionInfo(Model);
        OnPropertyChanged(nameof(IsConverted));
    }

    private static string ComputeStatusBadge(ShaderProgramVariant m)
    {
        if (!m.IsConverted)
        {
            return "LAZY";
        }
        if (m.ConversionSucceeded)
        {
            return m.FromCache ? "OK (cached)" : "OK";
        }
        if (!string.IsNullOrWhiteSpace(m.UnsupportedReason))
        {
            return "UNSUP";
        }
        return "FALLBACK";
    }

    private static string BuildWarningsText(ShaderProgramVariant m)
    {
        var items = new List<string>();
        if (!string.IsNullOrWhiteSpace(m.UnsupportedReason))
        {
            items.Add(m.UnsupportedReason);
        }
        if (!string.IsNullOrWhiteSpace(m.ErrorMessage) &&
            !string.Equals(m.ErrorMessage, m.UnsupportedReason, StringComparison.Ordinal))
        {
            items.Add(m.ErrorMessage);
        }
        items.AddRange(m.Warnings);
        return string.Join(Environment.NewLine, items);
    }

    private static string BuildSelectionInfo(ShaderProgramVariant m)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(m.ConverterId)) parts.Add(m.ConverterId);
        if (!string.IsNullOrWhiteSpace(m.ShaderProfile)) parts.Add(m.ShaderProfile + (m.EscalatedToSm5 ? " (SM5 escalated)" : string.Empty));
        if (m.FromCache) parts.Add("cache hit");
        if (!string.IsNullOrWhiteSpace(m.SelectionReason)) parts.Add(m.SelectionReason);
        return string.Join(" • ", parts);
    }
}
