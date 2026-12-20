namespace ShaderRipper.Core.Models;

/// <summary>
/// High-level graphics API families present in compiled Unity shader blobs.
/// </summary>
public enum GraphicsBackend
{
    Dxbc,
    Spirv,
    Glsl,
    Gles,
    Metal,
    Console,
    Unknown
}

/// <summary>
/// Programmable pipeline stages represented in a Unity shader pass.
/// </summary>
public enum ShaderStage
{
    Vertex,
    Fragment,
    Geometry,
    Hull,
    Domain,
    RayTracing
}

/// <summary>
/// Overall reconstruction status for a parsed shader asset.
/// </summary>
public enum ShaderStatus
{
    Ok,
    Partial,
    Skipped,
    Unsupported,
    Failed
}

/// <summary>
/// Likely authoring pipeline/origin inferred from non-binary shader metadata.
/// </summary>
public enum ShaderOrigin
{
    ShaderGraph,
    SrpHandwritten,
    BuiltInRP,
    HDRP,
    Unknown
}

/// <summary>
/// Strength of evidence supporting a <see cref="ShaderOrigin"/> classification.
/// </summary>
public enum ClassificationConfidence
{
    High,
    Medium,
    Low
}

/// <summary>
/// Heuristic origin classification with the concrete signals that triggered it.
/// </summary>
public sealed record ShaderClassification(
    ShaderOrigin Origin,
    ClassificationConfidence Confidence,
    IReadOnlyList<string> Signals,
    string Summary)
{
    public static ShaderClassification Unknown { get; } = new(
        ShaderOrigin.Unknown,
        ClassificationConfidence.Low,
        Array.Empty<string>(),
        "likely Unknown (Low confidence)");
}

/// <summary>
/// ShaderLab material property metadata.
/// </summary>
public sealed record ShaderProperty(
    string Name,
    string Description,
    string PropertyType,
    string DefaultValue,
    IReadOnlyList<string> Attributes,
    uint Flags = 0);

/// <summary>
/// Serialized scalar render-state value or material property reference (<c>[_Prop]</c>).
/// </summary>
public sealed record ShaderFloatValue(float Value, string? PropertyName = null)
{
    public bool HasPropertyName => !string.IsNullOrEmpty(PropertyName) && PropertyName != "<noninit>";
    public bool IsZeroAndNameless => !HasPropertyName && Value == 0f;
}

/// <summary>
/// Serialized 4-component vector render-state value or material property reference.
/// </summary>
public sealed record ShaderVectorValue(
    ShaderFloatValue X,
    ShaderFloatValue Y,
    ShaderFloatValue Z,
    ShaderFloatValue W,
    string? PropertyName = null)
{
    public static ShaderVectorValue Zero { get; } = new(
        new ShaderFloatValue(0f),
        new ShaderFloatValue(0f),
        new ShaderFloatValue(0f),
        new ShaderFloatValue(0f));

    public bool HasPropertyName => !string.IsNullOrEmpty(PropertyName) && PropertyName != "<noninit>";

    public bool IsZeroAndNameless =>
        !HasPropertyName &&
        X.IsZeroAndNameless &&
        Y.IsZeroAndNameless &&
        Z.IsZeroAndNameless &&
        W.IsZeroAndNameless;
}

/// <summary>
/// Per-render-target blend factors, blend operations, and color write mask.
/// </summary>
public sealed record ShaderRtBlendState(
    ShaderFloatValue SrcBlend,
    ShaderFloatValue DestBlend,
    ShaderFloatValue SrcBlendAlpha,
    ShaderFloatValue DestBlendAlpha,
    ShaderFloatValue BlendOp,
    ShaderFloatValue BlendOpAlpha,
    ShaderFloatValue ColMask)
{
    public static ShaderRtBlendState Default { get; } = new(
        new ShaderFloatValue(1f),  // One
        new ShaderFloatValue(0f),  // Zero
        new ShaderFloatValue(1f),  // One
        new ShaderFloatValue(0f),  // Zero
        new ShaderFloatValue(0f),  // Add
        new ShaderFloatValue(0f),  // Add
        new ShaderFloatValue(15f)); // All (RGBA)
}

