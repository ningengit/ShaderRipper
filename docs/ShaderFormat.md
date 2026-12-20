# Unity Shader Binary Format Research (`docs/ShaderFormat.md`)

> Stage 0 research document for **ShaderRipper**. Written in our own words from read-only inspection of reference repositories and direct binary verification against real Unity player builds. Contains no AssetRipper source code or class structures.

## Research Methodology & Reference Sources

1. **AssetRipper (`../AssetRipper-master`)** — Read-only GPLv3 reference used solely to verify Unity enum definitions, `SerializedShader` state/property metadata conventions, and high-level `Shader` asset behavior.
   - Note: AssetRipper's newest shader decompiler is closed-source (premium), and its `AssetRipper.SourceGenerated` TypeTree model classes are consumed from an external NuGet package rather than checked into the repo. The free repository provides shader enums, `SerializedShader` extension helpers, `DummyShaderTextExporter`, `SimpleShaderExporter`, `Pass504_FixShaderName`, and `Licenses/Smolv.md`.
2. **AssetsTools.NET (`../AssetsTools.NET-main`)** — Reference for `UnityFS` bundle headers, LZ4/LZMA decompression, and serialized `.assets` file reading APIs.
3. **HLSLcc (`../HLSLcc-master`)** — Reference for Unity's DXBC-to-GLSL/Metal/SPIR-V translator output conventions (prefixes, matrix naming, UBO wrapping, and Metal entry point syntax).
4. **Direct Empirical Binary Verification** — Verified against real Unity builds in `testdata/template` (`5.3.1f1`, `5.4.6f3`, `5.5.6f1`, `5.6.7f1`, `2018.4.36f1`, `2019.4.41f2`, `2020.3.49f1`, `2022.3.62f3`, `6000.3.29f1`, `6000.5.11f1`, `6000.6.12f1`, `6000.7.0f1`, `7000.0.0a23`) across Windows (D3D11), Linux (GLCore + Vulkan), and Android (GLES2 + GLES3 + Vulkan).

### Toolchain Compatibility Notes (For Later Stages)

