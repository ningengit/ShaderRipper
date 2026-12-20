using System.Collections.Concurrent;
using ShaderRipper.Core.Configuration;
using ShaderRipper.Core.Interfaces;
using ShaderRipper.Core.Logging;
using ShaderRipper.Core.Models;
using UnityVersion = ShaderRipper.Core.Models.UnityVersion;

namespace ShaderRipper.Core.Conversion;

/// <summary>
/// Orchestrates backend selection, SHA-256 disk caching, in-flight deduplication,
/// per-run temp directories, bounded parallelism, and single-variant stage assembly.
/// </summary>
public sealed class ShaderConversionService
{
    private readonly ShaderRipperLogger? _logger;
    private readonly List<IBackendConverter> _converters;
    private readonly IBackendConverter _unsupportedConverter;
    private readonly ConcurrentDictionary<string, Lazy<Task<ConversionResult>>> _inFlight = new(StringComparer.Ordinal);

    private ConversionOptions _options;
    private readonly BackendSelector _selector;
    private readonly ConversionCache _cache;

    public ConversionOptions Options => _options;
    public BackendSelector Selector => _selector;
    public ConversionCache Cache => _cache;

    public ShaderConversionService(
        ConversionOptions? options = null,
        ShaderRipperLogger? logger = null,
        IEnumerable<IBackendConverter>? converters = null,
        IBackendConverter? unsupportedConverter = null)
    {
        _options = options ?? new ConversionOptions();
        _logger = logger;
        _converters = converters?.ToList() ??
        [
            new DxbcConverter(),
            new SpirvConverter(),
            new GlslConverter(GraphicsBackend.Glsl),
            new GlslConverter(GraphicsBackend.Gles),
            new MetalConverter()
        ];
        _unsupportedConverter = unsupportedConverter ?? new UnsupportedBackendConverter();
        _selector = new BackendSelector(_converters, _options.BackendPriorityOrder, _unsupportedConverter);
        _cache = new ConversionCache(_options.CacheDirectory, _options.EnableCache);
    }

    public static ShaderConversionService FromAppSettings(AppSettings settings, ShaderRipperLogger? logger = null) =>
        new(ConversionOptions.FromAppSettings(settings), logger);

    public void UpdateOptions(ConversionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _selector.UpdatePriorityOrder(options.BackendPriorityOrder);
        _cache.Configure(options.CacheDirectory, options.EnableCache);
    }

    public CacheStats GetCacheStats() => _cache.GetStats();

    public void ResetCacheStats() => _cache.ResetStats();

    public int ClearCache() => _cache.Clear();

