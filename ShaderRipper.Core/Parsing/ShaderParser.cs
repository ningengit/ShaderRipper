using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderRipper.Core.Analysis;
using ShaderRipper.Core.Export;
using ShaderRipper.Core.Models;
using UnityVersion = ShaderRipper.Core.Models.UnityVersion;

namespace ShaderRipper.Core.Parsing;

/// <summary>
/// Parses Unity Shader (ClassID 48) assets via AssetsTools.NET TypeTrees (primary)
/// or our version-branched binary reader from docs/ShaderFormat.md (fallback when TypeTree is absent).
/// Performs a mandatory exact byte-size self-check on every parsed object.
/// </summary>
public sealed partial class ShaderParser
{
    private static readonly ShaderLabWriter DefaultWriter = new();

    private sealed record ExtractedSubProgramRef(
        ShaderStage Stage,
        int PassIndex,
        uint BlobIndex,
        int RawGpuProgramType,
        IReadOnlyList<string> Keywords,
        ShaderProgramParameters? Parameters = null,
        uint? ParameterBlobIndex = null);

    private sealed record ExtractedShaderData(
        string Name,
        IReadOnlyList<ShaderProperty> Properties,
        IReadOnlyList<ShaderSubShader> SubShaders,
        IReadOnlyList<ExtractedSubProgramRef> SubProgramRefs,
        uint[] Platforms,
        uint[][] Offsets,
        uint[][] CompressedLengths,
        uint[][] DecompressedLengths,
        byte[] CompressedBlob,
        bool IsLegacy53Or54,
        string? LegacyScript,
        IReadOnlySet<(int RawGpuProgramType, uint BlobIndex)>? ParameterBlobRefs = null,
        string FallbackName = "",
        string CustomEditorName = "",
        IReadOnlyList<ShaderDependency>? Dependencies = null,
        IReadOnlyList<CustomEditorForRenderPipeline>? CustomEditorForRenderPipelines = null,
        bool DisableNoSubshadersMessage = false);

    public ParsedShader ParseFromTypeTree(
        AssetsManager manager,
        AssetsFileInstance assetsInst,
        AssetFileInfo info,
        string sourceFile,
        UnityVersion unityVersion,
        string parseMode = "TypeTree")
    {
        long startPos = info.GetAbsoluteByteOffset(assetsInst.file);
        string fallbackName = $"Shader_{info.PathId}";

        if (info.ByteSize == 0)
        {
            return BuildSkippedShader(fallbackName, unityVersion, sourceFile, parseMode, "Skipped (empty object)");
        }

        try
        {
            AssetTypeTemplateField? template = manager.GetTemplateBaseField(assetsInst, info);
            if (template is null)
            {
                return BuildFailedShader(
                    fallbackName,
                    unityVersion,
                    sourceFile,
                    parseMode,
                    "TypeTree.Template",
                    0,
                    info.ByteSize,
                    $"No TypeTree/ClassDatabase template available for Shader (ClassID 48) on Unity {unityVersion}.");
            }

            AssetsFileReader reader = assetsInst.file.Reader;
            reader.Position = startPos;
            AssetTypeValueField root = template.MakeValue(reader);
            long consumed = reader.Position - startPos;

            string candidateName = ExtractNameFromTypeTree(root) ?? fallbackName;

            if (consumed != info.ByteSize)
            {
                return BuildFailedShader(
                    candidateName,
                    unityVersion,
                    sourceFile,
                    parseMode,
                    "TypeTree.EndOfObject",
                    consumed,
                    info.ByteSize,
                    $"Byte-size self-check failed: consumed {consumed} of {info.ByteSize} bytes.");
            }

            ExtractedShaderData extracted = ExtractFromTypeTreeRoot(root, unityVersion, fallbackName);
            return BuildVariantsAndResult(extracted, unityVersion, sourceFile, parseMode);
        }
        catch (Exception ex)
        {
            return BuildFailedShader(
                fallbackName,
                unityVersion,
                sourceFile,
                parseMode,
                "TypeTree.Read",
                assetsInst.file.Reader.Position - startPos,
                info.ByteSize,
                ex.Message);
        }
    }

    public ParsedShader ParseFromBinary(byte[] rawObjectBytes, UnityVersion unityVersion, string sourceFile)
    {
        const string parseMode = "BinaryFallback";
        string knownName = "UnknownShader";

        if (rawObjectBytes.Length == 0)
        {
            return BuildSkippedShader("EmptyShader", unityVersion, sourceFile, parseMode, "Skipped (empty object)");
        }

        if (!unityVersion.IsValid)
        {
            return BuildFailedShader(
                knownName,
                unityVersion,
                sourceFile,
                parseMode,
                "UnityVersion",
                0,
                rawObjectBytes.Length,
                $"Unrecognized Unity version '{unityVersion.Raw}'.");
        }

        if (unityVersion.IsLessThan(5, 3))
        {
            return BuildUnsupportedShader(
                knownName,
                unityVersion,
                sourceFile,
                parseMode,
                $"Unsupported Unity version '{unityVersion}' (< 5.3 layout is undocumented).");
        }

        if (unityVersion.IsAtLeast(6000, 6))
        {
            return BuildUnsupportedShader(
                knownName,
                unityVersion,
                sourceFile,
                parseMode,
                $"Unsupported Unity version (pre-release): {unityVersion}");
        }

        var reader = new BinaryParseReader(rawObjectBytes);
        try
        {
            ExtractedShaderData extracted = unityVersion.IsLessThan(5, 5)
                ? ReadBinary53Or54(reader, ref knownName)
                : ReadBinary55Plus(reader, unityVersion, ref knownName);

            if (reader.Position != rawObjectBytes.Length)
            {
                int remaining = rawObjectBytes.Length - reader.Position;
                if (unityVersion.IsAtLeast(6000, 0) && unityVersion.IsLessThan(6000, 6) && remaining == 24)
                {
                    byte[] trailer = rawObjectBytes.AsSpan(reader.Position, 24).ToArray();
                    return BuildVariantsAndResult(
                        extracted,
                        unityVersion,
                        sourceFile,
                        parseMode,
                        trailer,
                        ["Unparsed 24-byte trailer after m_ShaderIsBaked preserved in UnparsedTrailer (layout unknown)."]);
                }

                return BuildFailedShader(
                    extracted.Name,
                    unityVersion,
                    sourceFile,
                    parseMode,
                    "Shader.EndOfObject",
                    reader.Position,
                    rawObjectBytes.Length,
                    $"Byte-size self-check failed at Shader.EndOfObject: consumed {reader.Position} of {rawObjectBytes.Length} bytes ({remaining} bytes remaining).");
            }

            return BuildVariantsAndResult(extracted, unityVersion, sourceFile, parseMode);
        }
        catch (ShaderBinaryParseException ex)
        {
            string reason = unityVersion.Major == 5 && unityVersion.Minor == 6
                ? $"Unsupported Unity 5.6.x stripped binary layout (use classdata.tpk or a TypeTree-enabled bundle): {ex.Message}"
                : ex.Message;

            return BuildFailedShader(
                knownName,
                unityVersion,
                sourceFile,
                parseMode,
                ex.FieldName,
                ex.Offset,
                ex.ExpectedSize,
                reason);
        }
        catch (Exception ex)
        {
            string reason = unityVersion.Major == 5 && unityVersion.Minor == 6
                ? $"Unsupported Unity 5.6.x stripped binary layout (use classdata.tpk or a TypeTree-enabled bundle): {ex.Message}"
                : ex.Message;

            return BuildFailedShader(
                knownName,
                unityVersion,
                sourceFile,
                parseMode,
                reader.CurrentField,
                reader.Position,
                rawObjectBytes.Length,
                reason);
        }
    }

    // -------------------------------------------------------------------------
    // TypeTree Extraction
    // -------------------------------------------------------------------------

    private static string? ExtractNameFromTypeTree(AssetTypeValueField root)
    {
        AssetTypeValueField parsedForm = root["m_ParsedForm"];
        if (!parsedForm.IsDummy)
        {
            AssetTypeValueField pfName = parsedForm["m_Name"];
            if (!pfName.IsDummy && !string.IsNullOrWhiteSpace(pfName.AsString))
            {
                return pfName.AsString;
            }
        }

        AssetTypeValueField nameField = root["m_Name"];
        return !nameField.IsDummy && !string.IsNullOrWhiteSpace(nameField.AsString)
            ? nameField.AsString
            : null;
    }

    private static ExtractedShaderData ExtractFromTypeTreeRoot(
        AssetTypeValueField root,
        UnityVersion unityVersion,
        string fallbackName)
    {
        string shaderName = ExtractNameFromTypeTree(root) ?? fallbackName;
        AssetTypeValueField parsedForm = root["m_ParsedForm"];

        if (parsedForm.IsDummy)
        {
            // Unity 5.3 - 5.4 layout
            string script = root["m_Script"].IsDummy ? string.Empty : root["m_Script"].AsString;
            string legacyName = ExtractShaderNameFromScript(script) ?? shaderName;
            uint decompSize = root["decompressedSize"].IsDummy ? 0u : root["decompressedSize"].AsUInt;
            byte[] blob = ReadByteArrayFromTypeTree(root["m_SubProgramBlob"]);
            uint[] legacyPlatforms = ExtractLegacyPlatformFromScript(script);

            return new ExtractedShaderData(
                legacyName,
                Array.Empty<ShaderProperty>(),
                Array.Empty<ShaderSubShader>(),
                Array.Empty<ExtractedSubProgramRef>(),
                legacyPlatforms,
                [[0u]],
                [[(uint)blob.Length]],
                [[decompSize]],
                blob,
                IsLegacy53Or54: true,
                LegacyScript: script);
        }

        var properties = ReadPropertiesFromTypeTree(SafeGet(parsedForm, "m_PropInfo"));
        string[] globalKeywordNames = ReadStringArrayFromTypeTree(SafeGet(parsedForm, "m_KeywordNames"));

        var subShaders = new List<ShaderSubShader>();
        var subProgramRefs = new List<ExtractedSubProgramRef>();
        var parameterBlobRefs = new HashSet<(int RawGpuProgramType, uint BlobIndex)>();
        int globalPassIndex = 0;

        AssetTypeValueField subShadersField = SafeGet(parsedForm, "m_SubShaders", "Array");
        if (!subShadersField.IsDummy)
        {
            foreach (AssetTypeValueField ssField in subShadersField.Children)
            {
                AssetTypeValueField lodField = SafeGet(ssField, "m_LOD");
                int lod = lodField.IsDummy ? 0 : lodField.AsInt;
                var ssTags = ReadTagMapFromTypeTree(SafeGet(ssField, "m_Tags"));
                var passes = new List<ShaderPass>();

                AssetTypeValueField passesField = SafeGet(ssField, "m_Passes", "Array");
                if (!passesField.IsDummy)
                {
                    foreach (AssetTypeValueField passField in passesField.Children)
                    {
                        var nameIndices = ReadNameIndexMapFromTypeTree(SafeGet(passField, "m_NameIndices"));
                        AssetTypeValueField passTypeField = SafeGet(passField, "m_Type");
                        int passTypeInt = passTypeField.IsDummy ? 0 : passTypeField.AsInt;
                        string passType = passTypeInt switch { 1 => "UsePass", 2 => "GrabPass", _ => "Pass" };
                        var state = ReadRenderStateFromTypeTree(SafeGet(passField, "m_State"));
                        AssetTypeValueField useNameField = SafeGet(passField, "m_UseName");
                        string useName = useNameField.IsDummy ? string.Empty : useNameField.AsString;
                        AssetTypeValueField passNameField = SafeGet(passField, "m_Name");
                        string rawPassName = passNameField.IsDummy ? string.Empty : passNameField.AsString;
                        AssetTypeValueField texNameField = SafeGet(passField, "m_TextureName");
                        string textureName = texNameField.IsDummy ? string.Empty : texNameField.AsString;
                        var rawPassTags = ReadTagMapFromTypeTree(SafeGet(passField, "m_Tags"));

                        string effectiveName = !string.IsNullOrEmpty(state.StateName) ? state.StateName : rawPassName;
                        IReadOnlyDictionary<string, string> effectiveTags = passType == "Pass"
                            ? (state.StateTags is { Count: > 0 } ? state.StateTags : rawPassTags)
                            : (rawPassTags.Count > 0 ? rawPassTags : (state.StateTags ?? rawPassTags));

                        passes.Add(new ShaderPass
                        {
                            Name = effectiveName,
                            PassType = passType,
                            UseName = useName,
                            TextureName = textureName,
                            Tags = effectiveTags,
                            RenderState = state
                        });

                        ExtractProgramRefsFromTypeTree(GetFieldEither(passField, "progVertex", "ProgVertex"), ShaderStage.Vertex, globalPassIndex, globalKeywordNames, nameIndices, subProgramRefs, parameterBlobRefs);
                        ExtractProgramRefsFromTypeTree(GetFieldEither(passField, "progFragment", "ProgFragment"), ShaderStage.Fragment, globalPassIndex, globalKeywordNames, nameIndices, subProgramRefs, parameterBlobRefs);
                        ExtractProgramRefsFromTypeTree(GetFieldEither(passField, "progGeometry", "ProgGeometry"), ShaderStage.Geometry, globalPassIndex, globalKeywordNames, nameIndices, subProgramRefs, parameterBlobRefs);
                        ExtractProgramRefsFromTypeTree(GetFieldEither(passField, "progHull", "ProgHull"), ShaderStage.Hull, globalPassIndex, globalKeywordNames, nameIndices, subProgramRefs, parameterBlobRefs);
                        ExtractProgramRefsFromTypeTree(GetFieldEither(passField, "progDomain", "ProgDomain"), ShaderStage.Domain, globalPassIndex, globalKeywordNames, nameIndices, subProgramRefs, parameterBlobRefs);
                        ExtractProgramRefsFromTypeTree(GetFieldEither(passField, "progRayTracing", "ProgRayTracing"), ShaderStage.RayTracing, globalPassIndex, globalKeywordNames, nameIndices, subProgramRefs, parameterBlobRefs);

                        globalPassIndex++;
                    }
                }

                subShaders.Add(new ShaderSubShader { Lod = lod, Tags = ssTags, Passes = passes });
            }
        }

        AssetTypeValueField customEditorField = SafeGet(parsedForm, "m_CustomEditorName");
        string customEditorName = customEditorField.IsDummy ? string.Empty : customEditorField.AsString;
        AssetTypeValueField fallbackField = SafeGet(parsedForm, "m_FallbackName");
        string shaderFallbackName = fallbackField.IsDummy ? string.Empty : fallbackField.AsString;
        var dependencies = ReadDependenciesFromTypeTree(SafeGet(parsedForm, "m_Dependencies", "Array"));
        var customEditorsRp = ReadCustomEditorsRpFromTypeTree(SafeGet(parsedForm, "m_CustomEditorForRenderPipelines", "Array"));
        AssetTypeValueField disableNoSsField = SafeGet(parsedForm, "m_DisableNoSubshadersMessage");
        bool disableNoSubshadersMessage = !disableNoSsField.IsDummy && disableNoSsField.AsBool;

        uint[] platforms = ReadUIntArrayFromTypeTree(SafeGet(root, "platforms", "Array"));
        uint[][] offsets = ReadBlobIndexMatrixFromTypeTree(SafeGet(root, "offsets", "Array"));
        uint[][] compLens = ReadBlobIndexMatrixFromTypeTree(SafeGet(root, "compressedLengths", "Array"));
        uint[][] decompLens = ReadBlobIndexMatrixFromTypeTree(SafeGet(root, "decompressedLengths", "Array"));
        byte[] compressedBlob = ReadByteArrayFromTypeTree(SafeGet(root, "compressedBlob"));

        return new ExtractedShaderData(
            shaderName,
            properties,
            subShaders,
            subProgramRefs,
            platforms,
            offsets,
            compLens,
            decompLens,
            compressedBlob,
            IsLegacy53Or54: false,
            LegacyScript: null,
            ParameterBlobRefs: parameterBlobRefs,
            FallbackName: shaderFallbackName,
            CustomEditorName: customEditorName,
            Dependencies: dependencies,
            CustomEditorForRenderPipelines: customEditorsRp,
            DisableNoSubshadersMessage: disableNoSubshadersMessage);
    }