/// <summary>
/// Stencil test actions and comparison function for a face selection.
/// </summary>
public sealed record ShaderStencilOpState(
    ShaderFloatValue Pass,
    ShaderFloatValue Fail,
    ShaderFloatValue ZFail,
    ShaderFloatValue Comp)
{
    public static ShaderStencilOpState Default { get; } = new(
        new ShaderFloatValue(0f),  // Keep
        new ShaderFloatValue(0f),  // Keep
        new ShaderFloatValue(0f),  // Keep
        new ShaderFloatValue(8f)); // Always
}

/// <summary>
/// Complete stencil block configuration for a ShaderLab pass.
/// </summary>
public sealed record ShaderStencilState(
    ShaderFloatValue Ref,
    ShaderFloatValue ReadMask,
    ShaderFloatValue WriteMask,
    ShaderStencilOpState Op,
    ShaderStencilOpState OpFront,
    ShaderStencilOpState OpBack)
{
    public static ShaderStencilState Default { get; } = new(
        new ShaderFloatValue(0f),
        new ShaderFloatValue(255f),
        new ShaderFloatValue(255f),
        ShaderStencilOpState.Default,
        ShaderStencilOpState.Default,
        ShaderStencilOpState.Default);
}

/// <summary>
/// Legacy fixed-function fog overrides serialized in SerializedShaderState.
/// </summary>
public sealed record ShaderFogState(
    int Mode,
    ShaderVectorValue Color,
    ShaderFloatValue Start,
    ShaderFloatValue End,
    ShaderFloatValue Density)
{
    public static ShaderFogState Default { get; } = new(
        -1, // Unknown / inherit project settings
        ShaderVectorValue.Zero,
        new ShaderFloatValue(0f),
        new ShaderFloatValue(0f),
        new ShaderFloatValue(0f));
}

