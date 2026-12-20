using ShaderRipper.Core.Interfaces;
using ShaderRipper.Core.Models;

namespace ShaderRipper.Core.Conversion;

/// <summary>
/// Detailed outcome of selecting the best backend converter and variant for a stage slot.
/// </summary>
public sealed record BackendSelectionResult(
    IBackendConverter? Converter,
    ShaderProgramVariant? ChosenVariant,
    string SelectionReason,
    IReadOnlyList<string> ConsideredBackends);

/// <summary>
/// Selects the best available backend converter per program based on configurable priority order.
/// Default priority: DXBC -> SPIR-V -> desktop GLSL -> GLSL ES 3 -> Metal (commented) -> unsupported.
/// </summary>
public sealed class BackendSelector : IBackendSelector
{
    private readonly Dictionary<GraphicsBackend, IBackendConverter> _convertersByBackend;
    private readonly IBackendConverter _unsupportedConverter;
    private IReadOnlyList<GraphicsBackend> _priorityOrder;

    public IReadOnlyList<GraphicsBackend> PriorityOrder => _priorityOrder;

    public BackendSelector(
        IEnumerable<IBackendConverter>? converters = null,
        IReadOnlyList<GraphicsBackend>? priorityOrder = null,
        IBackendConverter? unsupportedConverter = null)
    {
        _convertersByBackend = new Dictionary<GraphicsBackend, IBackendConverter>();
        if (converters is not null)
        {
            foreach (IBackendConverter converter in converters)
            {
                if (converter.Backend != GraphicsBackend.Unknown)
                {
                    _convertersByBackend[converter.Backend] = converter;
                }
            }
        }
        else
        {
            _convertersByBackend[GraphicsBackend.Dxbc] = new DxbcConverter();
            _convertersByBackend[GraphicsBackend.Spirv] = new SpirvConverter();
            _convertersByBackend[GraphicsBackend.Glsl] = new GlslConverter(GraphicsBackend.Glsl);
            _convertersByBackend[GraphicsBackend.Gles] = new GlslConverter(GraphicsBackend.Gles);
            _convertersByBackend[GraphicsBackend.Metal] = new MetalConverter();
        }

        _unsupportedConverter = unsupportedConverter ?? new UnsupportedBackendConverter();
        _priorityOrder = priorityOrder is { Count: > 0 }
            ? priorityOrder.ToList()
            : ConversionOptions.DefaultBackendPriorityOrder;
    }

    public void UpdatePriorityOrder(IReadOnlyList<GraphicsBackend> priorityOrder)
    {
        var merged = new List<GraphicsBackend>();
        if (priorityOrder is not null)
        {
            foreach (GraphicsBackend b in priorityOrder)
            {
                if (!merged.Contains(b))
                {
                    merged.Add(b);
                }
            }
        }
        foreach (GraphicsBackend def in ConversionOptions.DefaultBackendPriorityOrder)
        {
            if (!merged.Contains(def))
            {
                merged.Add(def);
            }
        }
        _priorityOrder = merged;
    }

    public IBackendConverter? SelectConverter(
        IEnumerable<ShaderProgramVariant> variants,
        out ShaderProgramVariant? chosenVariant)
    {
        BackendSelectionResult result = Select(variants);
        chosenVariant = result.ChosenVariant;
        return result.Converter;
    }