- **DXDecompiler**: `../DXDecompiler-master/src/DXDecompiler/DXDecompiler.csproj` targets `netstandard2.0`, so `DXDecompiler` can be referenced directly from `.NET 8` without an external wrapper process.
- **SPIR-V / GLSL Tools**: `C:\VulkanSDK\1.4.363.1\Bin\` contains `spirv-cross.exe` and `glslangValidator.exe` (to be copied/configured in `ShaderRipper/tools/` or Settings).
- **SDK**: `.NET 11.0.101` SDK is installed on this machine (supports `net8.0` target frameworks).

---

## 1. Container & `Shader` (ClassID 48) Object Layout by Unity Version Range

### Bundle & Serialized File Container Notes

- **`UnityFS` AssetBundles** (ref: `../AssetsTools.NET-main/AssetTools.NET/Standard/AssetsBundleFileFormat/AssetBundleHeader.cs`, `AssetBundleFSHeader.cs`, `AssetBundleFSHeaderFlags.cs`, `../AssetsTools.NET-main/AssetTools.NET/Extra/Decompressors/LZ4/`):
  - Header fields (`Signature`, `Version`, `GenerationVersion`, `EngineVersion`, `FileStreamHeader`) are **big-endian**.
  - Block storage supports None, LZMA, LZ4, and LZ4HC (via `AssetBundleFSHeaderFlags.CompressionMask`).
  - Bundle format `>= 7` aligns header/directory offsets to 16-byte boundaries (and honors `BlockInfoNeedPaddingAtStart` / `BlockAndDirAtEnd` flags).
- **Serialized `.assets` / `unity_builtin_extra` files** (verified on `testdata/template` and ref: `../AssetsTools.NET-main/AssetTools.NET/Standard/AssetsFileFormat/AssetsFileHeader.cs`):
  - Serialized format `>= 22` (observed in Unity `2020.3.49f1` through `7000.0.0a23`) widens `fileSize`, `dataOffset`, and per-object `byteStart` to 64-bit integers.
  - Standalone player `unity_builtin_extra` files typically strip TypeTrees (`hasTypeTree == 0` observed across `2018.4`–`7000.0` `testdata/template` builds). Parsers must support both TypeTree-backed reading (via `AssetsTools.NET` + `classdata.tpk`) and version-branched binary reading.
- **Primitive alignment rules inside Unity object streams**:
  - Little-endian for object payloads on Windows/Linux/Android.
  - Strings are `int32 byteLength` + UTF-8 bytes, padded to a 4-byte boundary.
  - Byte arrays and `uint8[]` / `uint16[]` vectors are padded to a 4-byte boundary after their elements; `bool` (`uint8`) fields are padded to 4 bytes at the end of a struct or immediately before 4-byte-aligned fields unless packed with adjacent `uint8`/`int8` fields.

### Unity 5.3 – 5.4

*(Empirically verified byte-for-byte on `5.3.1f1` and `5.4.6f3` Android `unity_builtin_extra`; ref: `../AssetRipper-master/Source/AssetRipper.Export.UnityProjects/Shaders/SimpleShaderExporter.cs`)*

Unity 5.3–5.4 does **not** use `m_ParsedForm` (`SerializedShader`). Instead, the ShaderLab declaration and `SubProgram "..."` stubs are stored as plain text in `m_Script`, backed by a single LZ4-compressed `m_SubProgramBlob`:

1. `m_Name` (`string`, aligned)
2. `m_Script` (`string`, aligned) — ShaderLab source text containing compiled `Program` / `SubProgram` blocks referencing entries in the blob (or raw uncompiled ShaderLab source when `decompressedSize == 0`, per `SimpleShaderExporter.cs`)
3. `m_PathName` (`string`, aligned)
4. `decompressedSize` (`uint32`)
5. `m_SubProgramBlob` (`int32 length` + `byte[length]`, aligned; raw LZ4 block compressed)
6. `m_Dependencies` (`int32 count` + `PPtr<Shader>[]`, each `{ int32 fileID, int64 pathID }`)
7. `m_ShaderIsBaked` (`bool` / `uint8`, aligned)

### Unity 5.5 – 5.6

*(Verified 24/24 shaders on `5.5.6f1` Android `unity_builtin_extra` and 6/27 on `5.6.7f1`; refs: `../AssetRipper-master/Source/AssetRipper.AssemblyDumper/Passes/Pass504_FixShaderName.cs`, `../AssetRipper-master/Source/AssetRipper.Export.UnityProjects/Shaders/DummyShaderTextExporter.cs`, `../AssetRipper-master/Source/AssetRipper.SourceGenerated.Extensions/SerializedShaderStateExtensions.cs`, `SerializedShaderRTBlendStateExtensions.cs`, `SerializedShaderFloatValueExtensions.cs`, `SerializedShaderVectorValueExtensions.cs`)*

Unity 5.5 replaces text-embedded `m_Script` with a binary `m_ParsedForm` (`SerializedShader`) and splits compiled GPU code into per-platform compressed chunks:

- **Top-level `Shader` fields**:
  1. `m_Name` (`string`, aligned) — usually empty `""` because the canonical ShaderLab path (e.g. `"Legacy Shaders/VertexLit"`) is stored in `m_ParsedForm.m_Name` (ref: `Pass504_FixShaderName.cs`).
  2. `m_ParsedForm` (`SerializedShader`, see below)
  3. `platforms` (`uint32[]`) — `GPUPlatform` IDs
  4. `offsets` (`uint32[]`) — byte offset into `compressedBlob` per platform
  5. `compressedLengths` (`uint32[]`) — compressed byte length per platform
  6. `decompressedLengths` (`uint32[]`) — decompressed byte length per platform
  7. `compressedBlob` (`byte[]`, aligned) — concatenated raw LZ4 blocks
  8. `m_Dependencies` (`PPtr<Shader>[]`)
  9. `m_ShaderIsBaked` (`bool`, aligned)
  *(Note: `m_NonModifiableTextures` was confirmed absent in `5.5.6f1` and `5.6.7f1` `Hidden/Internal-StencilWrite` where trailing bytes after `compressedBlob` were 8 bytes = empty `m_Dependencies` + `m_ShaderIsBaked`.)*

- **`SerializedShader` layout**:
  1. `m_PropInfo` (`SerializedProperties` -> `SerializedProperty[]`):
     - `m_Name` (`string`)
     - `m_Description` (`string`)
     - `m_Attributes` (`string[]`)
     - `m_Type` (`int32`, `SerializedPropertyType`: `0=Color`, `1=Vector`, `2=Float`, `3=Range`, `4=Texture`; ref: `SerializedPropertyType.cs`)
     - `m_Flags` (`uint32`, `SerializedPropertyFlag`; ref: `SerializedPropertyFlag.cs`)
     - `m_DefValue[0..3]` (`float[4]`; for `Range`, `[0]` = default, `[1]` = min, `[2]` = max; ref: `DummyShaderTextExporter.cs`)
     - `m_DefTexture`: `m_DefaultName` (`string`), `m_TexDim` (`int32`: `1=any`, `2=2D`, `3=3D`, `4=Cube`, `5=2DArray`, `6=CubeArray`; ref: `DummyShaderTextExporter.cs`)
  2. `m_SubShaders` (`SerializedSubShader[]`):
     - `m_Passes` (`SerializedPass[]`):
       - `m_NameIndices` (`map<string, int32>`) — maps keyword strings to local/pass keyword IDs
       - `m_Type` (`int32`, `SerializedPassType`: `0=Pass`, `1=UsePass`, `2=GrabPass`)
       - `m_State` (`SerializedShaderState`):
         - `m_Name` (`string`)
         - `rtBlend[0..7]` (`SerializedShaderRTBlendState[8]`): each contains **7** `SerializedShaderFloatValue`s (`{ float val, string name }`): `srcBlend`, `destBlend`, `srcBlendAlpha`, `destBlendAlpha`, `blendOp`, `blendOpAlpha`, `colMask` (no per-RT boolean).
         - `rtSeparateBlend` (`bool`, aligned) — follows `rtBlend[7]`
         - `zTest`, `zWrite`, `culling`, `offsetFactor`, `offsetUnits`, `alphaToMask` (each a `SerializedShaderFloatValue`)
         - `stencilOp`, `stencilOpFront`, `stencilOpBack` (each 4 `SerializedShaderFloatValue`s: `pass`, `fail`, `zFail`, `comp`)
         - `stencilReadMask`, `stencilWriteMask`, `stencilRef` (each `SerializedShaderFloatValue`)
         - `fogStart`, `fogEnd`, `fogDensity` (each `SerializedShaderFloatValue`)
         - `fogColor` (`SerializedShaderVectorValue`: 4 `SerializedShaderFloatValue`s `x, y, z, w` + `string name`)
         - `fogMode` (`int32`), `gpuProgramID` (`int32`)
         - `m_Tags` (`map<string, string>`), `m_LOD` (`int32`), `lighting` (`bool`, aligned)
         - Note from `SerializedShaderFloatValueExtensions.cs`: an unset float-value name is `""` or `"<noninit>"`; any other string represents a ShaderLab property reference `[PropName]`.
       - `m_ProgramMask` (`uint32`) — bitmask of present stages using `1 << (int)ShaderType` (ref: `SerializedPassExtensions.cs`, `ShaderType.cs`)
       - 5 `SerializedProgram` blocks: `ProgVertex`, `ProgFragment`, `ProgGeometry`, `ProgHull`, `ProgDomain`
       - `m_HasInstancingVariant` (`bool`, aligned)
       - `m_UseName`, `m_Name`, `m_TextureName` (`string`s)
       - `m_Tags` (`map<string, string>`)
     - `m_Tags` (`map<string, string>`), `m_LOD` (`int32`)
  3. `m_Name` (`string`) — canonical shader name
  4. `m_CustomEditorName` (`string`)
  5. `m_FallbackName` (`string`)
  6. `m_Dependencies` (`pair<string, string>[]`)
  7. `m_DisableNoSubshadersMessage` (`bool`, aligned)

- **`SerializedProgram` & `SerializedSubProgram` (5.5)**:
  - `SerializedProgram` is `SerializedSubProgram[]`.
  - Each `SerializedSubProgram`:
    1. `m_BlobIndex` (`uint32`) — index into `ShaderSubProgramBlob` entry table
    2. `m_Channels`: `ShaderBindChannel[]` (`{ sbyte source, sbyte target }`, aligned) + `uint32 m_SourceMap`
    3. `m_KeywordIndices` (`uint16[]`) — **in 5.5.6f1, NOT 4-byte aligned before the next two bytes**; immediately followed by `int8 m_ShaderHardwareTier` + `int8 m_GpuProgramType`, then 4-byte aligned.
    4. Parameter metadata (`SerializedProgramParameters`):
       - `m_VectorParams` (16 bytes each: `int32 nameIndex, int32 index, int32 arraySize, sbyte type, sbyte dim, int16 pad`)
       - `m_MatrixParams` (16 bytes each: `int32 nameIndex, int32 index, int32 arraySize, sbyte type, sbyte rowCount, int16 pad`)
       - `m_TextureParams` (`int32 nameIndex, int32 index, sbyte dim`, aligned)
       - `m_BufferParams` (`int32 nameIndex, int32 index`)
       - `m_ConstantBuffers` (`int32 nameIndex`, `MatrixParams`, `VectorParams`, `int32 size`)
       - `m_ConstantBufferBindings` (`int32 nameIndex, int32 index`)
       - `m_UAVParams` (`int32 nameIndex, int32 index, int32 originalIndex`)

### Unity 2017.x – 2019.2

*(Verified 33/33 shaders on `2018.4.36f1` Windows; ref: `SerializedShaderStateExtensions.cs`)*

Incremental additions over 5.5–5.6:
- **`SerializedShaderState`**: adds `zClip` (`SerializedShaderFloatValue`) immediately before `zTest`.
- **`SerializedPass`**: adds `m_HasProceduralInstancingVariant` (`bool`, added in `2018.1`) immediately after `m_HasInstancingVariant` (both 1-byte bools precede the 4-byte alignment).
- **`SerializedSubProgram`**:
  - Adds 4-byte alignment after `m_KeywordIndices` (`2017.1+`).
  - `TextureParameter` adds `int32 m_SamplerIndex` and `uint8 m_MultiSampled` (`2017.3+`, before `m_Dim`, aligned).
  - `ConstantBuffer` adds `m_StructParams` (`StructParameter[]`, `2017.3+`).
  - `SerializedProgramParameters` adds `m_Samplers` (`SamplerParameter[]`: `{ uint32 sampler, int32 bindPoint }`, `2017.1+`).
  - Adds `int32 m_ShaderRequirements` at the end of each `SerializedSubProgram` (`2017.2+`).
- **Top-level `Shader`**: adds `m_NonModifiableTextures` (`map<string, PPtr<Texture>>`) between `m_Dependencies` and `m_ShaderIsBaked` (confirmed by 12 trailing bytes in `2018.4.36f1`: empty `m_Dependencies`, empty `m_NonModifiableTextures`, `m_ShaderIsBaked`).

### Unity 2019.3 – 2020.3

*(Verified 40/40 Win and 40/40 Linux on `2019.4.41f2`, 42/42 Win on `2020.3.49f1`; refs: `ShaderType.cs`, `SerializedPassExtensions.cs`)*

- **Top-level `Shader`**: `offsets`, `compressedLengths`, and `decompressedLengths` change from 1D `uint32[]` to **2D** `uint32[][]` (allowing multiple LZ4 chunks/segments per platform).
- **`SerializedPass`**:
  - Adds 6th `SerializedProgram` slot `ProgRayTracing` (`ShaderType.RayTracing = 6`, documented as `"2019.3 and greater"` in `ShaderType.cs`).
  - **`2020.2+`** (verified on `2020.3.49f1`): prepends `m_EditorDataHash` (`Hash128[]`), `m_Platforms` (`uint8[]`, aligned), `m_LocalKeywordMask` (`uint16[]`, aligned), and `m_GlobalKeywordMask` (`uint16[]`, aligned) before `m_NameIndices`.
- **`SerializedShaderState`**:
  - **`2020.1+`** (verified on `2020.3.49f1`): adds `conservative` (`SerializedShaderFloatValue`) immediately after `culling`.
- **`SerializedSubProgram` & `SerializedProgramParameters`**:
  - **`2019.1+`**: adds `m_LocalKeywordIndices` (`uint16[]`, aligned) after `m_GlobalKeywordIndices` (present in `2019.4.41f2` and `2020.3.49f1`).
  - **`2020.1+`**: `ConstantBufferBinding` adds `int32 m_ArraySize`.
  - **`2020.3.2+`** (verified on `2020.3.49f1`): `ConstantBuffer` adds `bool m_IsPartialCB` (aligned), and `SerializedProgram` adds `m_CommonParameters` (`SerializedProgramParameters`) after the subprograms array.

### Unity 2021.1 – 2022.3

*(Verified 42/42 Win and 42/42 Linux on `2022.3.62f3`; refs: `SerializedProgramExtensions.cs`, `SerializedPlayerSubProgramExtensions.cs`, `SerializedPropertyType.cs`)*

- **`SerializedPropertyType`**: adds `Int = 5` in `2021.1.0a2` (`SerializedPropertyType.cs`).
- **`SerializedShader`**:
  - **`2021.1+`**: adds `m_CustomEditorForRenderPipelines` (`pair<string, string>[]`) after `m_Dependencies`.
  - **`2021.2+`**: adds shader-wide `m_KeywordNames` (`string[]`) and `m_KeywordFlags` (`uint8[]`, aligned) right before `m_Name`.
- **`SerializedPass` (`2021.2+`)**:
  - Drops `m_LocalKeywordMask` and `m_GlobalKeywordMask` from the pass header (retains `m_EditorDataHash` and `m_Platforms` in `2022.3.62f3`).
- **`SerializedProgram` (`2021.2+` / `2022.1+`)** — exact field order verified on `2022.3.62f3`:
  1. `m_SubPrograms` (`SerializedSubProgram[]`, count `0` in player builds; `m_ShaderRequirements` widened to `int64` in `2021.1+`)
  2. `m_PlayerSubPrograms` (`SerializedPlayerSubProgram[][]`, outer vector indexed by platform/tier; each entry contains `uint32 m_BlobIndex`, `uint16[] m_KeywordIndices` (aligned), `int64 m_ShaderRequirements`, `uint8 m_GpuProgramType` (aligned))
  3. `m_ParameterBlobIndices` (`uint32[][]`, parallel to `m_PlayerSubPrograms`, indexing parameter-reflection entries in `ShaderSubProgramBlob`)
  4. `m_CommonParameters` (`SerializedProgramParameters`)
  5. `m_SerializedKeywordStateMask` (`uint16[]`, aligned; observed in `2022.3.62f3`)
- **Top-level `Shader` (`2021.3+`)**:
  - Adds `stageCounts` (`uint32[]`, one per platform) immediately after `compressedBlob` and before `m_Dependencies` (verified in `2022.3.62f3`: 20-byte tail on 1-platform Windows build, 24-byte tail on 2-platform Linux build).

### Unity 6000.x & 7000.0

*(Empirically observed on `6000.3.29f1` (41/46 shaders parsed), `6000.5.11f1` (41/46), `6000.6.12f1`, `6000.7.0f1`, `7000.0.0a23`)*

- **`SerializedPass`**: in `6000.3.29f1`–`7000.0.0a23` player builds, `m_EditorDataHash` and `m_Platforms` are omitted; each pass begins directly at `m_NameIndices`.
- **`6000.3` & `6000.5` trailing fields**: 24 additional bytes appear after `m_ShaderIsBaked` (a 16-byte hash + 8 bytes; exact field names are listed in Section 5).
- **`6000.6+` & `7000.0`**: introduce an additional 8-byte layout shift inside `SerializedProgram` and a new `m_GpuProgramType = 34 (0x22)` alongside `15` on Windows (listed in Section 5).

---

## 2. Per-Platform Blob Storage and Compression

### `GPUPlatform` (`ShaderCompilerPlatform`) Enum

*(Ref: `../AssetRipper-master/Source/AssetRipper.SourceGenerated.Extensions/Enums/Shader/GPUPlatform.cs`)*

| Value | Name | Notes |
|---:|---|---|
| -1 | `Unknown` | Uninitialized / sentinel |
| 0 | `None` / `OpenGL` | Legacy OpenGL |
| 1 | `D3D9` | Direct3D 9 |
| 2 | `Xbox360` | Xbox 360 |
| 3 | `PS3` | PlayStation 3 |
| 4 | `D3D11` | Direct3D 11 (FL10.0+) and D3D12 (FXC) |
| 5 | `Gles20` | OpenGL ES 2.0 / WebGL 1.0 (FXC + HLSLcc) |
| 6 | `GlesDesktop` | Legacy NaCl / desktop GLES |
| 7 | `Flash` | Legacy Flash |
| 8 | `D3D11_9x` | Direct3D 11 Feature Level 9.x |
| 9 | `Gles3x` | OpenGL ES 3.x / WebGL 2.0 (FXC + HLSLcc) |
| 10 | `Vita` | PlayStation Vita (`PSP2`) |
| 11 | `PS4` | PlayStation 4 |
| 12 | `XboxOne` | Xbox One |
| 13 | `PSM` | PlayStation Mobile |
| 14 | `Metal` | Apple Metal (FXC + HLSLcc) |
| 15 | `GlCore` | Desktop OpenGL 3+ (FXC + HLSLcc) |
| 16 | `N3DS` | Nintendo 3DS |
| 17 | `WiiU` | Nintendo Wii U |
| 18 | `Vulkan` | Vulkan SPIR-V (FXC + HLSLcc) |
| 19 | `Switch` | Nintendo Switch (NVN) |
| 20 | `XboxOne_D3D12` | Xbox One D3D12 |
| 21 | `GameCoreXboxOne` | GameCore Xbox One |
| 22 | `GameCoreSeries` | GameCore Xbox Series |
| 23 | `PS5` | PlayStation 5 |
| 24 | `PS5NGGC` | PlayStation 5 NGGC |
| 25 | `GameCore_25` | GameCore D3D12 |
| 26 | `WebGPU` | WebGPU |
| 27 | `Switch2` | Nintendo Switch 2 |

### Compression & Chunk Indexing

- **Algorithm**: **Raw LZ4 block** compression (no LZ4 frame header, no block-size prefix). Each compressed slice `compressedBlob[offset .. offset + compressedLength]` decompresses directly to `decompressedLength` bytes. Verified across every tested build from `5.3.1f1` to `6000.3.29f1`.
- **Indexing by Unity version**:
  - **5.3 – 5.4**: Single `m_SubProgramBlob` byte array and single `uint32 decompressedSize`.
  - **5.5 – 2019.2**: Single `compressedBlob` concatenated across platforms. Parallel 1D arrays `offsets[p]`, `compressedLengths[p]`, `decompressedLengths[p]` describe one LZ4 chunk per platform `p`.
  - **2019.3+**: Single `compressedBlob` concatenated across platforms and segments. Parallel 2D jagged arrays `offsets[p][s]`, `compressedLengths[p][s]`, `decompressedLengths[p][s]` describe multiple LZ4 chunks/segments `s` per platform `p`. Segment `0` begins with the `ShaderSubProgramBlob` entry directory table; entries may reference segment `0` or any higher segment `s`.

---

## 3. Sub-Program Blob (`ShaderSubProgramBlob`), Keywords, and GPU Program Types

### `ShaderSubProgramBlob` Directory Header

Located at byte `0` of decompressed segment `0` for platform `p`:

- `uint32 entryCount`
- **5.3 – 2019.2**: `entryCount` entries of `{ uint32 offset, uint32 length }` (8 bytes each; `offset` is relative to segment `0`).
- **2019.3+**: `entryCount` entries of `{ uint32 offset, uint32 length, uint32 segment }` (12 bytes each; `offset` is relative to decompressed segment `segment`).

### `ShaderSubProgram` Binary Entry Layout

*(Verified empirically on `5.3.1f1`, `5.4.6f3`, `5.5.6f1`, `5.6.7f1`, `2018.4.36f1`, `2019.4.41f2`, `2020.3.49f1`, `2022.3.62f3`, `6000.3.29f1`)*

Each sub-program entry (`SerializedPlayerSubProgram.m_BlobIndex` in `2021.2+`, `SerializedSubProgram.m_BlobIndex` in `5.5–2021.1`) has the following layout:

1. `int32 m_Version` — observed magic values:
   - `201509030` (`5.3.1f1`)
   - `201510240` (`5.4.6f3`)
   - `201608170` (`5.5.6f1`)
   - `201609010` (`5.6.7f1`)
   - `201802150` (`2018.4.36f1`)
   - `201806140` (`2019.4.41f2`, `2020.3.49f1`)
   - `202012090` (`2022.3.62f3`, `6000.3.29f1`)
2. `int32 m_ProgramType` (`ShaderGpuProgramType53` for `< 5.5`; `ShaderGpuProgramType55` / `ShaderGpuProgramType` for `>= 5.5`).
3. Instruction statistics:
   - `uint32 m_StatsALU`, `uint32 m_StatsTEX`, `uint32 m_StatsFlow` (always present)
   - `uint32 m_StatsTempRegister` (present when `m_Version >= 201608170`, i.e., `5.5+`)
4. Global keywords: `string[]` (each 4-byte aligned). Empty in `2021.2+` player builds where keywords are stored via indices on `SerializedPlayerSubProgram`.
5. Local keywords: `string[]` (present when `201806140 <= m_Version < 202012090`, i.e., `2019.1–2021.1`).
6. `m_ProgramCode`: `uint32 codeLength` + `byte[codeLength]`, followed by 4-byte alignment.
7. Trailing reflection / source map / bind channels (varies by `m_Version`; in `2021.2+` / `202012090`, reflection parameter tables are moved out into separate parameter-blob entries inside `ShaderSubProgramBlob`, indexed by `m_ParameterBlobIndices` and starting with `int32 202012090` / `0x0C0A75BA`).

### Multi-Stage Program Packing Quirk

Empirically verified across `5.5.6f1`, `5.6.7f1`, `2019.4.41f2`, `2022.3.62f3`, and `6000.3.29f1`:
- **D3D11 / Metal**: `ProgVertex` and `ProgFragment` each point to blob entries with non-empty single-stage `m_ProgramCode`.
- **OpenGL / GLES / GLCore & Vulkan (`SPIRV`)**: `ProgVertex`'s blob entry holds a **combined** multi-stage `m_ProgramCode` (containing both Vertex and Fragment programs), while `ProgFragment`'s corresponding blob entry has `codeLength == 0`! A parser must pair `ProgVertex` and `ProgFragment` or propagate the combined payload to both stages.

### Keyword Encoding Evolution

- **5.3 – 5.4**: Inline keyword `string[]` inside each `ShaderSubProgram` entry in `m_SubProgramBlob`.
- **5.5 – 2018.4**: Pass-level `m_NameIndices` maps keyword names to integer IDs; each `SerializedSubProgram` stores `uint16[] m_KeywordIndices`, and each blob `ShaderSubProgram` also stores its resolved `string[]` keywords.
- **2019.1 – 2021.1**: Splits global and local keywords (`m_LocalKeywordIndices` on `SerializedSubProgram`, plus separate global/local `string[]` lists in `ShaderSubProgram`).
- **2021.2+**: Unifies keyword names at the `SerializedShader` level (`m_KeywordNames: string[]`, `m_KeywordFlags: uint8[]`). `SerializedPlayerSubProgram` references them with `uint16[] m_KeywordIndices`, and `SerializedProgram` stores `uint16[] m_SerializedKeywordStateMask`. Blob `ShaderSubProgram` keyword arrays are empty (`0`).

### `ShaderGpuProgramType` Table

*(Refs: `../AssetRipper-master/Source/AssetRipper.SourceGenerated.Extensions/Enums/Shader/GpuProgramType/ShaderGpuProgramType53.cs`, `ShaderGpuProgramType55.cs`, `ShaderGpuProgramType.cs`)*

| ID | Unity 5.3 – 5.4 (`ShaderGpuProgramType53`) | Unity 5.5+ (`ShaderGpuProgramType55` / `ShaderGpuProgramType`) |
|---:|---|---|
| 0 | `Unknown` | `Unknown` |
| 1 | `GLLegacy` | `GLLegacy` |
| 2 | `GLES31AEP` | `GLES31AEP` |
| 3 | `GLES31` | `GLES31` |
| 4 | `GLES3` | `GLES3` |
| 5 | `GLES` | `GLES` |
| 6 | `GLCore32` | `GLCore32` |
| 7 | `GLCore41` | `GLCore41` |
| 8 | `GLCore43` | `GLCore43` |
| 9 | `DX9VertexSM20` | `DX9VertexSM20` |
| 10 | `DX9VertexSM30` | `DX9VertexSM30` |
| 11 | `DX9PixelSM20` | `DX9PixelSM20` |
| 12 | `DX9PixelSM30` | `DX9PixelSM30` |
| 13 | `DX10Level9Vertex` | `DX10Level9Vertex` |
| 14 | `DX10Level9Pixel` | `DX10Level9Pixel` |
| 15 | `DX11VertexSM40` | `DX11VertexSM40` |
| 16 | `DX11VertexSM50` | `DX11VertexSM50` |
| 17 | `DX11PixelSM40` | `DX11PixelSM40` |
| 18 | `DX11PixelSM50` | `DX11PixelSM50` |
| 19 | `DX11GeometrySM40` | `DX11GeometrySM40` |
| 20 | `DX11GeometrySM50` | `DX11GeometrySM50` |
| 21 | `DX11HullSM50` | `DX11HullSM50` |
| 22 | `DX11DomainSM50` | `DX11DomainSM50` |
| 23 | `MetalVS` | `MetalVS` |
| 24 | `MetalFS` | `MetalFS` |
| 25 | **`ConsoleVS`** *(critical shift!)* | **`SPIRV`** |
| 26 | `ConsoleFS` | `Console` / `ConsoleVS` |
| 27 | `ConsoleHS` | `ConsoleFS` |
| 28 | `ConsoleDS` | `ConsoleHS` |
| 29 | `ConsoleGS` | `ConsoleDS` |
| 30 | *(unused)* | `ConsoleGS` |
| 31 | *(unused)* | `RayTracing` |
| 32 | *(unused)* | `PS5NGGC` |
| 33 | *(unused)* | `WebGPU` *(observed in Unity `6000.3` / `6000.5` `unity default resources` paired with `GPUPlatform.WebGPU = 26`)* |
| 34 | *(unused)* | *Observed in Unity `6000.6+` / `7000.0` Windows; unknown name* |

### Related Shader Enums

*(Refs: `../AssetRipper-master/Source/AssetRipper.SourceGenerated.Extensions/Enums/Shader/`)*
- `ShaderType.cs`: `0=None`, `1=Vertex ("vp")`, `2=Fragment ("fp")`, `3=Geometry ("gp")`, `4=Hull ("hp")`, `5=Domain ("dp")`, `6=RayTracing ("rtp", 2019.3+)`. `SerializedPass.m_ProgramMask` uses `1 << (int)ShaderType`.
- `SerializedShader/` enums: `BlendMode`, `BlendOp`, `ColorWriteMask`, `CullMode`, `FogMode`, `SerializedPassType`, `SerializedPropertyFlag`, `SerializedPropertyType`, `StencilComp`, `StencilOp`, `StencilType`, `ZClip`, `ZTest`, `ZWrite`.

---

## 4. Backend Payload Wrappers / Headers inside `m_ProgramCode`

### 4.1 DXBC (D3D11 / DX10Level9)

*(Empirically verified on `2018.4.36f1`, `2019.4.41f2`, `2020.3.49f1`, `2022.3.62f3`, and `6000.3.29f1` Windows builds)*

Unity prefixes the raw Microsoft `DXBC` container (`44 58 42 43` FourCC) with a versioned header:
- **Header v1** (`code[0] == 0x01`, observed in `2018.4.36f1`, `spVer = 201802150`): **6-byte prefix** before `'DXBC'`.
  - Observed VS bytes `0..5`: `01 00 04 00 00 00`; PS bytes `0..5`: `01 01 00 01 00 00`.
  - `DXBC` container begins at offset `6`.
- **Header v2** (`code[0] == 0x02`, observed in `2019.4.41f2`, `2020.3.49f1`, `2022.3.62f3`, `6000.3.29f1`): **38-byte prefix** before `'DXBC'`.
  - First 6 bytes follow the same pattern with `0x02` (`02 00 04 00 00 00` for VS, `02 01 00 01 00 00` for PS), followed by 32 zero/metadata bytes.
  - `DXBC` container begins at offset `38`.
- **Extraction rule**: Inspect `code[0]`: skip `6` bytes for v1 or `38` bytes for v2, and assert the FourCC `'DXBC'` (`0x43425844` LE) at that offset.

### 4.2 SPIR-V / Vulkan (`GPUPlatform.Vulkan = 18`, `ShaderGpuProgramType.SPIRV = 25`)

*(Empirically verified on `5.6.7f1` Android, `2019.4.41f2` Linux, `2022.3.62f3` Linux, and `6000.3.29f1` Linux; SMOL-V license ref: `../AssetRipper-master/Source/Licenses/Smolv.md`)*

Unity does **not** store raw SPIR-V (`0x07230203`) in `m_ProgramCode`. Instead, `m_ProgramCode` is a **multi-stage snippet container** whose stage payloads are compressed with **SMOL-V**:

- **Container header** (at start of `m_ProgramCode`):
  - Bytes `0..3`: `uint32` version/flags word (`0x00000000` in `5.6.7f1` and `2019.4.41f2`; `0x02000060` in `2022.3.62f3` and `6000.3.29f1`).
  - Bytes `4..11`: Vertex snippet `{ int32 offset, int32 length }` (verified: `offset + length` equals Fragment `offset` when Fragment is present).
  - Bytes `12..19`: Fragment snippet `{ int32 offset, int32 length }` (`offset + length == code.Length`).
  - Bytes `20..43` (and up to `51` in `2019.4`, `175` in `2022.3+`): Geometry, Hull, Domain (and RayTracing/additional stage slots) `{ offset, length }` pairs (`0, 0` when absent).
  - Observed offset of the first snippet: `44` (`5.6.7f1`), `52` (`2019.4.41f2`), `176` (`2022.3.62f3`, `6000.3.29f1`).
- **Per-stage SMOL-V payload** (at `code[offset .. offset + length]`):
  - Starts with a **24-byte SMOL-V header**:
    - `0..3`: Magic `0x534D4F4C` (ASCII `"LOMS"` in little-endian bytes: `4C 4F 4D 53`)
    - `4..7`: SPIR-V / SMOL-V version word (e.g., `0x00010000`, `0x01010000`)
    - `8..11`: Generator ID
    - `12..15`: SPIR-V ID bound
    - `16..19`: Schema (`0`)
    - `20..23`: Decoded SPIR-V size in bytes
  - Bytes `24..end`: SMOL-V encoded instruction stream. Must be decoded to standard SPIR-V (`0x07230203`) before passing to `spirv-cross.exe`.

### 4.3 GLSL / GLES / GLCore

*(Empirically verified on `5.3.1f1`, `5.4.6f3`, `5.5.6f1`, `5.6.7f1` Android and `2019.4.41f2`, `2022.3.62f3`, `6000.3.29f1` Linux; refs: `../HLSLcc-master/src/toGLSL.cpp`, `../HLSLcc-master/src/toGLSLDeclaration.cpp`)*

- **No binary wrapper**: `m_ProgramCode` is directly UTF-8/ASCII GLSL source text.
- **Stage layout**: Vertex and Fragment shaders are combined in a single text block guarded by `#ifdef VERTEX ... #endif` and `#ifdef FRAGMENT ... #endif`.
- **`#version` placement quirk** (important for `glslangValidator.exe`):
  - **GLES 2.0 (`#version 100`)**: `#version 100` appears **before** `#ifdef VERTEX`.
  - **GLES 3.0+ (`#version 300 es`) & GLCore (`#version 150`, etc.)**: `#version ...` appears **inside** each `#ifdef VERTEX` / `#ifdef FRAGMENT` block.
  - When splitting stages for `glslangValidator.exe`, the `#version` directive must be emitted on the first line (before any `#define VERTEX` / `#define FRAGMENT`) or extracted per `#ifdef` block.