/// <summary>
/// Fixed-function render state captured for a ShaderLab pass.
/// </summary>
public sealed record ShaderRenderState(
    ShaderFloatValue? Cull = null,
    ShaderFloatValue? ZWrite = null,
    ShaderFloatValue? ZTest = null,
    ShaderFloatValue? ZClip = null,
    ShaderFloatValue? Conservative = null,
    ShaderFloatValue? OffsetFactor = null,
    ShaderFloatValue? OffsetUnits = null,
    ShaderFloatValue? AlphaToMask = null,
    bool RtSeparateBlend = false,
    IReadOnlyList<ShaderRtBlendState>? RtBlends = null,
    ShaderStencilState? Stencil = null,
    ShaderFogState? Fog = null,
    bool Lighting = false,
    string StateName = "",
    IReadOnlyDictionary<string, string>? StateTags = null,
    int StateLod = 0)
{
    public static ShaderRenderState Default { get; } = new();

    public bool Equals(ShaderRenderState? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;

        return EqualityComparer<ShaderFloatValue?>.Default.Equals(Cull, other.Cull)
            && EqualityComparer<ShaderFloatValue?>.Default.Equals(ZWrite, other.ZWrite)
            && EqualityComparer<ShaderFloatValue?>.Default.Equals(ZTest, other.ZTest)
            && EqualityComparer<ShaderFloatValue?>.Default.Equals(ZClip, other.ZClip)
            && EqualityComparer<ShaderFloatValue?>.Default.Equals(Conservative, other.Conservative)
            && EqualityComparer<ShaderFloatValue?>.Default.Equals(OffsetFactor, other.OffsetFactor)
            && EqualityComparer<ShaderFloatValue?>.Default.Equals(OffsetUnits, other.OffsetUnits)
            && EqualityComparer<ShaderFloatValue?>.Default.Equals(AlphaToMask, other.AlphaToMask)
            && RtSeparateBlend == other.RtSeparateBlend
            && SequencesEqual(RtBlends, other.RtBlends)
            && EqualityComparer<ShaderStencilState?>.Default.Equals(Stencil, other.Stencil)
            && EqualityComparer<ShaderFogState?>.Default.Equals(Fog, other.Fog)
            && Lighting == other.Lighting
            && string.Equals(StateName, other.StateName, StringComparison.Ordinal)
            && DictionariesEqual(StateTags, other.StateTags)
            && StateLod == other.StateLod;
    }

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(Cull);
        hc.Add(ZWrite);
        hc.Add(ZTest);
        hc.Add(ZClip);
        hc.Add(Conservative);
        hc.Add(OffsetFactor);
        hc.Add(OffsetUnits);
        hc.Add(AlphaToMask);
        hc.Add(RtSeparateBlend);
        if (RtBlends is not null)
        {
            foreach (ShaderRtBlendState b in RtBlends)
            {
                hc.Add(b);
            }
        }
        hc.Add(Stencil);
        hc.Add(Fog);
        hc.Add(Lighting);
        hc.Add(StateName, StringComparer.Ordinal);
        hc.Add(StateLod);
        if (StateTags is not null)
        {
            hc.Add(StateTags.Count);
        }
        return hc.ToHashCode();
    }

    private static bool SequencesEqual(
        IReadOnlyList<ShaderRtBlendState>? a,
        IReadOnlyList<ShaderRtBlendState>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        return a.SequenceEqual(b);
    }

    private static bool DictionariesEqual(
        IReadOnlyDictionary<string, string>? a,
        IReadOnlyDictionary<string, string>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (a.Count != b.Count) return false;
        foreach (var kv in a)
        {
            if (!b.TryGetValue(kv.Key, out string? otherVal) ||
                !string.Equals(kv.Value, otherVal, StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }
}

/// <summary>
/// Serialized ShaderDependency ("Dependency" directive) pair.
/// </summary>
public sealed record ShaderDependency(string From, string To);

/// <summary>
/// Serialized per-render-pipeline custom editor override (Unity 2021.1+).
/// </summary>
public sealed record CustomEditorForRenderPipeline(string CustomEditorName, string RenderPipelineType);

/// <summary>
/// Serialized shader reflection parameter records (retained for Stage 5 name restoration).
/// </summary>
public sealed record ShaderVectorParam(
    string Name,
    int NameIndex,
    int ByteOffset,
    int ArraySize,
    sbyte DataType,
    sbyte Dim);

public sealed record ShaderMatrixParam(
    string Name,
    int NameIndex,
    int ByteOffset,
    int ArraySize,
    sbyte DataType,
    sbyte RowCount);

public sealed record ShaderStructParam(
    string Name,
    int NameIndex,
    int ByteOffset,
    int ArraySize,
    int StructSize,
    IReadOnlyList<ShaderMatrixParam> MatrixParams,
    IReadOnlyList<ShaderVectorParam> VectorParams);

public sealed record ShaderConstantBuffer(
    string Name,
    int NameIndex,
    int SizeBytes,
    bool IsPartialCb,
    IReadOnlyList<ShaderMatrixParam> MatrixParams,
    IReadOnlyList<ShaderVectorParam> VectorParams,
    IReadOnlyList<ShaderStructParam> StructParams);

public sealed record ShaderConstantBufferBinding(
    string Name,
    int NameIndex,
    int BindIndex,
    int ArraySize);

public sealed record ShaderTextureParam(
    string Name,
    int NameIndex,
    int BindIndex,
    int SamplerIndex,
    bool MultiSampled,
    sbyte Dim);

public sealed record ShaderBufferParam(
    string Name,
    int NameIndex,
    int BindIndex);

public sealed record ShaderUavParam(
    string Name,
    int NameIndex,
    int BindIndex,
    int OriginalIndex);

public sealed record ShaderSamplerParam(
    int SamplerFlags,
    int BindPoint);

public sealed record ShaderProgramParameters(
    IReadOnlyList<ShaderVectorParam> VectorParams,
    IReadOnlyList<ShaderMatrixParam> MatrixParams,
    IReadOnlyList<ShaderTextureParam> TextureParams,
    IReadOnlyList<ShaderBufferParam> BufferParams,
    IReadOnlyList<ShaderConstantBuffer> ConstantBuffers,
    IReadOnlyList<ShaderConstantBufferBinding> ConstantBufferBindings,
    IReadOnlyList<ShaderUavParam> UavParams,
    IReadOnlyList<ShaderSamplerParam> Samplers)
{
    public static ShaderProgramParameters Empty { get; } = new([], [], [], [], [], [], [], []);
}

/// <summary>
/// A compiled shader program variant for a specific stage, graphics API, and keyword set.
/// </summary>
public sealed class ShaderProgramVariant
{
    public ShaderStage Stage { get; init; }
    public GraphicsBackend GraphicsApi { get; init; }
    public string GraphicsApiLabel { get; init; } = string.Empty;
    public int GpuPlatformId { get; init; }
    public string GpuPlatformName { get; init; } = string.Empty;
    public int GpuProgramTypeId { get; init; }
    public string GpuProgramTypeName { get; init; } = string.Empty;
    public int SubProgramVersion { get; init; }
    public uint BlobIndex { get; init; }
    public bool IsCombinedStagePayload { get; init; }
    public IReadOnlyList<string> Keywords { get; init; } = Array.Empty<string>();
    public byte[] RawBlob { get; init; } = Array.Empty<byte>();
    public string ProgramHash { get; init; } = string.Empty;
    public ShaderProgramParameters? Parameters { get; init; }
    public string ConvertedHlsl { get; set; } = string.Empty;
    public string RawDisassembly { get; set; } = string.Empty;
    public bool ConversionSucceeded { get; set; }
    public bool IsConverted { get; set; }
    public bool FromCache { get; set; }
    public bool EscalatedToSm5 { get; set; }
    public string? ShaderProfile { get; set; }
    public string? EntryPoint { get; set; }
    public string? ConverterId { get; set; }
    public string? SelectionReason { get; set; }
    public string? UnsupportedReason { get; set; }
    public IReadOnlyList<string> Warnings { get; set; } = Array.Empty<string>();
    public string? ErrorMessage { get; set; }
}

/// <summary>
/// Outcome classification for an assembled single-variant pass.
/// </summary>
public enum PassAssemblyOutcome
{
    Converted,
    PartialFallback,
    FallbackStub,
    Unsupported,
    Empty
}

/// <summary>
/// Assembled single-variant HLSLPROGRAM payload produced for a <see cref="ShaderPass"/>.
/// </summary>
public sealed record AssembledPassResult(
    PassAssemblyOutcome Outcome,
    string HlslProgramBody,
    string SelectedVariantLabel,
    int TotalVariantCount,
    string? VertexBackendSummary,
    string? FragmentBackendSummary,
    string? VertexProfile,
    string? FragmentProfile,
    string? PragmaTarget,
    IReadOnlyList<string> Conflicts,
    IReadOnlyList<string> Warnings,
    string? FailureOrUnsupportedReason);

/// <summary>
/// A pass inside a Unity SubShader.
/// </summary>
public sealed class ShaderPass
{
    public string Name { get; init; } = string.Empty;
    public string PassType { get; init; } = "Pass";
    public string UseName { get; init; } = string.Empty;
    public string TextureName { get; init; } = string.Empty;
    public IReadOnlyDictionary<string, string> Tags { get; init; } = new Dictionary<string, string>();
    public ShaderRenderState RenderState { get; init; } = ShaderRenderState.Default;
    public List<ShaderProgramVariant> Variants { get; init; } = new();
    public AssembledPassResult? AssembledPass { get; set; }
}

/// <summary>
/// A SubShader block inside a parsed Unity Shader.
/// </summary>
public sealed class ShaderSubShader
{
    public int Lod { get; init; }
    public IReadOnlyDictionary<string, string> Tags { get; init; } = new Dictionary<string, string>();
    public List<ShaderPass> Passes { get; init; } = new();
}

/// <summary>
/// Top-level model representing a Unity Shader asset and its parsed/reconstructed variants.
/// </summary>
public sealed class ParsedShader
{
    public string Name { get; init; } = string.Empty;
    public string UnityVersion { get; init; } = string.Empty;
    public string SourceFile { get; init; } = string.Empty;
    public string ParseMode { get; init; } = string.Empty;
    public IReadOnlyList<ShaderProperty> Properties { get; init; } = Array.Empty<ShaderProperty>();
    public IReadOnlyList<ShaderSubShader> SubShaders { get; init; } = Array.Empty<ShaderSubShader>();
    public string FallbackName { get; init; } = string.Empty;
    public string CustomEditorName { get; init; } = string.Empty;
    public IReadOnlyList<ShaderDependency> Dependencies { get; init; } = Array.Empty<ShaderDependency>();
    public IReadOnlyList<CustomEditorForRenderPipeline> CustomEditorForRenderPipelines { get; init; } = Array.Empty<CustomEditorForRenderPipeline>();
    public bool DisableNoSubshadersMessage { get; init; }
    public string? LegacyScript { get; init; }
    public IReadOnlyList<GraphicsBackend> BackendsPresent { get; init; } = Array.Empty<GraphicsBackend>();
    public IReadOnlyDictionary<GraphicsBackend, int> VariantCountsByBackend { get; init; } = new Dictionary<GraphicsBackend, int>();
    public ShaderStatus Status { get; set; }
    public ShaderClassification Classification { get; set; } = ShaderClassification.Unknown;
    public string ReconstructedShaderLab { get; set; } = string.Empty;
    public IReadOnlyList<ShaderProgramVariant> Variants { get; init; } = Array.Empty<ShaderProgramVariant>();
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    public string? FailureReason { get; set; }
    public string? FailingField { get; set; }
    public long? FailingOffset { get; set; }
    public long? ExpectedByteSize { get; set; }
    public byte[] UnparsedTrailer { get; init; } = Array.Empty<byte>();
    public string? ClassDatabaseFallbackReason { get; init; }
}

/// <summary>
/// Result returned by an <see cref="Interfaces.IBackendConverter"/> implementation.
/// </summary>
public sealed record ConversionResult(
    string Hlsl,
    bool Success,
    IReadOnlyList<string> Warnings,
    string RawDisassembly,
    string? ErrorMessage = null,
    GraphicsBackend SourceBackend = GraphicsBackend.Unknown,
    ShaderStage Stage = ShaderStage.Vertex,
    string ShaderProfile = "",
    bool EscalatedToSm5 = false,
    IReadOnlyList<string>? Keywords = null,
    string? UnsupportedReason = null,
    string? ConverterId = null,
    string? EntryPoint = null,
    bool FromCache = false,
    int UnresolvedSemanticsCount = 0);

/// <summary>
/// Progress report payload for background load and export operations.
/// </summary>
public sealed record LoadProgress(int Completed, int Total, string Message);

/// <summary>
/// Summary returned after exporting reconstructed .shader files.
/// </summary>
public sealed record ExportSummary(
    int ExportedCount,
    int FailedCount,
    IReadOnlyList<string> WrittenFiles,
    IReadOnlyList<string> Errors,
    int SkippedCount = 0,
    string? ReportPath = null,
    IReadOnlyList<string>? Collisions = null);