    private static void ExtractProgramRefsFromTypeTree(
        AssetTypeValueField progField,
        ShaderStage stage,
        int passIndex,
        string[] shaderKeywordNames,
        Dictionary<int, string> passNameIndices,
        List<ExtractedSubProgramRef> target,
        HashSet<(int RawGpuProgramType, uint BlobIndex)> parameterBlobRefs)
    {
        if (progField.IsDummy)
        {
            return;
        }

        ShaderProgramParameters? cp = ReadParametersFromTypeTree(SafeGet(progField, "m_CommonParameters"), passNameIndices);

        AssetTypeValueField playerSubProgs = SafeGet(progField, "m_PlayerSubPrograms", "Array");
        if (!playerSubProgs.IsDummy && playerSubProgs.Children.Count > 0)
        {
            AssetTypeValueField paramBlobIndices = SafeGet(progField, "m_ParameterBlobIndices", "Array");
            for (int t = 0; t < playerSubProgs.Children.Count; t++)
            {
                AssetTypeValueField items = SafeGet(playerSubProgs.Children[t], "Array");
                if (items.IsDummy)
                {
                    continue;
                }

                AssetTypeValueField paramItems = !paramBlobIndices.IsDummy && t < paramBlobIndices.Children.Count
                    ? SafeGet(paramBlobIndices.Children[t], "Array")
                    : AssetTypeValueField.DUMMY_FIELD;

                for (int idx = 0; idx < items.Children.Count; idx++)
                {
                    AssetTypeValueField sp = items.Children[idx];
                    uint blobIndex = SafeGet(sp, "m_BlobIndex").AsUInt;
                    int gpuProgType = SafeGet(sp, "m_GpuProgramType").AsInt;
                    var kws = ResolveKeywordIndices(SafeGet(sp, "m_KeywordIndices", "Array"), shaderKeywordNames, passNameIndices);
                    uint? pbiVal = null;

                    if (!paramItems.IsDummy && idx < paramItems.Children.Count)
                    {
                        uint pbi = paramItems.Children[idx].AsUInt;
                        pbiVal = pbi;
                        parameterBlobRefs.Add((gpuProgType, pbi));
                    }

                    target.Add(new ExtractedSubProgramRef(stage, passIndex, blobIndex, gpuProgType, kws, cp, pbiVal));
                }
            }
            return;
        }

        AssetTypeValueField subProgs = SafeGet(progField, "m_SubPrograms", "Array");
        if (!subProgs.IsDummy)
        {
            foreach (AssetTypeValueField sp in subProgs.Children)
            {
                uint blobIndex = SafeGet(sp, "m_BlobIndex").AsUInt;
                int gpuProgType = SafeGet(sp, "m_GpuProgramType").AsInt;
                var kws = new List<string>();
                kws.AddRange(ResolveKeywordIndices(SafeGet(sp, "m_GlobalKeywordIndices", "Array"), shaderKeywordNames, passNameIndices));
                kws.AddRange(ResolveKeywordIndices(SafeGet(sp, "m_LocalKeywordIndices", "Array"), shaderKeywordNames, passNameIndices));
                kws.AddRange(ResolveKeywordIndices(SafeGet(sp, "m_KeywordIndices", "Array"), shaderKeywordNames, passNameIndices));
                AssetTypeValueField paramsNode = SafeGet(sp, "m_Parameters");
                ShaderProgramParameters? spParams = ReadParametersFromTypeTree(paramsNode.IsDummy ? sp : paramsNode, passNameIndices) ?? cp;
                target.Add(new ExtractedSubProgramRef(stage, passIndex, blobIndex, gpuProgType, kws, spParams));
            }
        }
    }

    private static ShaderProgramParameters? ReadParametersFromTypeTree(
        AssetTypeValueField paramsField,
        Dictionary<int, string> nameIndices)
    {
        if (paramsField.IsDummy)
        {
            return null;
        }

        string ResolveName(int idx) => nameIndices.TryGetValue(idx, out string? n) ? n : string.Empty;

        var vecs = ReadVectorParamsFromTypeTree(SafeGet(paramsField, "m_VectorParams", "Array"), ResolveName);
        var mats = ReadMatrixParamsFromTypeTree(SafeGet(paramsField, "m_MatrixParams", "Array"), ResolveName);

        var texs = new List<ShaderTextureParam>();
        AssetTypeValueField texArr = SafeGet(paramsField, "m_TextureParams", "Array");
        if (!texArr.IsDummy)
        {
            foreach (AssetTypeValueField f in texArr.Children)
            {
                int nameIdx = SafeGet(f, "m_NameIndex").AsInt;
                int bindIdx = SafeGet(f, "m_Index").AsInt;
                AssetTypeValueField sampField = SafeGet(f, "m_SamplerIndex");
                int sampIdx = sampField.IsDummy ? -1 : sampField.AsInt;
                AssetTypeValueField msField = SafeGet(f, "m_MultiSampled");
                bool ms = !msField.IsDummy && msField.AsBool;
                sbyte dim = (sbyte)SafeGet(f, "m_Dim").AsInt;
                texs.Add(new ShaderTextureParam(ResolveName(nameIdx), nameIdx, bindIdx, sampIdx, ms, dim));
            }
        }

        var bufs = new List<ShaderBufferParam>();
        AssetTypeValueField bufArr = SafeGet(paramsField, "m_BufferParams", "Array");
        if (!bufArr.IsDummy)
        {
            foreach (AssetTypeValueField f in bufArr.Children)
            {
                int nameIdx = SafeGet(f, "m_NameIndex").AsInt;
                int bindIdx = SafeGet(f, "m_Index").AsInt;
                bufs.Add(new ShaderBufferParam(ResolveName(nameIdx), nameIdx, bindIdx));
            }
        }

        var cbs = new List<ShaderConstantBuffer>();
        AssetTypeValueField cbArr = SafeGet(paramsField, "m_ConstantBuffers", "Array");
        if (!cbArr.IsDummy)
        {
            foreach (AssetTypeValueField f in cbArr.Children)
            {
                int nameIdx = SafeGet(f, "m_NameIndex").AsInt;
                var cbMats = ReadMatrixParamsFromTypeTree(SafeGet(f, "m_MatrixParams", "Array"), ResolveName);
                var cbVecs = ReadVectorParamsFromTypeTree(SafeGet(f, "m_VectorParams", "Array"), ResolveName);
                var cbStructs = new List<ShaderStructParam>();
                AssetTypeValueField stArr = SafeGet(f, "m_StructParams", "Array");
                if (!stArr.IsDummy)
                {
                    foreach (AssetTypeValueField sf in stArr.Children)
                    {
                        int sNameIdx = SafeGet(sf, "m_NameIndex").AsInt;
                        int sIdx = SafeGet(sf, "m_Index").AsInt;
                        int sArrSz = SafeGet(sf, "m_ArraySize").AsInt;
                        int sSize = SafeGet(sf, "m_StructSize").AsInt;
                        var sMats = ReadMatrixParamsFromTypeTree(SafeGet(sf, "m_MatrixParams", "Array"), ResolveName);
                        var sVecs = ReadVectorParamsFromTypeTree(SafeGet(sf, "m_VectorParams", "Array"), ResolveName);
                        cbStructs.Add(new ShaderStructParam(ResolveName(sNameIdx), sNameIdx, sIdx, sArrSz, sSize, sMats, sVecs));
                    }
                }
                int sizeBytes = SafeGet(f, "m_Size").AsInt;
                AssetTypeValueField partialField = SafeGet(f, "m_IsPartialCB");
                bool isPartial = !partialField.IsDummy && partialField.AsBool;
                cbs.Add(new ShaderConstantBuffer(ResolveName(nameIdx), nameIdx, sizeBytes, isPartial, cbMats, cbVecs, cbStructs));
            }
        }

        var cbBindings = new List<ShaderConstantBufferBinding>();
        AssetTypeValueField cbbArr = SafeGet(paramsField, "m_ConstantBufferBindings", "Array");
        if (!cbbArr.IsDummy)
        {
            foreach (AssetTypeValueField f in cbbArr.Children)
            {
                int nameIdx = SafeGet(f, "m_NameIndex").AsInt;
                int bindIdx = SafeGet(f, "m_Index").AsInt;
                AssetTypeValueField arrField = SafeGet(f, "m_ArraySize");
                int arrSz = arrField.IsDummy ? 1 : arrField.AsInt;
                cbBindings.Add(new ShaderConstantBufferBinding(ResolveName(nameIdx), nameIdx, bindIdx, arrSz));
            }
        }

        var uavs = new List<ShaderUavParam>();
        AssetTypeValueField uavArr = SafeGet(paramsField, "m_UAVParams", "Array");
        if (!uavArr.IsDummy)
        {
            foreach (AssetTypeValueField f in uavArr.Children)
            {
                int nameIdx = SafeGet(f, "m_NameIndex").AsInt;
                int bindIdx = SafeGet(f, "m_Index").AsInt;
                int origIdx = SafeGet(f, "m_OriginalIndex").AsInt;
                uavs.Add(new ShaderUavParam(ResolveName(nameIdx), nameIdx, bindIdx, origIdx));
            }
        }

        var samps = new List<ShaderSamplerParam>();
        AssetTypeValueField sampArr = SafeGet(paramsField, "m_Samplers", "Array");
        if (!sampArr.IsDummy)
        {
            foreach (AssetTypeValueField f in sampArr.Children)
            {
                int flags = SafeGet(f, "sampler").AsInt;
                int bindPoint = SafeGet(f, "bindPoint").AsInt;
                samps.Add(new ShaderSamplerParam(flags, bindPoint));
            }
        }

        if (vecs.Count == 0 && mats.Count == 0 && texs.Count == 0 && bufs.Count == 0 &&
            cbs.Count == 0 && cbBindings.Count == 0 && uavs.Count == 0 && samps.Count == 0)
        {
            return null;
        }

        return new ShaderProgramParameters(vecs, mats, texs, bufs, cbs, cbBindings, uavs, samps);
    }

    private static List<ShaderVectorParam> ReadVectorParamsFromTypeTree(AssetTypeValueField arr, Func<int, string> resolveName)
    {
        var list = new List<ShaderVectorParam>();
        if (arr.IsDummy) return list;
        foreach (AssetTypeValueField f in arr.Children)
        {
            int nameIdx = SafeGet(f, "m_NameIndex").AsInt;
            list.Add(new ShaderVectorParam(
                resolveName(nameIdx),
                nameIdx,
                SafeGet(f, "m_Index").AsInt,
                SafeGet(f, "m_ArraySize").AsInt,
                (sbyte)SafeGet(f, "m_Type").AsInt,
                (sbyte)SafeGet(f, "m_Dim").AsInt));
        }
        return list;
    }

    private static List<ShaderMatrixParam> ReadMatrixParamsFromTypeTree(AssetTypeValueField arr, Func<int, string> resolveName)
    {
        var list = new List<ShaderMatrixParam>();
        if (arr.IsDummy) return list;
        foreach (AssetTypeValueField f in arr.Children)
        {
            int nameIdx = SafeGet(f, "m_NameIndex").AsInt;
            list.Add(new ShaderMatrixParam(
                resolveName(nameIdx),
                nameIdx,
                SafeGet(f, "m_Index").AsInt,
                SafeGet(f, "m_ArraySize").AsInt,
                (sbyte)SafeGet(f, "m_Type").AsInt,
                (sbyte)SafeGet(f, "m_RowCount").AsInt));
        }
        return list;
    }

    private static List<string> ResolveKeywordIndices(
        AssetTypeValueField arrayField,
        string[] shaderKeywordNames,
        Dictionary<int, string> passNameIndices)
    {
        var result = new List<string>();
        if (arrayField.IsDummy)
        {
            return result;
        }

        foreach (AssetTypeValueField idxField in arrayField.Children)
        {
            int idx = idxField.AsInt;
            if (idx >= 0 && idx < shaderKeywordNames.Length)
            {
                result.Add(shaderKeywordNames[idx]);
            }
            else if (passNameIndices.TryGetValue(idx, out string? name))
            {
                result.Add(name);
            }
        }

        return result;
    }