- **HLSLcc conventions** (ref: `../HLSLcc-master/src/toGLSL.cpp`, `toGLSLDeclaration.cpp`):
  - Stage I/O prefixes: `in_`, `vs_`, `hs_`, `ds_`, `gs_`
  - Uniform naming: `hlslcc_mtx4x4...` matrix arrays, `UNITY_UNIFORM`, `#if HLSLCC_ENABLE_UNIFORM_BUFFERS`, `$Globals` cbuffer naming.

### 4.4 Metal (`MetalVS = 23`, `MetalFS = 24`)

*(Refs: `../HLSLcc-master/src/toMetal.cpp`, `../HLSLcc-master/src/toMetalDeclaration.cpp`, `ShaderGpuProgramType.cs`)*

- When stored as MSL source text generated by HLSLcc, code starts with `#include <metal_stdlib>`, `#include <metal_texture>`, `using namespace metal;`, and defines entry point `xlatMtlMain` (`vertex Mtl_VertexOut xlatMtlMain(...)` / `fragment Mtl_FragmentOut xlatMtlMain(...)`).
- Unity also supports precompiled Metal bytecode (`MTLB` magic) and prepends a Unity wrapper header in `m_ProgramCode` (exact binary wrapper offset is listed in Section 5 as unverified without an Apple/Metal build in `testdata`).