    public BackendSelectionResult Select(IEnumerable<ShaderProgramVariant> variants, GraphicsBackend? preferredBackend = null)
    {
        ArgumentNullException.ThrowIfNull(variants);
        List<ShaderProgramVariant> list = variants.Where(v => v is not null).ToList();
        if (list.Count == 0)
        {
            return new BackendSelectionResult(null, null, "No program variants available.", []);
        }

        var considered = list
            .Select(FormatVariantTag)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        // Build effective priority list (optionally biasing toward a sibling stage's chosen backend).
        var effectivePriority = new List<GraphicsBackend>();
        if (preferredBackend is GraphicsBackend pref &&
            pref != GraphicsBackend.Unknown &&
            pref != GraphicsBackend.Console)
        {
            effectivePriority.Add(pref);
        }

        foreach (GraphicsBackend b in _priorityOrder)
        {
            if (!effectivePriority.Contains(b))
            {
                effectivePriority.Add(b);
            }
        }

        // First pass: supported backends in priority order.
        var skippedReasons = new List<string>();
        foreach (GraphicsBackend backend in effectivePriority)
        {
            if (!_convertersByBackend.TryGetValue(backend, out IBackendConverter? converter))
            {
                continue;
            }

            List<ShaderProgramVariant> matchingBackend = list.Where(v => v.GraphicsApi == backend).ToList();
            if (matchingBackend.Count == 0)
            {
                continue;
            }

            List<ShaderProgramVariant> supported = matchingBackend.Where(converter.CanConvert).ToList();
            if (supported.Count == 0)
            {
                string skipDetail = DescribeRejectedBackend(backend, matchingBackend[0]);
                if (!string.IsNullOrEmpty(skipDetail))
                {
                    skippedReasons.Add(skipDetail);
                }
                continue;
            }

            ShaderProgramVariant best = supported
                .OrderByDescending(RankWithinBackend)
                .ThenByDescending(v => v.RawBlob.Length)
                .First();

            string avail = string.Join(", ", considered);
            string extra = backend == GraphicsBackend.Metal
                ? " (MSL text preserved as comment)"
                : string.Empty;
            string skipSuffix = skippedReasons.Count > 0
                ? $"; skipped {string.Join(", ", skippedReasons)}"
                : string.Empty;
            string prefNote = preferredBackend == backend && effectivePriority[0] == backend && _priorityOrder[0] != backend
                ? " (matched sibling stage backend)"
                : string.Empty;

            string reason = considered.Count == 1
                ? $"Selected {best.GraphicsApi} ({best.GpuProgramTypeName}){extra} — only available backend{skipSuffix}"
                : $"Selected {best.GraphicsApi} ({best.GpuProgramTypeName}){extra} — highest priority among [{avail}]{prefNote}{skipSuffix}";

            return new BackendSelectionResult(converter, best, reason, considered);
        }

        // Second pass: no supported backend; pick the most informative unsupported variant.
        ShaderProgramVariant fallbackVariant = list
            .OrderBy(RankUnsupportedFallback)
            .ThenByDescending(v => v.RawBlob.Length)
            .First();

        string unsupportedReason = UnsupportedBackendConverter.DescribeUnsupportedReason(fallbackVariant);
        string fallbackDesc = $"Unsupported: {fallbackVariant.GraphicsApi} ({fallbackVariant.GpuProgramTypeName}, {fallbackVariant.RawBlob.Length} B) — {unsupportedReason}";
        return new BackendSelectionResult(_unsupportedConverter, fallbackVariant, fallbackDesc, considered);
    }

    private static int RankWithinBackend(ShaderProgramVariant v)
    {
        string type = v.GpuProgramTypeName;
        if (type.Contains("SM50", StringComparison.OrdinalIgnoreCase)) return 50;
        if (type.Contains("SM40", StringComparison.OrdinalIgnoreCase) && !type.Contains("Level9", StringComparison.OrdinalIgnoreCase)) return 40;
        if (type.Contains("Level9", StringComparison.OrdinalIgnoreCase)) return 20;
        if (type.Contains("GLES3", StringComparison.OrdinalIgnoreCase)) return 35;
        if (type.Contains("GLCore", StringComparison.OrdinalIgnoreCase)) return 38;
        if (type.Contains("SPIRV", StringComparison.OrdinalIgnoreCase)) return 45;
        return 30;
    }

    private static int RankUnsupportedFallback(ShaderProgramVariant v) => v.GraphicsApi switch
    {
        GraphicsBackend.Gles => 1,
        GraphicsBackend.Glsl => 2,
        GraphicsBackend.Metal => 3,
        GraphicsBackend.Console => 4,
        _ => 5
    };

    private static string DescribeRejectedBackend(GraphicsBackend backend, ShaderProgramVariant sample)
    {
        if (backend == GraphicsBackend.Gles && GlslConverter.IsGles2Version100(sample))
        {
            return "GLES (#version 100 unsupported)";
        }
        if (backend == GraphicsBackend.Metal && !MetalConverter.IsMslText(sample.RawBlob))
        {
            return "Metal (binary payload unsupported)";
        }
        if (sample.RawBlob.Length == 0)
        {
            return $"{backend} (empty blob)";
        }
        return $"{backend} (cannot convert)";
    }

    private static string FormatVariantTag(ShaderProgramVariant v)
    {
        if (v.GraphicsApi == GraphicsBackend.Gles && GlslConverter.IsGles2Version100(v))
        {
            return "GLES2(#version 100)";
        }
        if (v.GraphicsApi == GraphicsBackend.Metal && !MetalConverter.IsMslText(v.RawBlob))
        {
            return "Metal(binary)";
        }
        return v.GraphicsApi.ToString();
    }
}