    private static IReadOnlyList<ShaderProperty> ReadPropertiesFromTypeTree(AssetTypeValueField propInfo)
    {
        var list = new List<ShaderProperty>();
        AssetTypeValueField props = SafeGet(propInfo, "m_Props", "Array");
        if (props.IsDummy)
        {
            return list;
        }

        foreach (AssetTypeValueField p in props.Children)
        {
            AssetTypeValueField nameField = SafeGet(p, "m_Name");
            AssetTypeValueField descField = SafeGet(p, "m_Description");
            AssetTypeValueField typeField = SafeGet(p, "m_Type");
            AssetTypeValueField flagsField = SafeGet(p, "m_Flags");
            string name = nameField.IsDummy ? string.Empty : nameField.AsString;
            string desc = descField.IsDummy ? string.Empty : descField.AsString;
            int type = typeField.IsDummy ? 0 : typeField.AsInt;
            uint flags = flagsField.IsDummy ? 0u : flagsField.AsUInt;
            var attrs = ReadStringArrayFromTypeTree(SafeGet(p, "m_Attributes"));
            AssetTypeValueField texDimField = SafeGet(p, "m_DefTexture", "m_TexDim");
            string typeStr = type switch
            {
                0 => "Color",
                1 => "Vector",
                2 => "Float",
                3 => $"Range({FormatFloat(SafeGet(p, "m_DefValue[1]"))}, {FormatFloat(SafeGet(p, "m_DefValue[2]"))})",
                4 => (texDimField.IsDummy ? 2 : texDimField.AsInt) switch
                {
                    1 => "any",
                    2 => "2D",
                    3 => "3D",
                    4 => "Cube",
                    5 => "2DArray",
                    6 => "CubeArray",
                    _ => "2D"
                },
                5 => "Int",
                _ => $"Type({type})"
            };
            AssetTypeValueField defTexNameField = SafeGet(p, "m_DefTexture", "m_DefaultName");
            string defStr = type switch
            {
                0 or 1 => $"({FormatFloat(SafeGet(p, "m_DefValue[0]"))},{FormatFloat(SafeGet(p, "m_DefValue[1]"))},{FormatFloat(SafeGet(p, "m_DefValue[2]"))},{FormatFloat(SafeGet(p, "m_DefValue[3]"))})",
                4 => $"\"{(defTexNameField.IsDummy ? string.Empty : defTexNameField.AsString)}\" {{}}",
                _ => FormatFloat(SafeGet(p, "m_DefValue[0]"))
            };
            list.Add(new ShaderProperty(name, desc, typeStr, defStr, attrs, flags));
        }

        return list;
    }

    private static string FormatFloat(AssetTypeValueField f) =>
        f.IsDummy ? "0" : f.AsFloat.ToString(CultureInfo.InvariantCulture);

    private static ShaderRenderState ReadRenderStateFromTypeTree(AssetTypeValueField state)
    {
        if (state.IsDummy)
        {
            return ShaderRenderState.Default;
        }

        AssetTypeValueField stateNameField = SafeGet(state, "m_Name");
        string stateName = stateNameField.IsDummy ? string.Empty : stateNameField.AsString;

        var rtBlends = new ShaderRtBlendState[8];
        for (int i = 0; i < 8; i++)
        {
            AssetTypeValueField rt = SafeGet(state, $"rtBlend{i}");
            rtBlends[i] = new ShaderRtBlendState(
                ReadFloatValueFromTypeTree(SafeGet(rt, "srcBlend")),
                ReadFloatValueFromTypeTree(SafeGet(rt, "destBlend")),
                ReadFloatValueFromTypeTree(SafeGet(rt, "srcBlendAlpha")),
                ReadFloatValueFromTypeTree(SafeGet(rt, "destBlendAlpha")),
                ReadFloatValueFromTypeTree(SafeGet(rt, "blendOp")),
                ReadFloatValueFromTypeTree(SafeGet(rt, "blendOpAlpha")),
                ReadFloatValueFromTypeTree(SafeGet(rt, "colMask")));
        }

        bool rtSeparateBlend = SafeGet(state, "rtSeparateBlend").AsBool;
        ShaderFloatValue? zClip = ReadOptionalFloatValueFromTypeTree(SafeGet(state, "zClip"));
        ShaderFloatValue? zTest = ReadOptionalFloatValueFromTypeTree(SafeGet(state, "zTest"));
        ShaderFloatValue? zWrite = ReadOptionalFloatValueFromTypeTree(SafeGet(state, "zWrite"));
        ShaderFloatValue? cull = ReadOptionalFloatValueFromTypeTree(SafeGet(state, "culling"));
        ShaderFloatValue? conservative = ReadOptionalFloatValueFromTypeTree(SafeGet(state, "conservative"));
        ShaderFloatValue? offsetFactor = ReadOptionalFloatValueFromTypeTree(SafeGet(state, "offsetFactor"));
        ShaderFloatValue? offsetUnits = ReadOptionalFloatValueFromTypeTree(SafeGet(state, "offsetUnits"));
        ShaderFloatValue? alphaToMask = ReadOptionalFloatValueFromTypeTree(SafeGet(state, "alphaToMask"));

        var stencil = new ShaderStencilState(
            ReadFloatValueFromTypeTree(SafeGet(state, "stencilRef")),
            ReadFloatValueFromTypeTree(SafeGet(state, "stencilReadMask"), 255f),
            ReadFloatValueFromTypeTree(SafeGet(state, "stencilWriteMask"), 255f),
            ReadStencilOpFromTypeTree(SafeGet(state, "stencilOp")),
            ReadStencilOpFromTypeTree(SafeGet(state, "stencilOpFront")),
            ReadStencilOpFromTypeTree(SafeGet(state, "stencilOpBack")));

        ShaderFloatValue fogStart = ReadFloatValueFromTypeTree(SafeGet(state, "fogStart"));
        ShaderFloatValue fogEnd = ReadFloatValueFromTypeTree(SafeGet(state, "fogEnd"));
        ShaderFloatValue fogDensity = ReadFloatValueFromTypeTree(SafeGet(state, "fogDensity"));
        ShaderVectorValue fogColor = ReadVectorValueFromTypeTree(SafeGet(state, "fogColor"));
        AssetTypeValueField fogModeField = SafeGet(state, "fogMode");
        int fogMode = fogModeField.IsDummy ? -1 : fogModeField.AsInt;
        var fog = new ShaderFogState(fogMode, fogColor, fogStart, fogEnd, fogDensity);

        var stateTags = ReadTagMapFromTypeTree(SafeGet(state, "m_Tags"));
        AssetTypeValueField stateLodField = SafeGet(state, "m_LOD");
        int stateLod = stateLodField.IsDummy ? 0 : stateLodField.AsInt;
        bool lighting = SafeGet(state, "lighting").AsBool;

        return new ShaderRenderState(
            cull,
            zWrite,
            zTest,
            zClip,
            conservative,
            offsetFactor,
            offsetUnits,
            alphaToMask,
            rtSeparateBlend,
            rtBlends,
            stencil,
            fog,
            lighting,
            stateName,
            stateTags,
            stateLod);
    }

    private static ShaderStencilOpState ReadStencilOpFromTypeTree(AssetTypeValueField opField)
    {
        if (opField.IsDummy) return ShaderStencilOpState.Default;
        return new ShaderStencilOpState(
            ReadFloatValueFromTypeTree(SafeGet(opField, "pass")),
            ReadFloatValueFromTypeTree(SafeGet(opField, "fail")),
            ReadFloatValueFromTypeTree(SafeGet(opField, "zFail")),
            ReadFloatValueFromTypeTree(SafeGet(opField, "comp"), 8f));
    }

    private static ShaderVectorValue ReadVectorValueFromTypeTree(AssetTypeValueField vec)
    {
        if (vec.IsDummy) return ShaderVectorValue.Zero;
        return new ShaderVectorValue(
            ReadFloatValueFromTypeTree(SafeGet(vec, "x")),
            ReadFloatValueFromTypeTree(SafeGet(vec, "y")),
            ReadFloatValueFromTypeTree(SafeGet(vec, "z")),
            ReadFloatValueFromTypeTree(SafeGet(vec, "w")),
            ReadFloatValueNameFromTypeTree(vec));
    }

    private static ShaderFloatValue? ReadOptionalFloatValueFromTypeTree(AssetTypeValueField fv)
    {
        if (fv.IsDummy) return null;
        AssetTypeValueField valField = SafeGet(fv, "val");
        if (valField.IsDummy) return null;
        return new ShaderFloatValue(valField.AsFloat, ReadFloatValueNameFromTypeTree(fv));
    }

    private static ShaderFloatValue ReadFloatValueFromTypeTree(AssetTypeValueField fv, float defaultVal = 0f)
    {
        if (fv.IsDummy) return new ShaderFloatValue(defaultVal);
        AssetTypeValueField valField = SafeGet(fv, "val");
        float val = valField.IsDummy ? defaultVal : valField.AsFloat;
        return new ShaderFloatValue(val, ReadFloatValueNameFromTypeTree(fv));
    }

    private static string? ReadFloatValueNameFromTypeTree(AssetTypeValueField fv)
    {
        AssetTypeValueField nameField = SafeGet(fv, "name");
        if (nameField.IsDummy) return null;

        string? raw = null;
        if (nameField.Value is not null && nameField.Value.ValueType == AssetValueType.String)
        {
            raw = nameField.AsString;
        }
        else
        {
            AssetTypeValueField inner = SafeGet(nameField, "name");
            if (!inner.IsDummy && inner.Value is not null)
            {
                raw = inner.AsString;
            }
        }

        return !string.IsNullOrEmpty(raw) && raw != "<noninit>" ? raw : null;
    }

    private static IReadOnlyList<ShaderDependency> ReadDependenciesFromTypeTree(AssetTypeValueField arr)
    {
        if (arr.IsDummy || arr.Children.Count == 0) return Array.Empty<ShaderDependency>();
        var list = new List<ShaderDependency>(arr.Children.Count);
        foreach (AssetTypeValueField dep in arr.Children)
        {
            string from = SafeGet(dep, "from").AsString;
            string to = SafeGet(dep, "to").AsString;
            list.Add(new ShaderDependency(from, to));
        }
        return list;
    }

    private static IReadOnlyList<CustomEditorForRenderPipeline> ReadCustomEditorsRpFromTypeTree(AssetTypeValueField arr)
    {
        if (arr.IsDummy || arr.Children.Count == 0) return Array.Empty<CustomEditorForRenderPipeline>();
        var list = new List<CustomEditorForRenderPipeline>(arr.Children.Count);
        foreach (AssetTypeValueField item in arr.Children)
        {
            string editor = SafeGet(item, "customEditorName").AsString;
            string rp = SafeGet(item, "renderPipelineType").AsString;
            list.Add(new CustomEditorForRenderPipeline(editor, rp));
        }
        return list;
    }

    private static string[] ReadStringArrayFromTypeTree(AssetTypeValueField field)
    {
        if (field.IsDummy) return Array.Empty<string>();
        AssetTypeValueField arr = SafeGet(field, "Array");
        if (arr.IsDummy) return Array.Empty<string>();
        var list = new string[arr.Children.Count];
        for (int i = 0; i < arr.Children.Count; i++) list[i] = arr.Children[i].AsString;
        return list;
    }