### 4.5 Console & Other Unsupported Formats

`PS4`, `PS5`, `PS5NGGC`, `XboxOne`, `XboxOne_D3D12`, `GameCore*`, `Switch`, `Switch2`, `Vita`, `N3DS`, `WiiU`, `PS3`, `Xbox360`, `Flash`, `PSM`, `WebGPU`, `RayTracing`, and legacy `DX9` are marked unsupported for decompilation; their raw `m_ProgramCode` blobs remain exportable for external inspection.

---

## 5. Could Not Determine / Needs Verification

Per project rules, unknown layouts are explicitly listed rather than guessed:

1. **Unity `< 5.3` `Shader` layout**: No pre-5.3 build exists in `testdata/template`; exact fields prior to `5.3.1f1` are unverified.
2. **Exact minor-version cutoffs for intermediate versions**:
   - `5.6.7f1` parsed 6/27 shaders cleanly (`Hidden/Internal-StencilWrite` etc.) while 21/27 shaders with non-empty `SerializedSubProgram`s diverged at a field inside `SerializedSubProgram` or `SerializedProgramParameters`.
   - Exact minor versions (`2017.1–2017.4`, `2019.1–2019.3`, `2020.1–2020.2`, `2021.1–2021.3`) not present in `testdata/template` should be handled via `AssetsTools.NET` TypeTree / `classdata.tpk` lookup when available, rather than guessing minor-version `if` branches.