    public async Task<ConversionResult> ConvertVariantAsync(
        ShaderProgramVariant variant,
        ConversionTempScope? tempScope = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(variant);

        IBackendConverter converter = ResolveDirectConverter(variant);
        return await ConvertWithConverterAsync(variant, converter, tempScope, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AssembledPassResult> ConvertAndAssemblePassAsync(
        ShaderPass pass,
        UnityVersion unityVersion,
        ConversionTempScope? tempScope = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pass);

        if (pass.Variants.Count == 0)
        {
            var empty = HlslStageAssembler.Assemble(null, null, pass.Variants, unityVersion, "(none)", 0);
            pass.AssembledPass = empty;
            return empty;
        }

        IReadOnlyList<HlslStageAssembler.VariantGroup> groups = HlslStageAssembler.GroupVariantsByKeywordSet(pass.Variants);
        HlslStageAssembler.VariantGroup chosen = groups[0];

        List<ShaderProgramVariant> vsCandidates = chosen.Variants.Where(v => v.Stage == ShaderStage.Vertex).ToList();
        List<ShaderProgramVariant> fsCandidates = chosen.Variants.Where(v => v.Stage == ShaderStage.Fragment).ToList();

        BackendSelectionResult vsSelection = _selector.Select(vsCandidates);
        GraphicsBackend? preferredForFs = vsSelection.ChosenVariant is not null &&
                                          vsSelection.Converter is not null &&
                                          vsSelection.Converter.ConverterId != UnsupportedBackendConverter.Id
            ? vsSelection.ChosenVariant.GraphicsApi
            : null;
        BackendSelectionResult fsSelection = _selector.Select(fsCandidates, preferredForFs);

        ConversionResult? vsResult = null;
        ConversionResult? fsResult = null;

        if (vsSelection.Converter is not null && vsSelection.ChosenVariant is not null)
        {
            vsSelection.ChosenVariant.SelectionReason = vsSelection.SelectionReason;
            vsResult = await ConvertWithConverterAsync(vsSelection.ChosenVariant, vsSelection.Converter, tempScope, cancellationToken).ConfigureAwait(false);
        }

        if (fsSelection.Converter is not null && fsSelection.ChosenVariant is not null)
        {
            fsSelection.ChosenVariant.SelectionReason = fsSelection.SelectionReason;
            fsResult = await ConvertWithConverterAsync(fsSelection.ChosenVariant, fsSelection.Converter, tempScope, cancellationToken).ConfigureAwait(false);
        }

        AssembledPassResult assembled = HlslStageAssembler.Assemble(
            vsResult,
            fsResult,
            pass.Variants,
            unityVersion,
            chosen.DisplayLabel,
            groups.Count,
            vsSelection.ChosenVariant is not null ? vsSelection.SelectionReason : null,
            fsSelection.ChosenVariant is not null ? fsSelection.SelectionReason : null);

        pass.AssembledPass = assembled;
        return assembled;
    }

    public async Task<CacheStats> ConvertShadersAsync(
        IReadOnlyList<ParsedShader> shaders,
        IProgress<LoadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(shaders);
        if (shaders.Count == 0)
        {
            return _cache.GetStats();
        }

        using var tempScope = new ConversionTempScope();
        var workItems = new List<(ParsedShader Shader, ShaderPass Pass, UnityVersion Version)>();
        foreach (ParsedShader shader in shaders)
        {
            if (shader.Status is not (ShaderStatus.Ok or ShaderStatus.Partial))
            {
                continue;
            }
            UnityVersion.TryParse(shader.UnityVersion, out UnityVersion ver);
            foreach (ShaderSubShader sub in shader.SubShaders)
            {
                foreach (ShaderPass pass in sub.Passes)
                {
                    if (string.Equals(pass.PassType, "Pass", StringComparison.Ordinal))
                    {
                        workItems.Add((shader, pass, ver));
                    }
                }
            }
        }

        int total = workItems.Count;
        int completed = 0;

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = _options.EffectiveMaxParallelism,
            CancellationToken = cancellationToken
        };

        await Parallel.ForEachAsync(workItems, parallelOptions, async (item, ct) =>
        {
            try
            {
                await ConvertAndAssemblePassAsync(item.Pass, item.Version, tempScope, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger?.Error("Convert", $"Pass '{item.Pass.Name}' in '{item.Shader.Name}' failed: {ex.Message}");
                item.Pass.AssembledPass = new AssembledPassResult(
                    PassAssemblyOutcome.FallbackStub,
                    $"// Pass conversion error: {ex.Message}\n",
                    "(error)",
                    0,
                    null,
                    null,
                    null,
                    null,
                    null,
                    [],
                    [ex.Message],
                    ex.Message);
            }

            int done = Interlocked.Increment(ref completed);
            progress?.Report(new LoadProgress(done, Math.Max(1, total), $"Converting {item.Shader.Name} ({done}/{total} passes)..."));
        }).ConfigureAwait(false);

        return _cache.GetStats();
    }

    private IBackendConverter ResolveDirectConverter(ShaderProgramVariant variant)
    {
        foreach (IBackendConverter c in _converters)
        {
            if (c.Backend == variant.GraphicsApi && c.CanConvert(variant))
            {
                return c;
            }
        }

        return _unsupportedConverter;
    }

    private async Task<ConversionResult> ConvertWithConverterAsync(
        ShaderProgramVariant variant,
        IBackendConverter converter,
        ConversionTempScope? externalTempScope,
        CancellationToken cancellationToken)
    {
        string optionsHash = _options.ComputeOptionsHash();
        string cacheKey = ConversionCache.ComputeCacheKey(
            variant,
            converter.ConverterId,
            converter.ConverterVersion,
            optionsHash);

        if (_cache.TryGet(cacheKey, out ConversionResult? cached) && cached is not null)
        {
            ApplyResultToVariant(variant, cached, converter.ConverterId);
            return cached;
        }

        Lazy<Task<ConversionResult>> lazy = _inFlight.GetOrAdd(
            cacheKey,
            _ => new Lazy<Task<ConversionResult>>(async () =>
            {
                try
                {
                    ConversionTempScope? localScope = externalTempScope is null ? new ConversionTempScope() : null;
                    try
                    {
                        string tempDir = externalTempScope?.DirectoryPath ?? localScope!.DirectoryPath;
                        var context = new ConversionContext(_options, tempDir, _logger);
                        ConversionResult res = await converter.ConvertAsync(variant, context, cancellationToken).ConfigureAwait(false);
                        _cache.Put(cacheKey, res);
                        return res;
                    }
                    finally
                    {
                        localScope?.Dispose();
                    }
                }
                finally
                {
                    _inFlight.TryRemove(cacheKey, out Lazy<Task<ConversionResult>>? _);
                }
            }));

        ConversionResult result;
        try
        {
            result = await lazy.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _inFlight.TryRemove(cacheKey, out Lazy<Task<ConversionResult>>? _);
            throw;
        }
        catch (Exception ex)
        {
            _inFlight.TryRemove(cacheKey, out Lazy<Task<ConversionResult>>? _);
            result = new ConversionResult(
                Hlsl: UnsupportedBackendConverter.BuildStub(variant, ex.Message, null),
                Success: false,
                Warnings: [ex.Message],
                RawDisassembly: variant.RawDisassembly,
                ErrorMessage: ex.Message,
                SourceBackend: variant.GraphicsApi,
                Stage: variant.Stage,
                ShaderProfile: string.Empty,
                Keywords: variant.Keywords,
                ConverterId: converter.ConverterId);
        }

        ApplyResultToVariant(variant, result, converter.ConverterId);
        return result;
    }

    private static void ApplyResultToVariant(ShaderProgramVariant variant, ConversionResult result, string converterId)
    {
        variant.ConvertedHlsl = result.Hlsl;
        variant.RawDisassembly = string.IsNullOrEmpty(result.RawDisassembly) ? variant.RawDisassembly : result.RawDisassembly;
        variant.ConversionSucceeded = result.Success;
        variant.IsConverted = true;
        variant.FromCache = result.FromCache;
        variant.EscalatedToSm5 = result.EscalatedToSm5;
        variant.ShaderProfile = result.ShaderProfile;
        variant.EntryPoint = result.EntryPoint;
        variant.ConverterId = result.ConverterId ?? converterId;
        variant.UnsupportedReason = result.UnsupportedReason;
        variant.Warnings = result.Warnings;
        variant.ErrorMessage = result.ErrorMessage;
    }
}