    private static Dictionary<string, string> ReadTagMapFromTypeTree(AssetTypeValueField mapField)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        AssetTypeValueField arr = SafeGet(mapField, "tags", "Array");
        if (arr.IsDummy) arr = SafeGet(mapField, "Array");
        if (arr.IsDummy) return dict;
        foreach (AssetTypeValueField pair in arr.Children)
        {
            string k = SafeGet(pair, "first").AsString;
            string v = SafeGet(pair, "second").AsString;
            dict[k] = v;
        }
        return dict;
    }

    private static Dictionary<int, string> ReadNameIndexMapFromTypeTree(AssetTypeValueField mapField)
    {
        var dict = new Dictionary<int, string>();
        AssetTypeValueField arr = SafeGet(mapField, "Array");
        if (arr.IsDummy) return dict;
        foreach (AssetTypeValueField pair in arr.Children)
        {
            dict[SafeGet(pair, "second").AsInt] = SafeGet(pair, "first").AsString;
        }
        return dict;
    }

    private static AssetTypeValueField SafeGet(AssetTypeValueField? root, params string[] path)
    {
        AssetTypeValueField current = root ?? AssetTypeValueField.DUMMY_FIELD;
        foreach (string key in path)
        {
            if (current.IsDummy)
            {
                return AssetTypeValueField.DUMMY_FIELD;
            }
            current = current[key] ?? AssetTypeValueField.DUMMY_FIELD;
        }
        return current;
    }

    private static AssetTypeValueField GetFieldEither(AssetTypeValueField parent, string primary, string fallback)
    {
        AssetTypeValueField f = SafeGet(parent, primary);
        return !f.IsDummy ? f : SafeGet(parent, fallback);
    }

    private static byte[] ReadByteArrayFromTypeTree(AssetTypeValueField field)
    {
        if (field.IsDummy) return Array.Empty<byte>();
        if (field.Value is not null && field.Value.ValueType == AssetValueType.ByteArray)
        {
            return field.AsByteArray ?? Array.Empty<byte>();
        }

        AssetTypeValueField arr = SafeGet(field, "Array");
        if (!arr.IsDummy)
        {
            if (arr.Value is not null && arr.Value.ValueType == AssetValueType.ByteArray)
            {
                return arr.AsByteArray ?? Array.Empty<byte>();
            }
            if (arr.Children.Count > 0)
            {
                var bytes = new byte[arr.Children.Count];
                for (int i = 0; i < arr.Children.Count; i++) bytes[i] = arr.Children[i].AsByte;
                return bytes;
            }
        }

        return Array.Empty<byte>();
    }

    private static uint[] ReadUIntArrayFromTypeTree(AssetTypeValueField arr)
    {
        if (arr.IsDummy) return Array.Empty<uint>();
        var result = new uint[arr.Children.Count];
        for (int i = 0; i < arr.Children.Count; i++) result[i] = arr.Children[i].AsUInt;
        return result;
    }

    private static uint[][] ReadBlobIndexMatrixFromTypeTree(AssetTypeValueField arr)
    {
        if (arr.IsDummy) return Array.Empty<uint[]>();
        var result = new uint[arr.Children.Count][];
        for (int i = 0; i < arr.Children.Count; i++)
        {
            AssetTypeValueField inner = SafeGet(arr.Children[i], "Array");
            if (!inner.IsDummy)
            {
                result[i] = ReadUIntArrayFromTypeTree(inner);
            }
            else
            {
                result[i] = [arr.Children[i].AsUInt];
            }
        }
        return result;
    }

    // -------------------------------------------------------------------------
    // Version-Branched Binary Fallback Parser (from docs/ShaderFormat.md)
    // -------------------------------------------------------------------------

    private static ExtractedShaderData ReadBinary53Or54(BinaryParseReader r, ref string knownName)
    {
        string mName = r.ReadAlignedString("Shader.m_Name");
        if (!string.IsNullOrWhiteSpace(mName)) knownName = mName;

        string mScript = r.ReadAlignedString("Shader.m_Script");
        _ = r.ReadAlignedString("Shader.m_PathName");
        uint decompressedSize = r.ReadUInt32("Shader.decompressedSize");
        int blobLen = r.ReadCount("Shader.m_SubProgramBlob.Length", 256 * 1024 * 1024);
        byte[] blob = r.ReadBytes(blobLen, "Shader.m_SubProgramBlob");
        r.Align4("Shader.m_SubProgramBlob");

        int depCount = r.ReadCount("Shader.m_Dependencies.Count");
        for (int i = 0; i < depCount; i++)
        {
            r.ReadInt32("Shader.m_Dependencies.fileID");
            r.ReadInt64("Shader.m_Dependencies.pathID");
        }

        _ = r.ReadBool("Shader.m_ShaderIsBaked");
        r.Align4("Shader.m_ShaderIsBaked");

        string parsedName = ExtractShaderNameFromScript(mScript) ?? (string.IsNullOrWhiteSpace(mName) ? knownName : mName);
        knownName = parsedName;

        uint[] platforms = ExtractLegacyPlatformFromScript(mScript);

        return new ExtractedShaderData(
            parsedName,
            Array.Empty<ShaderProperty>(),
            Array.Empty<ShaderSubShader>(),
            Array.Empty<ExtractedSubProgramRef>(),
            platforms,
            [[0u]],
            [[(uint)blob.Length]],
            [[decompressedSize]],
            blob,
            IsLegacy53Or54: true,
            LegacyScript: mScript);
    }

    private static ExtractedShaderData ReadBinary55Plus(BinaryParseReader r, UnityVersion v, ref string knownName)
    {
        string mName = r.ReadAlignedString("Shader.m_Name");
        if (!string.IsNullOrWhiteSpace(mName)) knownName = mName;

        // m_ParsedForm (SerializedShader)
        var properties = ReadBinaryProperties(r);

        int ssCount = r.ReadCount("SerializedShader.m_SubShaders.Count");
        var subShaders = new List<ShaderSubShader>(ssCount);
        var subProgramRefs = new List<ExtractedSubProgramRef>();
        var parameterBlobRefs = new HashSet<(int RawGpuProgramType, uint BlobIndex)>();
        int globalPassIndex = 0;

        for (int ss = 0; ss < ssCount; ss++)
        {
            int passCount = r.ReadCount($"SubShader[{ss}].m_Passes.Count");
            var passes = new List<ShaderPass>(passCount);

            for (int pa = 0; pa < passCount; pa++)
            {
                string passPrefix = $"SubShader[{ss}].Pass[{pa}]";
                if (v.IsAtLeast(2020, 2) && v.IsLessThan(6000, 0))
                {
                    int hashCount = r.ReadCount($"{passPrefix}.m_EditorDataHash.Count");
                    r.Skip(hashCount * 16, $"{passPrefix}.m_EditorDataHash");
                    int platCount = r.ReadCount($"{passPrefix}.m_Platforms.Count");
                    r.Skip(platCount, $"{passPrefix}.m_Platforms");
                    r.Align4($"{passPrefix}.m_Platforms");

                    if (v.IsLessThan(2021, 2))
                    {
                        int lkm = r.ReadCount($"{passPrefix}.m_LocalKeywordMask.Count");
                        r.Skip(lkm * 2, $"{passPrefix}.m_LocalKeywordMask");
                        r.Align4($"{passPrefix}.m_LocalKeywordMask");

                        int gkm = r.ReadCount($"{passPrefix}.m_GlobalKeywordMask.Count");
                        r.Skip(gkm * 2, $"{passPrefix}.m_GlobalKeywordMask");
                        r.Align4($"{passPrefix}.m_GlobalKeywordMask");
                    }
                }

                var passNameIndices = new Dictionary<int, string>();
                int niCount = r.ReadCount($"{passPrefix}.m_NameIndices.Count");
                for (int k = 0; k < niCount; k++)
                {
                    string kw = r.ReadAlignedString($"{passPrefix}.m_NameIndices[{k}].key");
                    int idx = r.ReadInt32($"{passPrefix}.m_NameIndices[{k}].value");
                    passNameIndices[idx] = kw;
                }

                int passTypeInt = r.ReadInt32($"{passPrefix}.m_Type");
                string passType = passTypeInt switch { 1 => "UsePass", 2 => "GrabPass", _ => "Pass" };

                var state = ReadBinaryShaderState(r, v, $"{passPrefix}.m_State");
                _ = r.ReadUInt32($"{passPrefix}.m_ProgramMask");

                var passRefs = new List<(ShaderStage Stage, uint BlobIndex, int GpuProgType, ushort[] KeywordIndices, ShaderProgramParameters? Parameters, uint? ParameterBlobIndex)>();
                ReadBinaryProgram(r, v, $"{passPrefix}.ProgVertex", ShaderStage.Vertex, passNameIndices, passRefs, parameterBlobRefs);
                ReadBinaryProgram(r, v, $"{passPrefix}.ProgFragment", ShaderStage.Fragment, passNameIndices, passRefs, parameterBlobRefs);
                ReadBinaryProgram(r, v, $"{passPrefix}.ProgGeometry", ShaderStage.Geometry, passNameIndices, passRefs, parameterBlobRefs);
                ReadBinaryProgram(r, v, $"{passPrefix}.ProgHull", ShaderStage.Hull, passNameIndices, passRefs, parameterBlobRefs);
                ReadBinaryProgram(r, v, $"{passPrefix}.ProgDomain", ShaderStage.Domain, passNameIndices, passRefs, parameterBlobRefs);
                if (v.IsAtLeast(2019, 3))
                {
                    ReadBinaryProgram(r, v, $"{passPrefix}.ProgRayTracing", ShaderStage.RayTracing, passNameIndices, passRefs, parameterBlobRefs);
                }

                _ = r.ReadBool($"{passPrefix}.m_HasInstancingVariant");
                if (v.IsAtLeast(2018, 1))
                {
                    _ = r.ReadBool($"{passPrefix}.m_HasProceduralInstancingVariant");
                }
                r.Align4($"{passPrefix}.InstancingFlags");

                string useName = r.ReadAlignedString($"{passPrefix}.m_UseName");
                string rawPassName = r.ReadAlignedString($"{passPrefix}.m_Name");
                string textureName = r.ReadAlignedString($"{passPrefix}.m_TextureName");
                var rawPassTags = ReadBinaryTagMap(r, $"{passPrefix}.m_Tags");

                string effectiveName = !string.IsNullOrEmpty(state.StateName) ? state.StateName : rawPassName;
                IReadOnlyDictionary<string, string> effectiveTags = passType == "Pass"
                    ? (state.StateTags is { Count: > 0 } ? state.StateTags : rawPassTags)
                    : (rawPassTags.Count > 0 ? rawPassTags : (state.StateTags ?? rawPassTags));

                passes.Add(new ShaderPass
                {
                    Name = effectiveName,
                    PassType = passType,
                    UseName = useName,
                    TextureName = textureName,
                    Tags = effectiveTags,
                    RenderState = state
                });

                foreach (var pr in passRefs)
                {
                    var resolved = new List<string>();
                    foreach (ushort kwIdx in pr.KeywordIndices)
                    {
                        if (passNameIndices.TryGetValue(kwIdx, out string? name))
                        {
                            resolved.Add(name);
                        }
                        else
                        {
                            // Store index marker for 2021.2+ global m_KeywordNames resolution after SubShaders.
                            resolved.Add($"#KW:{kwIdx}");
                        }
                    }

                    subProgramRefs.Add(new ExtractedSubProgramRef(
                        pr.Stage,
                        globalPassIndex,
                        pr.BlobIndex,
                        pr.GpuProgType,
                        resolved,
                        pr.Parameters,
                        pr.ParameterBlobIndex));
                }

                globalPassIndex++;
            }

            var ssTags = ReadBinaryTagMap(r, $"SubShader[{ss}].m_Tags");
            int ssLod = r.ReadInt32($"SubShader[{ss}].m_LOD");
            subShaders.Add(new ShaderSubShader { Lod = ssLod, Tags = ssTags, Passes = passes });
        }

        string[] shaderKeywordNames = Array.Empty<string>();
        if (v.IsAtLeast(2021, 2))
        {
            int kwCount = r.ReadCount("SerializedShader.m_KeywordNames.Count");
            shaderKeywordNames = new string[kwCount];
            for (int k = 0; k < kwCount; k++)
            {
                shaderKeywordNames[k] = r.ReadAlignedString($"SerializedShader.m_KeywordNames[{k}]");
            }

            int kfCount = r.ReadCount("SerializedShader.m_KeywordFlags.Count");
            r.Skip(kfCount, "SerializedShader.m_KeywordFlags");
            r.Align4("SerializedShader.m_KeywordFlags");
        }

        string parsedName = r.ReadAlignedString("SerializedShader.m_Name");
        if (!string.IsNullOrWhiteSpace(parsedName)) knownName = parsedName;

        string customEditorName = r.ReadAlignedString("SerializedShader.m_CustomEditorName");
        string fallbackName = r.ReadAlignedString("SerializedShader.m_FallbackName");

        int ssDepCount = r.ReadCount("SerializedShader.m_Dependencies.Count");
        var dependencies = new List<ShaderDependency>(ssDepCount);
        for (int d = 0; d < ssDepCount; d++)
        {
            string from = r.ReadAlignedString($"SerializedShader.m_Dependencies[{d}].from");
            string to = r.ReadAlignedString($"SerializedShader.m_Dependencies[{d}].to");
            dependencies.Add(new ShaderDependency(from, to));
        }

        var customEditorsRp = new List<CustomEditorForRenderPipeline>();
        if (v.IsAtLeast(2021, 1))
        {
            int cerp = r.ReadCount("SerializedShader.m_CustomEditorForRenderPipelines.Count");
            for (int c = 0; c < cerp; c++)
            {
                string editor = r.ReadAlignedString($"m_CustomEditorForRenderPipelines[{c}].customEditorName");
                string rp = r.ReadAlignedString($"m_CustomEditorForRenderPipelines[{c}].renderPipelineType");
                customEditorsRp.Add(new CustomEditorForRenderPipeline(editor, rp));
            }
        }

        bool disableNoSubshadersMessage = r.ReadBool("SerializedShader.m_DisableNoSubshadersMessage");
        r.Align4("SerializedShader.m_DisableNoSubshadersMessage");

        // Resolve #KW:<idx> placeholders when 2021.2+ global m_KeywordNames is present.
        if (shaderKeywordNames.Length > 0)
        {
            for (int i = 0; i < subProgramRefs.Count; i++)
            {
                ExtractedSubProgramRef rItem = subProgramRefs[i];
                var updated = new List<string>(rItem.Keywords.Count);
                foreach (string kw in rItem.Keywords)
                {
                    if (kw.StartsWith("#KW:", StringComparison.Ordinal) &&
                        int.TryParse(kw.AsSpan(4), out int idx) &&
                        idx >= 0 && idx < shaderKeywordNames.Length)
                    {
                        updated.Add(shaderKeywordNames[idx]);
                    }
                    else if (!kw.StartsWith("#KW:", StringComparison.Ordinal))
                    {
                        updated.Add(kw);
                    }
                }
                subProgramRefs[i] = rItem with { Keywords = updated };
            }
        }
        else
        {
            for (int i = 0; i < subProgramRefs.Count; i++)
            {
                ExtractedSubProgramRef rItem = subProgramRefs[i];
                if (rItem.Keywords.Any(k => k.StartsWith("#KW:", StringComparison.Ordinal)))
                {
                    subProgramRefs[i] = rItem with
                    {
                        Keywords = rItem.Keywords.Where(k => !k.StartsWith("#KW:", StringComparison.Ordinal)).ToArray()
                    };
                }
            }
        }

        // Top-level Shader blob tables
        int platCount2 = r.ReadCount("Shader.platforms.Count", 128);
        uint[] platforms = new uint[platCount2];
        for (int p = 0; p < platCount2; p++)
        {
            platforms[p] = r.ReadUInt32($"Shader.platforms[{p}]");
        }

        uint[][] offsets;
        uint[][] compLens;
        uint[][] decompLens;
        if (v.IsAtLeast(2019, 3))
        {
            offsets = ReadUInt2D(r, "Shader.offsets");
            compLens = ReadUInt2D(r, "Shader.compressedLengths");
            decompLens = ReadUInt2D(r, "Shader.decompressedLengths");
        }
        else
        {
            offsets = ReadUInt1DAs2D(r, "Shader.offsets");
            compLens = ReadUInt1DAs2D(r, "Shader.compressedLengths");
            decompLens = ReadUInt1DAs2D(r, "Shader.decompressedLengths");
        }

        int blobSize = r.ReadCount("Shader.compressedBlob.Length", 512 * 1024 * 1024);
        byte[] compressedBlob = r.ReadBytes(blobSize, "Shader.compressedBlob");
        r.Align4("Shader.compressedBlob");

        if (v.IsAtLeast(2021, 3))
        {
            int stageCountsLen = r.ReadCount("Shader.stageCounts.Count", 128);
            r.Skip(stageCountsLen * 4, "Shader.stageCounts");
        }

        int topDepCount = r.ReadCount("Shader.m_Dependencies.Count");
        for (int d = 0; d < topDepCount; d++)
        {
            r.ReadInt32($"Shader.m_Dependencies[{d}].fileID");
            r.ReadInt64($"Shader.m_Dependencies[{d}].pathID");
        }

        if (v.IsAtLeast(2017, 1))
        {
            int nmtCount = r.ReadCount("Shader.m_NonModifiableTextures.Count");
            for (int t = 0; t < nmtCount; t++)
            {
                _ = r.ReadAlignedString($"Shader.m_NonModifiableTextures[{t}].first");
                r.ReadInt32($"Shader.m_NonModifiableTextures[{t}].fileID");
                r.ReadInt64($"Shader.m_NonModifiableTextures[{t}].pathID");
            }
        }

        _ = r.ReadBool("Shader.m_ShaderIsBaked");
        r.Align4("Shader.m_ShaderIsBaked");

        return new ExtractedShaderData(
            string.IsNullOrWhiteSpace(parsedName) ? knownName : parsedName,
            properties,
            subShaders,
            subProgramRefs,
            platforms,
            offsets,
            compLens,
            decompLens,
            compressedBlob,
            IsLegacy53Or54: false,
            LegacyScript: null,
            ParameterBlobRefs: parameterBlobRefs,
            FallbackName: fallbackName,
            CustomEditorName: customEditorName,
            Dependencies: dependencies,
            CustomEditorForRenderPipelines: customEditorsRp,
            DisableNoSubshadersMessage: disableNoSubshadersMessage);
    }

    private static IReadOnlyList<ShaderProperty> ReadBinaryProperties(BinaryParseReader r)
    {
        int count = r.ReadCount("m_PropInfo.m_Props.Count");
        var list = new List<ShaderProperty>(count);
        for (int i = 0; i < count; i++)
        {
            string pName = r.ReadAlignedString($"Prop[{i}].m_Name");
            string pDesc = r.ReadAlignedString($"Prop[{i}].m_Description");
            int attrCount = r.ReadCount($"Prop[{i}].m_Attributes.Count");
            var attrs = new string[attrCount];
            for (int a = 0; a < attrCount; a++)
            {
                attrs[a] = r.ReadAlignedString($"Prop[{i}].m_Attributes[{a}]");
            }

            int pType = r.ReadInt32($"Prop[{i}].m_Type");
            uint flags = r.ReadUInt32($"Prop[{i}].m_Flags");
            float d0 = r.ReadSingle($"Prop[{i}].m_DefValue[0]");
            float d1 = r.ReadSingle($"Prop[{i}].m_DefValue[1]");
            float d2 = r.ReadSingle($"Prop[{i}].m_DefValue[2]");
            float d3 = r.ReadSingle($"Prop[{i}].m_DefValue[3]");
            string texDef = r.ReadAlignedString($"Prop[{i}].m_DefTexture.m_DefaultName");
            int texDim = r.ReadInt32($"Prop[{i}].m_DefTexture.m_TexDim");

            string typeStr = pType switch
            {
                0 => "Color",
                1 => "Vector",
                2 => "Float",
                3 => $"Range({d1.ToString(CultureInfo.InvariantCulture)}, {d2.ToString(CultureInfo.InvariantCulture)})",
                4 => texDim switch
                {
                    1 => "any",
                    2 => "2D",
                    3 => "3D",
                    4 => "Cube",
                    5 => "2DArray",
                    6 => "CubeArray",
                    _ => "2D"
                },
                5 => "Int",
                _ => $"Type({pType})"
            };

            string defStr = pType switch
            {
                0 or 1 => $"({d0.ToString(CultureInfo.InvariantCulture)},{d1.ToString(CultureInfo.InvariantCulture)},{d2.ToString(CultureInfo.InvariantCulture)},{d3.ToString(CultureInfo.InvariantCulture)})",
                4 => $"\"{texDef}\" {{}}",
                _ => d0.ToString(CultureInfo.InvariantCulture)
            };

            list.Add(new ShaderProperty(pName, pDesc, typeStr, defStr, attrs, flags));
        }

        return list;
    }

    private static ShaderRenderState ReadBinaryShaderState(BinaryParseReader r, UnityVersion v, string prefix)
    {
        string stateName = r.ReadAlignedString($"{prefix}.m_Name");
        var rtBlends = new ShaderRtBlendState[8];
        for (int rt = 0; rt < 8; rt++)
        {
            rtBlends[rt] = new ShaderRtBlendState(
                ReadBinaryFloatValueRaw(r, $"{prefix}.rtBlend[{rt}][0]"),
                ReadBinaryFloatValueRaw(r, $"{prefix}.rtBlend[{rt}][1]"),
                ReadBinaryFloatValueRaw(r, $"{prefix}.rtBlend[{rt}][2]"),
                ReadBinaryFloatValueRaw(r, $"{prefix}.rtBlend[{rt}][3]"),
                ReadBinaryFloatValueRaw(r, $"{prefix}.rtBlend[{rt}][4]"),
                ReadBinaryFloatValueRaw(r, $"{prefix}.rtBlend[{rt}][5]"),
                ReadBinaryFloatValueRaw(r, $"{prefix}.rtBlend[{rt}][6]"));
        }

        bool rtSeparateBlend = r.ReadBool($"{prefix}.rtSeparateBlend");
        r.Align4($"{prefix}.rtSeparateBlend");

        ShaderFloatValue? zClip = v.IsAtLeast(2017, 2)
            ? ReadBinaryFloatValueRaw(r, $"{prefix}.zClip")
            : null;

        ShaderFloatValue zTest = ReadBinaryFloatValueRaw(r, $"{prefix}.zTest");
        ShaderFloatValue zWrite = ReadBinaryFloatValueRaw(r, $"{prefix}.zWrite");
        ShaderFloatValue culling = ReadBinaryFloatValueRaw(r, $"{prefix}.culling");

        ShaderFloatValue? conservative = v.IsAtLeast(2020, 1)
            ? ReadBinaryFloatValueRaw(r, $"{prefix}.conservative")
            : null;

        ShaderFloatValue offsetFactor = ReadBinaryFloatValueRaw(r, $"{prefix}.offsetFactor");
        ShaderFloatValue offsetUnits = ReadBinaryFloatValueRaw(r, $"{prefix}.offsetUnits");
        ShaderFloatValue alphaToMask = ReadBinaryFloatValueRaw(r, $"{prefix}.alphaToMask");

        var stencilOps = new ShaderStencilOpState[3];
        for (int s = 0; s < 3; s++)
        {
            stencilOps[s] = new ShaderStencilOpState(
                ReadBinaryFloatValueRaw(r, $"{prefix}.stencilOp[{s}][0]"),
                ReadBinaryFloatValueRaw(r, $"{prefix}.stencilOp[{s}][1]"),
                ReadBinaryFloatValueRaw(r, $"{prefix}.stencilOp[{s}][2]"),
                ReadBinaryFloatValueRaw(r, $"{prefix}.stencilOp[{s}][3]"));
        }

        ShaderFloatValue stencilReadMask = ReadBinaryFloatValueRaw(r, $"{prefix}.stencilReadMask");
        ShaderFloatValue stencilWriteMask = ReadBinaryFloatValueRaw(r, $"{prefix}.stencilWriteMask");
        ShaderFloatValue stencilRef = ReadBinaryFloatValueRaw(r, $"{prefix}.stencilRef");
        var stencil = new ShaderStencilState(stencilRef, stencilReadMask, stencilWriteMask, stencilOps[0], stencilOps[1], stencilOps[2]);

        ShaderFloatValue fogStart = ReadBinaryFloatValueRaw(r, $"{prefix}.fogStart");
        ShaderFloatValue fogEnd = ReadBinaryFloatValueRaw(r, $"{prefix}.fogEnd");
        ShaderFloatValue fogDensity = ReadBinaryFloatValueRaw(r, $"{prefix}.fogDensity");

        ShaderFloatValue fogX = ReadBinaryFloatValueRaw(r, $"{prefix}.fogColor[0]");
        ShaderFloatValue fogY = ReadBinaryFloatValueRaw(r, $"{prefix}.fogColor[1]");
        ShaderFloatValue fogZ = ReadBinaryFloatValueRaw(r, $"{prefix}.fogColor[2]");
        ShaderFloatValue fogW = ReadBinaryFloatValueRaw(r, $"{prefix}.fogColor[3]");
        string rawFogColorName = r.ReadAlignedString($"{prefix}.fogColor.name");
        string? fogColorName = !string.IsNullOrEmpty(rawFogColorName) && rawFogColorName != "<noninit>" ? rawFogColorName : null;
        var fogColor = new ShaderVectorValue(fogX, fogY, fogZ, fogW, fogColorName);

        int fogMode = r.ReadInt32($"{prefix}.fogMode");
        var fog = new ShaderFogState(fogMode, fogColor, fogStart, fogEnd, fogDensity);

        _ = r.ReadInt32($"{prefix}.gpuProgramID");
        var stateTags = ReadBinaryTagMap(r, $"{prefix}.m_Tags");
        int stateLod = r.ReadInt32($"{prefix}.m_LOD");
        bool lighting = r.ReadBool($"{prefix}.lighting");
        r.Align4($"{prefix}.lighting");

        return new ShaderRenderState(
            culling,
            zWrite,
            zTest,
            zClip,
            conservative,
            offsetFactor,
            offsetUnits,
            alphaToMask,
            rtSeparateBlend,
            rtBlends,
            stencil,
            fog,
            lighting,
            stateName,
            stateTags,
            stateLod);
    }

    private static ShaderFloatValue ReadBinaryFloatValueRaw(BinaryParseReader r, string field)
    {
        float val = r.ReadSingle($"{field}.val");
        string name = r.ReadAlignedString($"{field}.name");
        string? propName = !string.IsNullOrEmpty(name) && name != "<noninit>" ? name : null;
        return new ShaderFloatValue(val, propName);
    }

    private static Dictionary<string, string> ReadBinaryTagMap(BinaryParseReader r, string field)
    {
        int count = r.ReadCount($"{field}.Count");
        var dict = new Dictionary<string, string>(count, StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            string k = r.ReadAlignedString($"{field}[{i}].key");
            string v = r.ReadAlignedString($"{field}[{i}].val");
            dict[k] = v;
        }

        return dict;
    }

    private static void ReadBinaryProgram(
        BinaryParseReader r,
        UnityVersion v,
        string prefix,
        ShaderStage stage,
        Dictionary<int, string> nameIndices,
        List<(ShaderStage Stage, uint BlobIndex, int GpuProgType, ushort[] KeywordIndices, ShaderProgramParameters? Parameters, uint? ParameterBlobIndex)> refs,
        HashSet<(int RawGpuProgramType, uint BlobIndex)> parameterBlobRefs)
    {
        int startRefIdx = refs.Count;
        int subCount = r.ReadCount($"{prefix}.m_SubPrograms.Count");
        for (int i = 0; i < subCount; i++)
        {
            string spPrefix = $"{prefix}.m_SubPrograms[{i}]";
            uint blobIndex = r.ReadUInt32($"{spPrefix}.m_BlobIndex");

            int chCount = r.ReadCount($"{spPrefix}.m_Channels.Count", 1024);
            r.Skip(chCount * 2, $"{spPrefix}.m_Channels");
            r.Align4($"{spPrefix}.m_Channels");
            _ = r.ReadUInt32($"{spPrefix}.m_SourceMap");

            int gkwCount = r.ReadCount($"{spPrefix}.m_GlobalKeywordIndices.Count");
            var kwIndices = new List<ushort>(gkwCount);
            for (int k = 0; k < gkwCount; k++)
            {
                kwIndices.Add(r.ReadUInt16($"{spPrefix}.m_GlobalKeywordIndices[{k}]"));
            }

            if (v.IsAtLeast(2017, 1))
            {
                r.Align4($"{spPrefix}.m_GlobalKeywordIndices");
            }

            if (v.IsAtLeast(2019, 1) && v.IsLessThan(2021, 2))
            {
                int lkwCount = r.ReadCount($"{spPrefix}.m_LocalKeywordIndices.Count");
                for (int k = 0; k < lkwCount; k++)
                {
                    kwIndices.Add(r.ReadUInt16($"{spPrefix}.m_LocalKeywordIndices[{k}]"));
                }
                r.Align4($"{spPrefix}.m_LocalKeywordIndices");
            }

            _ = r.ReadByte($"{spPrefix}.m_ShaderHardwareTier");
            byte gpuProgType = r.ReadByte($"{spPrefix}.m_GpuProgramType");
            r.Align4($"{spPrefix}.m_GpuProgramType");

            ShaderProgramParameters? spParams = ReadBinaryParameters(r, v, $"{spPrefix}.m_Parameters", nameIndices);

            if (v.IsAtLeast(2021, 1))
            {
                _ = r.ReadInt64($"{spPrefix}.m_ShaderRequirements");
            }
            else if (v.IsAtLeast(2017, 2))
            {
                _ = r.ReadInt32($"{spPrefix}.m_ShaderRequirements");
            }

            refs.Add((stage, blobIndex, gpuProgType, kwIndices.ToArray(), spParams, null));
        }

        if (v.IsAtLeast(2021, 2))
        {
            int outerPsp = r.ReadCount($"{prefix}.m_PlayerSubPrograms.Count", 1024);
            var playerTierTypes = new List<List<int>>(outerPsp);
            var playerTierRefIdx = new List<List<int>>(outerPsp);
            for (int i = 0; i < outerPsp; i++)
            {
                int innerPsp = r.ReadCount($"{prefix}.m_PlayerSubPrograms[{i}].Count");
                var tierTypes = new List<int>(innerPsp);
                var tierRefIdx = new List<int>(innerPsp);
                for (int j = 0; j < innerPsp; j++)
                {
                    string pspPrefix = $"{prefix}.m_PlayerSubPrograms[{i}][{j}]";
                    uint blobIndex = r.ReadUInt32($"{pspPrefix}.m_BlobIndex");
                    int kwCount = r.ReadCount($"{pspPrefix}.m_KeywordIndices.Count");
                    var kws = new ushort[kwCount];
                    for (int k = 0; k < kwCount; k++)
                    {
                        kws[k] = r.ReadUInt16($"{pspPrefix}.m_KeywordIndices[{k}]");
                    }
                    r.Align4($"{pspPrefix}.m_KeywordIndices");
                    _ = r.ReadInt64($"{pspPrefix}.m_ShaderRequirements");
                    byte gpuProgType = r.ReadByte($"{pspPrefix}.m_GpuProgramType");
                    r.Align4($"{pspPrefix}.m_GpuProgramType");

                    tierRefIdx.Add(refs.Count);
                    refs.Add((stage, blobIndex, gpuProgType, kws, null, null));
                    tierTypes.Add(gpuProgType);
                }
                playerTierTypes.Add(tierTypes);
                playerTierRefIdx.Add(tierRefIdx);
            }

            int outerPbi = r.ReadCount($"{prefix}.m_ParameterBlobIndices.Count", 1024);
            for (int i = 0; i < outerPbi; i++)
            {
                int innerPbi = r.ReadCount($"{prefix}.m_ParameterBlobIndices[{i}].Count");
                for (int j = 0; j < innerPbi; j++)
                {
                    uint pbi = r.ReadUInt32($"{prefix}.m_ParameterBlobIndices[{i}][{j}]");
                    if (i < playerTierTypes.Count && j < playerTierTypes[i].Count)
                    {
                        parameterBlobRefs.Add((playerTierTypes[i][j], pbi));
                        int rIdx = playerTierRefIdx[i][j];
                        var existing = refs[rIdx];
                        refs[rIdx] = existing with { ParameterBlobIndex = pbi };
                    }
                }
            }
        }

        if (v.IsAtLeast(2020, 3, 2))
        {
            ShaderProgramParameters? commonParams = ReadBinaryParameters(r, v, $"{prefix}.m_CommonParameters", nameIndices);
            if (commonParams is not null)
            {
                for (int k = startRefIdx; k < refs.Count; k++)
                {
                    if (refs[k].Parameters is null)
                    {
                        refs[k] = refs[k] with { Parameters = commonParams };
                    }
                }
            }
        }

        if (v.IsAtLeast(2022, 1))
        {
            int maskCount = r.ReadCount($"{prefix}.m_SerializedKeywordStateMask.Count");
            r.Skip(maskCount * 2, $"{prefix}.m_SerializedKeywordStateMask");
            r.Align4($"{prefix}.m_SerializedKeywordStateMask");
        }
    }

    private static ShaderProgramParameters? ReadBinaryParameters(
        BinaryParseReader r,
        UnityVersion v,
        string prefix,
        Dictionary<int, string> nameIndices)
    {
        string ResolveName(int idx) => nameIndices.TryGetValue(idx, out string? n) ? n : string.Empty;

        int vecCount = r.ReadCount($"{prefix}.m_VectorParams.Count");
        var vecs = ReadBinaryVectorParams(r, vecCount, $"{prefix}.m_VectorParams", ResolveName);

        int matCount = r.ReadCount($"{prefix}.m_MatrixParams.Count");
        var mats = ReadBinaryMatrixParams(r, matCount, $"{prefix}.m_MatrixParams", ResolveName);

        int texCount = r.ReadCount($"{prefix}.m_TextureParams.Count");
        var texs = new List<ShaderTextureParam>(texCount);
        for (int i = 0; i < texCount; i++)
        {
            int nameIdx = r.ReadInt32($"{prefix}.m_TextureParams[{i}].m_NameIndex");
            int bindIdx = r.ReadInt32($"{prefix}.m_TextureParams[{i}].m_Index");
            int sampIdx = -1;
            bool ms = false;
            if (v.IsAtLeast(2017, 3))
            {
                sampIdx = r.ReadInt32($"{prefix}.m_TextureParams[{i}].m_SamplerIndex");
                ms = r.ReadByte($"{prefix}.m_TextureParams[{i}].m_MultiSampled") != 0;
            }
            sbyte dim = r.ReadSByte($"{prefix}.m_TextureParams[{i}].m_Dim");
            r.Align4($"{prefix}.m_TextureParams[{i}]");
            texs.Add(new ShaderTextureParam(ResolveName(nameIdx), nameIdx, bindIdx, sampIdx, ms, dim));
        }

        int bufCount = r.ReadCount($"{prefix}.m_BufferParams.Count");
        var bufs = new List<ShaderBufferParam>(bufCount);
        for (int i = 0; i < bufCount; i++)
        {
            int nameIdx = r.ReadInt32($"{prefix}.m_BufferParams[{i}].m_NameIndex");
            int bindIdx = r.ReadInt32($"{prefix}.m_BufferParams[{i}].m_Index");
            bufs.Add(new ShaderBufferParam(ResolveName(nameIdx), nameIdx, bindIdx));
        }

        int cbCount = r.ReadCount($"{prefix}.m_ConstantBuffers.Count");
        var cbs = new List<ShaderConstantBuffer>(cbCount);
        for (int i = 0; i < cbCount; i++)
        {
            int nameIdx = r.ReadInt32($"{prefix}.m_ConstantBuffers[{i}].m_NameIndex");
            int mn = r.ReadCount($"{prefix}.m_ConstantBuffers[{i}].m_MatrixParams.Count");
            var cbMats = ReadBinaryMatrixParams(r, mn, $"{prefix}.m_ConstantBuffers[{i}].m_MatrixParams", ResolveName);
            int vn = r.ReadCount($"{prefix}.m_ConstantBuffers[{i}].m_VectorParams.Count");
            var cbVecs = ReadBinaryVectorParams(r, vn, $"{prefix}.m_ConstantBuffers[{i}].m_VectorParams", ResolveName);

            var cbStructs = new List<ShaderStructParam>();
            if (v.IsAtLeast(2017, 3))
            {
                int sn = r.ReadCount($"{prefix}.m_ConstantBuffers[{i}].m_StructParams.Count");
                for (int s = 0; s < sn; s++)
                {
                    int sNameIdx = r.ReadInt32($"{prefix}.m_ConstantBuffers[{i}].m_StructParams[{s}].m_NameIndex");
                    int sIdx = r.ReadInt32($"{prefix}.m_ConstantBuffers[{i}].m_StructParams[{s}].m_Index");
                    int sArrSz = r.ReadInt32($"{prefix}.m_ConstantBuffers[{i}].m_StructParams[{s}].m_ArraySize");
                    int sSize = r.ReadInt32($"{prefix}.m_ConstantBuffers[{i}].m_StructParams[{s}].m_StructSize");
                    int smn = r.ReadCount($"{prefix}.m_ConstantBuffers[{i}].m_StructParams[{s}].m_MatrixParams.Count");
                    var sMats = ReadBinaryMatrixParams(r, smn, $"{prefix}.m_ConstantBuffers[{i}].m_StructParams[{s}].m_MatrixParams", ResolveName);
                    int svn = r.ReadCount($"{prefix}.m_ConstantBuffers[{i}].m_StructParams[{s}].m_VectorParams.Count");
                    var sVecs = ReadBinaryVectorParams(r, svn, $"{prefix}.m_ConstantBuffers[{i}].m_StructParams[{s}].m_VectorParams", ResolveName);
                    cbStructs.Add(new ShaderStructParam(ResolveName(sNameIdx), sNameIdx, sIdx, sArrSz, sSize, sMats, sVecs));
                }
            }

            int sizeBytes = r.ReadInt32($"{prefix}.m_ConstantBuffers[{i}].m_Size");
            bool isPartial = false;
            if (v.IsAtLeast(2020, 3, 2))
            {
                isPartial = r.ReadBool($"{prefix}.m_ConstantBuffers[{i}].m_IsPartialCB");
                r.Align4($"{prefix}.m_ConstantBuffers[{i}].m_IsPartialCB");
            }
            cbs.Add(new ShaderConstantBuffer(ResolveName(nameIdx), nameIdx, sizeBytes, isPartial, cbMats, cbVecs, cbStructs));
        }

        int cbbCount = r.ReadCount($"{prefix}.m_ConstantBufferBindings.Count");
        var cbBindings = new List<ShaderConstantBufferBinding>(cbbCount);
        for (int i = 0; i < cbbCount; i++)
        {
            int nameIdx = r.ReadInt32($"{prefix}.m_ConstantBufferBindings[{i}].m_NameIndex");
            int bindIdx = r.ReadInt32($"{prefix}.m_ConstantBufferBindings[{i}].m_Index");
            int arrSz = v.IsAtLeast(2020, 1)
                ? r.ReadInt32($"{prefix}.m_ConstantBufferBindings[{i}].m_ArraySize")
                : 1;
            cbBindings.Add(new ShaderConstantBufferBinding(ResolveName(nameIdx), nameIdx, bindIdx, arrSz));
        }

        int uavCount = r.ReadCount($"{prefix}.m_UAVParams.Count");
        var uavs = new List<ShaderUavParam>(uavCount);
        for (int i = 0; i < uavCount; i++)
        {
            int nameIdx = r.ReadInt32($"{prefix}.m_UAVParams[{i}].m_NameIndex");
            int bindIdx = r.ReadInt32($"{prefix}.m_UAVParams[{i}].m_Index");
            int origIdx = r.ReadInt32($"{prefix}.m_UAVParams[{i}].m_OriginalIndex");
            uavs.Add(new ShaderUavParam(ResolveName(nameIdx), nameIdx, bindIdx, origIdx));
        }

        var samps = new List<ShaderSamplerParam>();
        if (v.IsAtLeast(2017, 1))
        {
            int sampCount = r.ReadCount($"{prefix}.m_Samplers.Count");
            for (int i = 0; i < sampCount; i++)
            {
                int flags = r.ReadInt32($"{prefix}.m_Samplers[{i}].sampler");
                int bindPoint = r.ReadInt32($"{prefix}.m_Samplers[{i}].bindPoint");
                samps.Add(new ShaderSamplerParam(flags, bindPoint));
            }
        }

        if (vecs.Count == 0 && mats.Count == 0 && texs.Count == 0 && bufs.Count == 0 &&
            cbs.Count == 0 && cbBindings.Count == 0 && uavs.Count == 0 && samps.Count == 0)
        {
            return null;
        }

        return new ShaderProgramParameters(vecs, mats, texs, bufs, cbs, cbBindings, uavs, samps);
    }

    private static List<ShaderVectorParam> ReadBinaryVectorParams(BinaryParseReader r, int count, string field, Func<int, string> resolveName)
    {
        var list = new List<ShaderVectorParam>(count);
        for (int i = 0; i < count; i++)
        {
            int nameIdx = r.ReadInt32($"{field}[{i}].m_NameIndex");
            int byteOffset = r.ReadInt32($"{field}[{i}].m_Index");
            int arraySize = r.ReadInt32($"{field}[{i}].m_ArraySize");
            sbyte type = r.ReadSByte($"{field}[{i}].m_Type");
            sbyte dim = r.ReadSByte($"{field}[{i}].m_Dim");
            r.Skip(2, $"{field}[{i}].pad");
            list.Add(new ShaderVectorParam(resolveName(nameIdx), nameIdx, byteOffset, arraySize, type, dim));
        }
        return list;
    }

    private static List<ShaderMatrixParam> ReadBinaryMatrixParams(BinaryParseReader r, int count, string field, Func<int, string> resolveName)
    {
        var list = new List<ShaderMatrixParam>(count);
        for (int i = 0; i < count; i++)
        {
            int nameIdx = r.ReadInt32($"{field}[{i}].m_NameIndex");
            int byteOffset = r.ReadInt32($"{field}[{i}].m_Index");
            int arraySize = r.ReadInt32($"{field}[{i}].m_ArraySize");
            sbyte type = r.ReadSByte($"{field}[{i}].m_Type");
            sbyte rowCount = r.ReadSByte($"{field}[{i}].m_RowCount");
            r.Skip(2, $"{field}[{i}].pad");
            list.Add(new ShaderMatrixParam(resolveName(nameIdx), nameIdx, byteOffset, arraySize, type, rowCount));
        }
        return list;
    }

    private static uint[][] ReadUInt1DAs2D(BinaryParseReader r, string field)
    {
        int count = r.ReadCount($"{field}.Count", 128);
        var result = new uint[count][];
        for (int i = 0; i < count; i++)
        {
            result[i] = [r.ReadUInt32($"{field}[{i}]")];
        }
        return result;
    }

    private static uint[][] ReadUInt2D(BinaryParseReader r, string field)
    {
        int outer = r.ReadCount($"{field}.Count", 128);
        var result = new uint[outer][];
        for (int i = 0; i < outer; i++)
        {
            int inner = r.ReadCount($"{field}[{i}].Count");
            result[i] = new uint[inner];
            for (int j = 0; j < inner; j++)
            {
                result[i][j] = r.ReadUInt32($"{field}[{i}][{j}]");
            }
        }
        return result;
    }

    // -------------------------------------------------------------------------
    // Blob Decompression, Variant Extraction, & Combined-Stage Quirk
    // -------------------------------------------------------------------------

    private static ParsedShader BuildVariantsAndResult(
        ExtractedShaderData data,
        UnityVersion unityVersion,
        string sourceFile,
        string parseMode,
        byte[]? unparsedTrailer = null,
        IEnumerable<string>? initialWarnings = null)
    {
        var passVariants = new List<(int PassIndex, ShaderProgramVariant Variant)>();
        var warnings = new List<string>();
        if (initialWarnings is not null)
        {
            warnings.AddRange(initialWarnings);
        }

        bool hasBlobError = false;
        var backendsSet = new HashSet<GraphicsBackend>();
        var countsByBackend = new Dictionary<GraphicsBackend, int>();
        bool hasSegmentField = unityVersion.IsAtLeast(2019, 3);

        for (int p = 0; p < data.Platforms.Length || (data.IsLegacy53Or54 && p == 0); p++)
        {
            UnityGpuPlatform gpuPlatform = p < data.Platforms.Length
                ? (UnityGpuPlatform)unchecked((int)data.Platforms[p])
                : UnityGpuPlatform.Unknown;
            GraphicsBackend platformBackend = ShaderEnumMappings.ToGraphicsBackend(gpuPlatform);

            if (p >= data.Offsets.Length || p >= data.CompressedLengths.Length || p >= data.DecompressedLengths.Length)
            {
                continue;
            }

            uint[] segOffsets = data.Offsets[p];
            uint[] segCompLens = data.CompressedLengths[p];
            uint[] segDecompLens = data.DecompressedLengths[p];

            if (segOffsets.Length == 0 || segDecompLens.Length == 0 || segDecompLens[0] == 0)
            {
                continue;
            }

            if (segCompLens.Length == 0 || segCompLens[0] == 0 || data.CompressedBlob.Length == 0)
            {
                warnings.Add("No code in this entry");
                continue;
            }

            var segmentCache = new Dictionary<int, byte[]>();
            try
            {
                byte[] seg0 = DecompressSegment(data.CompressedBlob, segOffsets, segCompLens, segDecompLens, 0, segmentCache);
                IReadOnlyList<BlobDirectoryEntry> directory = ShaderSubProgramBlobParser.ParseDirectory(seg0, hasSegmentField);

                int warningsBefore = warnings.Count;
                if (data.IsLegacy53Or54)
                {
                    ExtractLegacyBlobVariants(directory, seg0, unityVersion, passVariants, warnings);
                }
                else
                {
                    ExtractModernPlatformVariants(
                        data,
                        p,
                        gpuPlatform,
                        platformBackend,
                        directory,
                        segOffsets,
                        segCompLens,
                        segDecompLens,
                        segmentCache,
                        unityVersion,
                        passVariants,
                        warnings);
                }

                if (warnings.Count > warningsBefore)
                {
                    hasBlobError = true;
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"Platform {gpuPlatform}: blob error - {ex.Message}");
                hasBlobError = true;
            }
        }

        // Combined-stage quirk: for GLSL/GLES/Vulkan, FS either has codeLen == 0 or is omitted in 2021.2+ while VS holds both stages.
        ApplyCombinedStageQuirk(passVariants);

        var variants = new List<ShaderProgramVariant>(passVariants.Count);
        foreach (var (passIndex, variant) in passVariants)
        {
            variants.Add(variant);
            if (passIndex >= 0)
            {
                AttachVariantToPass(data.SubShaders, passIndex, variant);
            }
        }

        foreach (ShaderProgramVariant v in variants)
        {
            backendsSet.Add(v.GraphicsApi);
            countsByBackend[v.GraphicsApi] = countsByBackend.GetValueOrDefault(v.GraphicsApi) + 1;
        }

        // Also register platforms reported in header even if 0 variants were materialized.
        foreach (uint rawPlat in data.Platforms)
        {
            GraphicsBackend b = ShaderEnumMappings.ToGraphicsBackend((UnityGpuPlatform)unchecked((int)rawPlat));
            if (b != GraphicsBackend.Unknown)
            {
                backendsSet.Add(b);
            }
        }

        ShaderStatus status = hasBlobError ? ShaderStatus.Partial : ShaderStatus.Ok;
        byte[] trailerBytes = unparsedTrailer ?? Array.Empty<byte>();

        var shader = new ParsedShader
        {
            Name = data.Name,
            UnityVersion = unityVersion.ToString(),
            SourceFile = sourceFile,
            ParseMode = parseMode,
            Properties = data.Properties,
            SubShaders = data.SubShaders,
            FallbackName = data.FallbackName,
            CustomEditorName = data.CustomEditorName,
            Dependencies = data.Dependencies ?? Array.Empty<ShaderDependency>(),
            CustomEditorForRenderPipelines = data.CustomEditorForRenderPipelines ?? Array.Empty<CustomEditorForRenderPipeline>(),
            DisableNoSubshadersMessage = data.DisableNoSubshadersMessage,
            LegacyScript = data.LegacyScript,
            BackendsPresent = backendsSet.OrderBy(b => b).ToArray(),
            VariantCountsByBackend = countsByBackend,
            Status = status,
            Variants = variants,
            Warnings = warnings,
            UnparsedTrailer = trailerBytes
        };

        shader.Classification = ShaderOriginClassifier.Classify(shader);
        shader.ReconstructedShaderLab = DefaultWriter.Write(shader);
        return shader;
    }

    private static void ExtractLegacyBlobVariants(
        IReadOnlyList<BlobDirectoryEntry> directory,
        byte[] seg0,
        UnityVersion unityVersion,
        List<(int PassIndex, ShaderProgramVariant Variant)> variants,
        List<string> warnings)
    {
        for (int i = 0; i < directory.Count; i++)
        {
            BlobDirectoryEntry entry = directory[i];
            if ((long)entry.Offset + entry.Length > seg0.Length)
            {
                warnings.Add($"Blob entry #{i} out of bounds ({entry.Offset}+{entry.Length} > {seg0.Length}).");
                continue;
            }

            ParsedSubProgramBlob sp = ShaderSubProgramBlobParser.ParseSubProgram(seg0.AsSpan((int)entry.Offset, (int)entry.Length));
            var (typeName, backend, impliedStage) = ShaderEnumMappings.ResolveGpuProgramType(sp.RawProgramType, unityVersion);
            UnityGpuPlatform expectedPlat = ShaderEnumMappings.ResolveExpectedGpuPlatform(sp.RawProgramType, unityVersion) ?? UnityGpuPlatform.Unknown;
            ShaderStage stage = impliedStage ?? InferLegacyStage(sp.ProgramCode, i);
            List<string> kws = sp.GlobalKeywords.Concat(sp.LocalKeywords).Where(k => !string.IsNullOrWhiteSpace(k)).Distinct().ToList();

            variants.Add((-1, new ShaderProgramVariant
            {
                Stage = stage,
                GraphicsApi = backend,
                GraphicsApiLabel = $"{typeName} (5.x Blob #{i})",
                GpuPlatformId = (int)expectedPlat,
                GpuPlatformName = expectedPlat.ToString(),
                GpuProgramTypeId = sp.RawProgramType,
                GpuProgramTypeName = typeName,
                SubProgramVersion = sp.Version,
                BlobIndex = (uint)i,
                Keywords = kws,
                RawBlob = sp.ProgramCode,
                ProgramHash = ComputeSha256Hex(sp.ProgramCode),
                ConversionSucceeded = false,
                RawDisassembly = BuildHexOrTextPreview(sp.ProgramCode),
                ConvertedHlsl = "// Stage 2: Backend converters will be implemented in Stage 4."
            }));
        }
    }

    private static void ExtractModernPlatformVariants(
        ExtractedShaderData data,
        int platformIndex,
        UnityGpuPlatform gpuPlatform,
        GraphicsBackend platformBackend,
        IReadOnlyList<BlobDirectoryEntry> directory,
        uint[] segOffsets,
        uint[] segCompLens,
        uint[] segDecompLens,
        Dictionary<int, byte[]> segmentCache,
        UnityVersion unityVersion,
        List<(int PassIndex, ShaderProgramVariant Variant)> variants,
        List<string> warnings)
    {
        // Note: SerializedProgram lists all subprograms across platforms. Match by GPU program backend compatibility.
        var seenEntries = new HashSet<(int PassIdx, ShaderStage Stage, uint BlobIdx)>();
        bool isCombinedStagePlatform = ShaderSubProgramBlobParser.IsCombinedStageBackend(platformBackend);

        foreach (ExtractedSubProgramRef r in data.SubProgramRefs)
        {
            if (r.BlobIndex >= directory.Count)
            {
                continue;
            }

            var (refTypeName, refBackend, _) = ShaderEnumMappings.ResolveGpuProgramType(r.RawGpuProgramType, unityVersion);
            bool isPotentialCombinedFrag = isCombinedStagePlatform && r.Stage == ShaderStage.Fragment && r.RawGpuProgramType == 0;
            if (!isPotentialCombinedFrag &&
                !IsCompatibleWithPlatform(r.RawGpuProgramType, gpuPlatform, refBackend, platformBackend, unityVersion))
            {
                continue;
            }

            BlobDirectoryEntry dirEntry = directory[(int)r.BlobIndex];
            if (dirEntry.Segment >= segOffsets.Length)
            {
                if (!isPotentialCombinedFrag)
                {
                    warnings.Add($"Platform {gpuPlatform}: blob #{r.BlobIndex} references invalid segment {dirEntry.Segment}.");
                }
                continue;
            }

            byte[] segBytes = DecompressSegment(data.CompressedBlob, segOffsets, segCompLens, segDecompLens, (int)dirEntry.Segment, segmentCache);
            if ((long)dirEntry.Offset + dirEntry.Length > segBytes.Length)
            {
                if (!isPotentialCombinedFrag)
                {
                    warnings.Add($"Platform {gpuPlatform}: blob #{r.BlobIndex} out of bounds.");
                }
                continue;
            }

            ReadOnlySpan<byte> entrySpan = segBytes.AsSpan((int)dirEntry.Offset, (int)dirEntry.Length);
            if ((data.ParameterBlobRefs is not null && data.ParameterBlobRefs.Contains((r.RawGpuProgramType, r.BlobIndex))) ||
                ShaderSubProgramBlobParser.LooksLikeParameterBlob(entrySpan))
            {
                // Reflection/ParameterBlob entries are never executable GPU program variants.
                continue;
            }

            ParsedSubProgramBlob sp;
            if (isPotentialCombinedFrag)
            {
                try
                {
                    sp = ShaderSubProgramBlobParser.ParseSubProgram(entrySpan);
                }
                catch (InvalidDataException)
                {
                    continue;
                }

                if (sp.ProgramCode.Length != 0)
                {
                    continue;
                }

                if (sp.RawProgramType != 0)
                {
                    var (_, innerBackend, _) = ShaderEnumMappings.ResolveGpuProgramType(sp.RawProgramType, unityVersion);
                    if (!IsCompatibleWithPlatform(sp.RawProgramType, gpuPlatform, innerBackend, platformBackend, unityVersion))
                    {
                        continue;
                    }
                }
            }
            else
            {
                sp = ShaderSubProgramBlobParser.ParseSubProgram(entrySpan);
            }

            if (!seenEntries.Add((r.PassIndex, r.Stage, r.BlobIndex)))
            {
                continue;
            }

            var (blobTypeName, blobBackend, _) = ShaderEnumMappings.ResolveGpuProgramType(sp.RawProgramType, unityVersion);
            GraphicsBackend effectiveBackend = blobBackend != GraphicsBackend.Unknown ? blobBackend : platformBackend;
            string effectiveTypeName = blobTypeName.StartsWith("Unknown(", StringComparison.Ordinal) && !refTypeName.StartsWith("Unknown(", StringComparison.Ordinal)
                ? refTypeName
                : blobTypeName;

            var mergedKeywords = new List<string>(r.Keywords);
            foreach (string gk in sp.GlobalKeywords)
            {
                if (!string.IsNullOrWhiteSpace(gk) && !mergedKeywords.Contains(gk, StringComparer.Ordinal))
                {
                    mergedKeywords.Add(gk);
                }
            }
            foreach (string lk in sp.LocalKeywords)
            {
                if (!string.IsNullOrWhiteSpace(lk) && !mergedKeywords.Contains(lk, StringComparer.Ordinal))
                {
                    mergedKeywords.Add(lk);
                }
            }

            ShaderProgramParameters? effectiveParams = r.Parameters;
            if (r.ParameterBlobIndex is uint pbi && pbi < directory.Count)
            {
                BlobDirectoryEntry pbEntry = directory[(int)pbi];
                if (pbEntry.Segment < segOffsets.Length)
                {
                    byte[] pbSeg = DecompressSegment(data.CompressedBlob, segOffsets, segCompLens, segDecompLens, (int)pbEntry.Segment, segmentCache);
                    if ((long)pbEntry.Offset + pbEntry.Length <= pbSeg.Length &&
                        ShaderSubProgramBlobParser.TryParseParameterBlob(pbSeg.AsSpan((int)pbEntry.Offset, (int)pbEntry.Length), out ShaderProgramParameters? parsedPb, out _) &&
                        parsedPb is not null)
                    {
                        effectiveParams = MergeParameters(parsedPb, r.Parameters);
                    }
                }
            }

            var variant = new ShaderProgramVariant
            {
                Stage = r.Stage,
                GraphicsApi = effectiveBackend,
                GraphicsApiLabel = $"{effectiveTypeName} ({gpuPlatform})",
                GpuPlatformId = (int)gpuPlatform,
                GpuPlatformName = gpuPlatform.ToString(),
                GpuProgramTypeId = sp.RawProgramType,
                GpuProgramTypeName = effectiveTypeName,
                SubProgramVersion = sp.Version,
                BlobIndex = r.BlobIndex,
                Keywords = mergedKeywords,
                RawBlob = sp.ProgramCode,
                ProgramHash = ComputeSha256Hex(sp.ProgramCode),
                Parameters = effectiveParams,
                ConversionSucceeded = false,
                RawDisassembly = BuildHexOrTextPreview(sp.ProgramCode),
                ConvertedHlsl = "// Stage 2: Parsed blob only (converters arrive in Stage 4)."
            };

            variants.Add((r.PassIndex, variant));
        }
    }

    private static ShaderProgramParameters MergeParameters(ShaderProgramParameters primary, ShaderProgramParameters? fallback)
    {
        if (fallback is null)
        {
            return primary;
        }

        // Prefer ParameterBlob entries for CBs/bindings/textures, supplementing any missing tables from m_CommonParameters.
        return new ShaderProgramParameters(
            primary.VectorParams.Count > 0 ? primary.VectorParams : fallback.VectorParams,
            primary.MatrixParams.Count > 0 ? primary.MatrixParams : fallback.MatrixParams,
            primary.TextureParams.Count > 0 ? primary.TextureParams : fallback.TextureParams,
            primary.BufferParams.Count > 0 ? primary.BufferParams : fallback.BufferParams,
            primary.ConstantBuffers.Count > 0 ? primary.ConstantBuffers : fallback.ConstantBuffers,
            primary.ConstantBufferBindings.Count > 0 ? primary.ConstantBufferBindings : fallback.ConstantBufferBindings,
            primary.UavParams.Count > 0 ? primary.UavParams : fallback.UavParams,
            primary.Samplers.Count > 0 ? primary.Samplers : fallback.Samplers);
    }

    private static void AttachVariantToPass(IReadOnlyList<ShaderSubShader> subShaders, int globalPassIndex, ShaderProgramVariant variant)
    {
        int idx = 0;
        foreach (ShaderSubShader ss in subShaders)
        {
            foreach (ShaderPass pass in ss.Passes)
            {
                if (idx == globalPassIndex)
                {
                    pass.Variants.Add(variant);
                    return;
                }
                idx++;
            }
        }
    }

    private static void ApplyCombinedStageQuirk(List<(int PassIndex, ShaderProgramVariant Variant)> passVariants)
    {
        // Case A: Existing empty-code Fragment variants on combined-stage backends inherit the paired Vertex payload.
        for (int i = 0; i < passVariants.Count; i++)
        {
            var (passIdx, v) = passVariants[i];
            if (v.Stage != ShaderStage.Fragment || v.RawBlob.Length > 0 || !ShaderSubProgramBlobParser.IsCombinedStageBackend(v.GraphicsApi))
            {
                continue;
            }

            int partnerIdx = FindMatchingCombinedVertexIndex(passVariants, passIdx, v, requireSameKeywords: true);
            if (partnerIdx < 0)
            {
                partnerIdx = FindMatchingCombinedVertexIndex(passVariants, passIdx, v, requireSameKeywords: false);
            }

            if (partnerIdx >= 0)
            {
                var (partnerPassIdx, partner) = passVariants[partnerIdx];
                if (!partner.IsCombinedStagePayload)
                {
                    passVariants[partnerIdx] = (partnerPassIdx, CloneVariant(partner, isCombined: true));
                }

                int effectiveGpuTypeId = v.GpuProgramTypeId != 0 ? v.GpuProgramTypeId : partner.GpuProgramTypeId;
                string effectiveGpuTypeName = v.GpuProgramTypeId != 0 ? v.GpuProgramTypeName : partner.GpuProgramTypeName;

                passVariants[i] = (passIdx, new ShaderProgramVariant
                {
                    Stage = v.Stage,
                    GraphicsApi = v.GraphicsApi,
                    GraphicsApiLabel = v.GraphicsApiLabel + " [Combined w/ VS]",
                    GpuPlatformId = v.GpuPlatformId,
                    GpuPlatformName = v.GpuPlatformName,
                    GpuProgramTypeId = effectiveGpuTypeId,
                    GpuProgramTypeName = effectiveGpuTypeName,
                    SubProgramVersion = v.SubProgramVersion,
                    BlobIndex = v.BlobIndex,
                    IsCombinedStagePayload = true,
                    Keywords = v.Keywords,
                    RawBlob = partner.RawBlob,
                    ProgramHash = partner.ProgramHash,
                    ConversionSucceeded = false,
                    RawDisassembly = partner.RawDisassembly,
                    ConvertedHlsl = "// Stage 2: Combined-stage GL/Vulkan payload inherited from Vertex entry."
                });
            }
        }

        // Case B: In 2021.2+ player builds, Unity often omits empty ProgFragment subprogram refs for combined GL/Vulkan blobs.
        int countBeforeCaseB = passVariants.Count;
        for (int i = 0; i < countBeforeCaseB; i++)
        {
            var (passIdx, v) = passVariants[i];
            if (v.Stage != ShaderStage.Vertex || v.RawBlob.Length == 0 || !ShaderSubProgramBlobParser.IsCombinedStageBackend(v.GraphicsApi))
            {
                continue;
            }

            bool hasPairedFragment = false;
            for (int j = 0; j < passVariants.Count; j++)
            {
                var (otherPassIdx, other) = passVariants[j];
                if (otherPassIdx == passIdx &&
                    other.Stage == ShaderStage.Fragment &&
                    other.GraphicsApi == v.GraphicsApi &&
                    other.GpuProgramTypeId == v.GpuProgramTypeId &&
                    other.Keywords.SequenceEqual(v.Keywords, StringComparer.Ordinal))
                {
                    hasPairedFragment = true;
                    break;
                }
            }

            if (hasPairedFragment || !HasCombinedFragmentPayload(v.GraphicsApi, v.RawBlob))
            {
                continue;
            }

            if (!v.IsCombinedStagePayload)
            {
                passVariants[i] = (passIdx, CloneVariant(v, isCombined: true));
            }

            passVariants.Add((passIdx, new ShaderProgramVariant
            {
                Stage = ShaderStage.Fragment,
                GraphicsApi = v.GraphicsApi,
                GraphicsApiLabel = $"{v.GraphicsApiLabel} [Combined w/ VS]",
                GpuPlatformId = v.GpuPlatformId,
                GpuPlatformName = v.GpuPlatformName,
                GpuProgramTypeId = v.GpuProgramTypeId,
                GpuProgramTypeName = v.GpuProgramTypeName,
                SubProgramVersion = v.SubProgramVersion,
                BlobIndex = v.BlobIndex,
                IsCombinedStagePayload = true,
                Keywords = v.Keywords,
                RawBlob = v.RawBlob,
                ProgramHash = v.ProgramHash,
                ConversionSucceeded = false,
                RawDisassembly = v.RawDisassembly,
                ConvertedHlsl = "// Stage 2: Combined-stage GL/Vulkan payload inherited from Vertex entry."
            }));
        }
    }

    private static int FindMatchingCombinedVertexIndex(
        List<(int PassIndex, ShaderProgramVariant Variant)> passVariants,
        int passIdx,
        ShaderProgramVariant frag,
        bool requireSameKeywords)
    {
        for (int j = 0; j < passVariants.Count; j++)
        {
            var (otherPassIdx, other) = passVariants[j];
            if (passIdx >= 0 && otherPassIdx != passIdx)
            {
                continue;
            }

            if (other.Stage != ShaderStage.Vertex ||
                other.GraphicsApi != frag.GraphicsApi ||
                other.RawBlob.Length == 0)
            {
                continue;
            }

            if (requireSameKeywords)
            {
                if (frag.GpuProgramTypeId != 0 && other.GpuProgramTypeId != frag.GpuProgramTypeId)
                {
                    continue;
                }

                if (!other.Keywords.SequenceEqual(frag.Keywords, StringComparer.Ordinal))
                {
                    continue;
                }
            }

            return j;
        }

        return -1;
    }

    private static bool HasCombinedFragmentPayload(GraphicsBackend backend, byte[] rawBlob)
    {
        if (backend is GraphicsBackend.Glsl or GraphicsBackend.Gles)
        {
            string source = Encoding.UTF8.GetString(rawBlob);
            return source.Contains("#ifdef FRAGMENT", StringComparison.Ordinal);
        }

        if (backend == GraphicsBackend.Spirv && rawBlob.Length >= 20)
        {
            int fragOffset = BinaryPrimitives.ReadInt32LittleEndian(rawBlob.AsSpan(12, 4));
            int fragLen = BinaryPrimitives.ReadInt32LittleEndian(rawBlob.AsSpan(16, 4));
            return fragLen > 0 && fragOffset >= 20 && (long)fragOffset + fragLen <= rawBlob.Length;
        }

        return false;
    }

    private static ShaderProgramVariant CloneVariant(ShaderProgramVariant source, bool isCombined) => new()
    {
        Stage = source.Stage,
        GraphicsApi = source.GraphicsApi,
        GraphicsApiLabel = source.GraphicsApiLabel,
        GpuPlatformId = source.GpuPlatformId,
        GpuPlatformName = source.GpuPlatformName,
        GpuProgramTypeId = source.GpuProgramTypeId,
        GpuProgramTypeName = source.GpuProgramTypeName,
        SubProgramVersion = source.SubProgramVersion,
        BlobIndex = source.BlobIndex,
        IsCombinedStagePayload = isCombined,
        Keywords = source.Keywords,
        RawBlob = source.RawBlob,
        ProgramHash = source.ProgramHash,
        ConvertedHlsl = source.ConvertedHlsl,
        RawDisassembly = source.RawDisassembly,
        ConversionSucceeded = source.ConversionSucceeded,
        Warnings = source.Warnings,
        ErrorMessage = source.ErrorMessage
    };

    private static bool IsCompatibleWithPlatform(
        int rawGpuProgramType,
        UnityGpuPlatform gpuPlatform,
        GraphicsBackend refBackend,
        GraphicsBackend platformBackend,
        UnityVersion unityVersion)
    {
        var expectedPlatform = ShaderEnumMappings.ResolveExpectedGpuPlatform(rawGpuProgramType, unityVersion);
        if (expectedPlatform.HasValue)
        {
            return expectedPlatform.Value == gpuPlatform
                || (expectedPlatform.Value == UnityGpuPlatform.Gles3x && gpuPlatform == UnityGpuPlatform.GlesDesktop);
        }

        if (refBackend == GraphicsBackend.Console && platformBackend == GraphicsBackend.Console)
        {
            return true;
        }

        if (platformBackend == GraphicsBackend.Unknown && refBackend == GraphicsBackend.Unknown)
        {
            return rawGpuProgramType != 0;
        }

        return false;
    }

    private static byte[] DecompressSegment(
        byte[] compressedBlob,
        uint[] offsets,
        uint[] compLens,
        uint[] decompLens,
        int segmentIndex,
        Dictionary<int, byte[]> cache)
    {
        if (cache.TryGetValue(segmentIndex, out byte[]? existing))
        {
            return existing;
        }

        uint off = offsets[segmentIndex];
        uint clen = compLens[segmentIndex];
        uint dlen = decompLens[segmentIndex];
        if ((long)off + clen > compressedBlob.Length)
        {
            throw new InvalidDataException($"Compressed segment {segmentIndex} ({off}+{clen}) exceeds compressedBlob length ({compressedBlob.Length}).");
        }

        byte[] decompressed = Lz4BlockDecoder.Decompress(compressedBlob.AsSpan((int)off, (int)clen), (int)dlen);
        cache[segmentIndex] = decompressed;
        return decompressed;
    }

    private static string ComputeSha256Hex(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        byte[] hash = SHA256.HashData(bytes);
        return Convert.ToHexStringLower(hash);
    }

    private static ShaderStage InferLegacyStage(byte[] code, int index)
    {
        if (code.Length >= 6)
        {
            string head = Encoding.ASCII.GetString(code, 0, Math.Min(64, code.Length));
            if (head.Contains("#ifdef VERTEX", StringComparison.Ordinal)) return ShaderStage.Vertex;
            if (head.Contains("#ifdef FRAGMENT", StringComparison.Ordinal)) return ShaderStage.Fragment;
        }
        return index % 2 == 0 ? ShaderStage.Vertex : ShaderStage.Fragment;
    }

    private static string BuildHexOrTextPreview(byte[] code)
    {
        if (code.Length == 0)
        {
            return "(empty program code - 0 bytes)";
        }

        // Plain GLSL/MSL text detection
        int checkLen = Math.Min(64, code.Length);
        bool looksText = true;
        for (int i = 0; i < checkLen; i++)
        {
            byte b = code[i];
            if (b != 0x09 && b != 0x0A && b != 0x0D && (b < 0x20 || b > 0x7E))
            {
                looksText = false;
                break;
            }
        }

        if (looksText)
        {
            return Encoding.UTF8.GetString(code);
        }

        var sb = new StringBuilder();
        sb.AppendLine($"// Binary GPU payload ({code.Length} bytes)");
        int maxBytes = Math.Min(code.Length, 512);
        for (int i = 0; i < maxBytes; i += 16)
        {
            int count = Math.Min(16, maxBytes - i);
            sb.Append($"{i:X4}: ");
            for (int j = 0; j < 16; j++)
            {
                sb.Append(j < count ? $"{code[i + j]:X2} " : "   ");
            }
            sb.Append(" ");
            for (int j = 0; j < count; j++)
            {
                byte c = code[i + j];
                sb.Append(c is >= 32 and <= 126 ? (char)c : '.');
            }
            sb.AppendLine();
        }
        if (code.Length > maxBytes)
        {
            sb.AppendLine($"... ({code.Length - maxBytes} more bytes)");
        }
        return sb.ToString();
    }

    private static string BuildStage2SummaryText(
        string name,
        UnityVersion version,
        string sourceFile,
        string parseMode,
        uint[] platforms,
        List<ShaderProgramVariant> variants,
        Dictionary<GraphicsBackend, int> countsByBackend,
        List<string> warnings,
        byte[] unparsedTrailer)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// Stage 2 Parse Summary (ShaderLabWriter & converters arrive in Stages 3-4)");
        sb.AppendLine($"// Shader: {name}");
        sb.AppendLine($"// Unity Version: {version} | Parse Mode: {parseMode}");
        sb.AppendLine($"// Source: {sourceFile}");
        sb.AppendLine($"// Platforms: {(platforms.Length == 0 ? "(none)" : string.Join(", ", platforms.Select(p => ((UnityGpuPlatform)(int)p).ToString())))}");
        sb.AppendLine($"// Variants: {variants.Count} ({string.Join(", ", countsByBackend.Select(kv => $"{kv.Key}:{kv.Value}"))})");
        if (unparsedTrailer.Length > 0)
        {
            sb.AppendLine($"// UnparsedTrailer: {unparsedTrailer.Length} byte(s) [{Convert.ToHexString(unparsedTrailer)}]");
        }
        if (warnings.Count > 0)
        {
            sb.AppendLine("// Warnings:");
            foreach (string w in warnings)
            {
                sb.AppendLine($"//   - {w}");
            }
        }
        return sb.ToString();
    }

    public static ParsedShader BuildSkippedShader(
        string name,
        UnityVersion unityVersion,
        string sourceFile,
        string parseMode,
        string reason)
    {
        string summary = $"""
            // Stage 2 SKIPPED
            // Shader: {name}
            // Unity Version: {unityVersion} | Parse Mode: {parseMode}
            // Reason: {reason}
            """;

        return new ParsedShader
        {
            Name = name,
            UnityVersion = unityVersion.ToString(),
            SourceFile = sourceFile,
            ParseMode = parseMode,
            Status = ShaderStatus.Skipped,
            FailureReason = reason,
            FailingField = "Object.ByteSize",
            FailingOffset = 0,
            ExpectedByteSize = 0,
            Warnings = [reason],
            ReconstructedShaderLab = summary
        };
    }

    private static ParsedShader BuildUnsupportedShader(
        string name,
        UnityVersion unityVersion,
        string sourceFile,
        string parseMode,
        string reason)
    {
        string summary = $"""
            // Stage 2 UNSUPPORTED
            // Shader: {name}
            // Unity Version: {unityVersion} | Parse Mode: {parseMode}
            // Reason: {reason}
            """;

        return new ParsedShader
        {
            Name = name,
            UnityVersion = unityVersion.ToString(),
            SourceFile = sourceFile,
            ParseMode = parseMode,
            Status = ShaderStatus.Unsupported,
            FailureReason = reason,
            FailingField = "UnityVersion",
            FailingOffset = 0,
            Warnings = [reason],
            ReconstructedShaderLab = summary
        };
    }

    private static ParsedShader BuildFailedShader(
        string name,
        UnityVersion unityVersion,
        string sourceFile,
        string parseMode,
        string failingField,
        long failingOffset,
        long expectedSize,
        string reason)
    {
        string summary = $"""
            // Stage 2 Parse FAILED
            // Shader: {name}
            // Unity Version: {unityVersion} | Parse Mode: {parseMode}
            // Failing Field: {failingField} @ offset {failingOffset} / {expectedSize}
            // Reason: {reason}
            """;

        return new ParsedShader
        {
            Name = name,
            UnityVersion = unityVersion.ToString(),
            SourceFile = sourceFile,
            ParseMode = parseMode,
            Status = ShaderStatus.Failed,
            FailureReason = reason,
            FailingField = failingField,
            FailingOffset = failingOffset,
            ExpectedByteSize = expectedSize,
            Warnings = [reason],
            ReconstructedShaderLab = summary
        };
    }

    private static string? ExtractShaderNameFromScript(string script)
    {
        if (string.IsNullOrWhiteSpace(script)) return null;
        Match m = ScriptShaderNameRegex().Match(script);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static uint[] ExtractLegacyPlatformFromScript(string script)
    {
        if (string.IsNullOrEmpty(script)) return Array.Empty<uint>();
        var list = new List<uint>();
        if (script.Contains("!!GLES3", StringComparison.Ordinal)) list.Add((uint)UnityGpuPlatform.Gles3x);
        if (script.Contains("!!GLES", StringComparison.Ordinal)) list.Add((uint)UnityGpuPlatform.Gles20);
        if (script.Contains("d3d11", StringComparison.OrdinalIgnoreCase)) list.Add((uint)UnityGpuPlatform.D3D11);
        if (script.Contains("metal", StringComparison.OrdinalIgnoreCase)) list.Add((uint)UnityGpuPlatform.Metal);
        if (script.Contains("!!GL", StringComparison.Ordinal)) list.Add((uint)UnityGpuPlatform.GlCore);
        if (list.Count == 0 && script.Contains("SubProgram", StringComparison.Ordinal)) list.Add(unchecked((uint)UnityGpuPlatform.Unknown));
        return list.Distinct().ToArray();
    }

    [GeneratedRegex(@"Shader\s+""([^""]+)""", RegexOptions.Compiled)]
    private static partial Regex ScriptShaderNameRegex();
}