3. **DXBC wrapper header bytes `1..5` (v1) and `1..37` (v2)**: The prefix lengths (`6` and `38`) and version byte `code[0]` (`0x01` vs `0x02`) are verified, but the exact per-byte meaning of the remaining prefix bytes (likely shader stage / input-signature / UAV metadata) was not decoded.
4. **Vulkan `2022.3+` container header bytes `20..175`**: Bytes `0..3` (version/flags) and `4..19` (VS and FS `{offset, length}`) are verified; the exact layout of the remaining 156 bytes (additional stage/reflection slots) in `2022.3+` is unverified.
5. **Metal `m_ProgramCode` wrapper header**: No macOS/iOS build exists in `testdata/template` and `ShaderMetalExporter` is not in free `AssetRipper-master`; the exact prefix byte count before MSL text or `MTLB` binary bytecode must be verified against a real Metal build before implementing `MetalConverter`.
6. **Legacy `DX9` (`DX9VertexSM20/30`, `DX9PixelSM20/30`) `m_ProgramCode` wrapper**: Not present in `testdata/template`; exact header bytes before D3D9 bytecode are unverified.
7. **Unity `2021.2+` separate parameter-blob entry layout (`ParameterBlob`)**:
   - Empirically verified on `Hidden/InternalErrorShader` in `6000.3.29f1` (`6000329f1/linux/64/baldi_Data/Resources/unity default resources`), Platform `4` (`D3D11`), `dir[0]` (`off=268, len=240`):
     `BA 75 0A 0C 03 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 0C 00 00 00 55 6E 69 74 79 50 65 72 44 72 61 77 B0 00 00 00 01 00 00 00 13 00 00 00 75 6E 69 74 79 5F 4F 62 6A 65 63 74` (`... "UnityPerDraw" ... "unity_Object..."`), and Platform `26` (`WebGPU`), `dir[0]` (`"VGlobals2133574247"`, `dir[1]` `"UnityStereoEyeIndex"`).
   - **Verified header prefix**:
     - `0..3`: `int32 202012090` (`BA 75 0A 0C` LE)
     - `4..7`: `uint32` count of constant buffer reflection blocks (`3` / `4` / `2` observed; e.g., `$Globals`, `UnityPerDraw`, etc.)
     - `8..23`: 4 × `uint32` zero/section counts (when no vector/matrix/texture/buffer top-level lists precede constant buffers)
     - `24..end`: Constant buffer reflection table beginning with 4-byte length-prefixed name (`0x0C` + `"UnityPerDraw"`, aligned; `"$Globals"` starts with `24 47 6C 6F` = `0x6F6C4724` / `"VGlobals..."`), `uint32` buffer byte size (`0xB0`), `uint32` member count (`1`), and per-member records (`0x13` + `"unity_ObjectToWorld"`...).
   - **Parser rule**: Previously, unmapped `m_GpuProgramType = 33` (`WebGPU`) subprogram indices collided with `dir[2]`/`dir[0]` on `D3D11`/`Gles3x`/`Metal`/`GlCore`/`Vulkan`, causing `ShaderSubProgram` parsing to read offset 28 (`"Unit"` = `1953066581`, `"$Glo"` = `1869367076`) as `m_GlobalKeywords[0].Length`. Entries referenced by `m_ParameterBlobIndices` or matching the `ParameterBlob` signature must be skipped as reflection metadata and never parsed as `ShaderSubProgram` variants. Full member-record decoding inside `ParameterBlob` is not required for Stage 2.
8. **Unity `6000.x` / `7000.0` specifics**:
   - Exact field names for the 24 trailing bytes after `m_ShaderIsBaked` in `6000.3.29f1` / `6000.5.11f1`.
   - Exact 8-byte layout shift inside `SerializedProgram` in `6000.6.12f1`, `6000.7.0f1`, and `7000.0.0a23`.
   - Meaning and payload wrapper of `m_GpuProgramType = 34 (0x22)` observed in `6000.6+` and `7000.0` Windows builds.
