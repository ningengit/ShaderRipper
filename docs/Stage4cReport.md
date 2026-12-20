# Stage 4c Report — Patched `dxbc-spirv` -> SPIRV-Cross -> HLSL, Fidelity Checks, Culture Fix, and Stage 4b Carryover

**Date:** 2026-12-20  
**Scope:** Measure the patched `doitsujin/dxbc-spirv` (`--logical` GLSL450) -> `spirv-val` -> `spirv-cross --hlsl --shader-model 50` -> `fxc` route at scale (60 DXBC programs across *Baldi's Basics Plus* and Unity `2022.3.62f3/UWP`), verify signature/slot fidelity, fix the `de-DE` decimal-comma culture bug, and close Stage 4b carryover items 3 & 4. No UI wiring was changed.

---

## 1. Patch Summary (`../dxbc-spirv-main` -> `tools/dxbc_compiler.exe`)

- **License & Attribution:** MIT (`Copyright (c) 2025 Philip Rebohle`). Full license text and local modification notice recorded in [`THIRD_PARTY_NOTICES.txt`](../THIRD_PARTY_NOTICES.txt).
- **Minimal changes applied (using `spv::*` enum constants from Vulkan SDK `1.4.363.1` `spirv.hpp`, zero hardcoded magic numbers):**
  1. `spirv/spirv_builder.h` & `spirv/spirv_builder.cpp`:
     - Added `SpirvBuilder::Options::logicalAddressing` and `usesPhysicalPointers()`.
     - Scans IR instructions for `ir::OpCode::ePointer`, `eMemoryLoad`, `eMemoryStore`, and `eMemoryAtomic`.
     - When `logicalAddressing` is requested and **no** physical pointers are used, emits `OpCapability Shader` and `OpMemoryModel Logical GLSL450` (omitting `CapabilityPhysicalStorageBufferAddresses`, `CapabilityVulkanMemoryModel`, and their `OpExtension` lines).
     - Filters VulkanMemoryModel-only operands when in Logical GLSL450 mode: `MemoryAccessNonPrivatePointerMask`, `MakePointerAvailableMask`, `MakePointerVisibleMask`, `ImageOperandsNonPrivateTexelMask`, `ImageOperandsVolatileTexelMask`, `ImageOperandsMakeTexelAvailableMask`, `ImageOperandsMakeTexelVisibleMask`, `MemorySemanticsMakeAvailableMask`, `MemorySemanticsMakeVisibleMask`, and `MemorySemanticsOutputMemoryMask`.
     - Maps `spv::ScopeQueueFamily` to `spv::ScopeDevice`.
  2. `tools/dxbc_compiler.cpp`:
     - Added `--logical` CLI flag.
     - Refuses modules requiring physical pointers with exit code `1` and stderr `UNSUPPORTED_PHYSICAL_POINTERS`.
     - Added `D3dRegisterResourceMapping` so `spirv-cross --hlsl --shader-model 50` emits exact D3D register slots (`set=0` CBV -> `register(b#)`, `set=1` SRV -> `register(t#)`, `set=2` Sampler -> `register(s#)`, `set=3` UAV -> `register(u#)`, `set=4` UavCounter, `set=5` InputTarget; `binding=regIndex`).
     - Propagates `writeSpirvBinary` failures to process exit code.
- **Deployment:** Copied `dxbc_compiler.exe` (`1,483,776` B) to `ShaderRipper/tools/dxbc_compiler.exe` and added `CopyToOutputDirectory="PreserveNewest"` in `ShaderRipper.Core/ShaderRipper.Core.csproj`.
- **10-Sample Track-2 Smoke Test Gate:**
  - `dxbc_compiler --logical`: **10/10**
  - `spirv-val`: **10/10**
  - `spirv-cross --hlsl --shader-model 50`: **10/10**
  - `fxc` (matching `vs_4_0`/`ps_4_0`/`vs_5_0`/`ps_5_0`): **10/10**

---

## 2. 60-Program Scale Measurement (Baldi `2020.3.49f1` + `2022.3.62f3/UWP`)

Selection: **60 DXBC programs** (**45** *Baldi's Basics Plus* + **15** `2022.3.62f3/UWP`), spread across code-size bands, Vertex/Pixel stages, SM40/SM50 profiles, and `BuiltInRP` / `ShaderGraph` / `SrpHandwritten` / `Unknown` origins. Every `fxc` recompile used the **original** DXBC profile (`vs_4_0`, `ps_4_0`, `vs_5_0`, `ps_5_0`).

| Pipeline Stage | Pass Count | Rate | Notes |
| --- | ---: | ---: | --- |
| `dxbc_compiler --logical` | **60 / 60** | **100.0%** | `unsupported_physical_pointers`: **0** |
| `spirv-val` | **60 / 60** | **100.0%** | Zero validation errors |
| `spirv-cross --hlsl --shader-model 50` | **60 / 60** | **100.0%** | HLSL size: min `382` B, median `5,160` B, avg `6,743` B, max `30,951` B |
| `fxc` raw HLSL (matching profile) | **58 / 60** | **96.7%** | 2 failures: `X3536`, `X4532` (see below) |
| `fxc` after `HlslSemanticRestorer` | **56 / 60** | **93.3%** | +2 `X4503` regressions on packed `TEXCOORD` outputs (see §3a) |

### Breakdown by Build, Profile, and Origin

| Group | `n` | `dxbc_compiler` | `spirv-val` | `spirv-cross` | `fxc` (restored) |
| --- | ---: | ---: | ---: | ---: | ---: |
| Baldi (`2020.3.49f1`) | 45 | 45 | 45 | 45 | 42 |
| `2022.3.62f3/UWP` | 15 | 15 | 15 | 15 | 14 |
| `ps_4_0` | 26 | 26 | 26 | 26 | 24 |
| `ps_5_0` | 3 | 3 | 3 | 3 | 3 |
| `vs_4_0` | 29 | 29 | 29 | 29 | 27 |
| `vs_5_0` | 2 | 2 | 2 | 2 | 2 |
| `BuiltInRP` | 20 | 20 | 20 | 20 | 18 |
| `ShaderGraph` | 11 | 11 | 11 | 11 | 11 |
| `SrpHandwritten` | 11 | 11 | 11 | 11 | 11 |
| `Unknown` | 18 | 18 | 18 | 18 | 16 |

### Error Classes (4 / 60 failed after semantic restoration)

1. **`X3536` (1x, raw & restored):** `TextMeshPro/Distance Field (Surface)` (`ps_4_0`, 5,844 B) — `Duplicated input semantics can't change type, size, or layout`.
2. **`X4532` (1x, raw & restored):** `Hidden/GraphView/GraphViewUIE` (`ps_4_0`, 4,304 B) — `cannot map expression to ps_4_0 instruction set` (SPIRV-Cross emitted SM 5.0 expression for a `ps_4_0` target).
3. **`X4503` (2x, semantic restorer regression only; passed raw `fxc`):**
   - `Hidden/Internal-GUIRoundedRectWithColorPerBorder` (`vs_4_0`, 1,132 B) — `output TEXCOORD2 used more than once`
   - `TextMeshPro/Bitmap Custom Atlas` (`vs_4_0`, 1,748 B) — `output TEXCOORD2 used more than once`
   - Cause: component-packed outputs share a single `Register` (e.g., `TEXCOORD0.xy` and `TEXCOORD1.zw` both in `r2`), so `BuildSignatureMap`'s `TryAdd(param.Register, param)` collapsed the second field onto the same semantic name.

---

## 3. Fidelity Checks (Items 3a, 3b, 3c)

### 3a. Signatures & Resource Slots (`DxbcReflectionComparer`)

Original `RDEF` was stripped by Unity in **58 / 58** parsed original DXBC binaries (100%). Therefore, `DxbcReflectionComparer` was extended to also compare `SHEX` declaration tokens (`cb#`, `t#`, `s#`, `u#`) directly and to measure semantic-name matching separately from FXC register re-packing.

| Metric | BEFORE `HlslSemanticRestorer` (`n=58`) | AFTER `HlslSemanticRestorer` (`n=56`) | Notes |
| --- | ---: | ---: | --- |
| Strict `InputSig` (name+idx+reg+mask+sv) | 4 / 58 (6.9%) | 7 / 56 (12.5%) | Diffs are FXC re-packing, mask narrowing (`All` -> `Xyz`), or dead-stripped unused inputs |
| Strict `OutputSig` (name+idx+reg+mask+sv) | 30 / 58 (51.7%) | 30 / 56 (53.6%) | VS outputs move `SV_Position` from `r0` to last register |
| **Semantic-name `Input` (subset of orig `ISGN`)** | **5 / 58 (8.6%)** | **55 / 56 (98.2%)** | Only 1 miss: `Hidden/TextCore/Distance Field SSD` (`TEXCOORD3` vs packed `TEXCOORD1.zw`) |
| **Semantic-name `Output` (exact match w/ orig `OSGN`)** | **30 / 58 (51.7%)** | **55 / 56 (98.2%)** | Only 1 miss: `Hidden/Universal Render Pipeline/XR/XROcclusionMesh` (`SV_RenderTargetArrayIndex` split across `r0.g` + `TEXCOORD1`) |
| **`SHEX` Resource Slots (`cb#`/`t#`/`s#`/`u#`)** | **52 / 58 (89.7%)** | **50 / 56 (89.3%)** | **100% of real Unity slots match**; all 6 diffs are synthetic `SPIRV_Cross_VertexInfo` cbuffer (`cb1` or `cb4`) injected for `BaseVertex`/`BaseInstance` |
| `RDEF` Resource Slots | 2 / 58 (3.4%) | 2 / 56 (3.6%) | Expected: `orig.ResourceDefinition` is `null` in all 58 stripped Player DXBCs |

*(Follow-up fix for Stage 5: track component masks `xy`/`zw` in `HlslSemanticRestorer` instead of keying only by `Register`, and emit/rename synthetic `SPIRV_Cross_VertexInfo` handling so packed outputs like `GUIRoundedRectWithColorPerBorder`, `Bitmap Custom Atlas`, and `Distance Field SSD` restore cleanly.)*

### 3b. Resource Declarations Sample & Unity Name-Mapping Design (Not Yet Implemented)

Emitted resource declarations for **`TextMeshPro/Mobile/Distance Field Overlay`** (Fragment `ps_4_0`):

```hlsl
cbuffer cb0_buf : register(b0)
    uint4 cb0_m0 : packoffset(c0);
    ...
    uint4 cb0_m25 : packoffset(c25);
    float2 cb0_m26 : packoffset(c26);
    float2 cb0_m27 : packoffset(c26.z);
SamplerState s0 : register(s0);
Texture2D<float4> t0 : register(t0);
```

**How to restore Unity names in Stage 5 (design only — not implemented yet):**
- Note honestly: `ShaderParser.cs` (lines 1418–1466) currently **skips/discards** `m_VectorParams`, `m_MatrixParams`, `m_TextureParams`, `m_ConstantBuffers`, and `m_StructParams` during its size-self-check parse.
- In Stage 5, retain those parsed tables per `ShaderSubProgram` (resolving string names via `m_NameIndices` / `m_NameBuffer` from the shader's `m_ParsedForm.m_PropInfo` and `m_ConstantBufferBindings` / `m_TextureParams`):
  1. **Constant buffers:** match `register(b<slot>)` -> `m_ConstantBufferBindings[i]` (`m_Index` == slot, `m_NameIndex` -> cbuffer name such as `$Globals`, `UnityPerDraw`, `UnityPerMaterial`, `UnityPerCamera`).
  2. **Cbuffer members:** for each `cb<slot>_m<k> : packoffset(c<reg>[.<xyzw>])`, compute byte offset `byteOffset = reg * 16 + compOffset * 4` (`x=0, y=4, z=8, w=12`). Look up the matching entry in that cbuffer's `m_VectorParams`, `m_MatrixParams`, or `m_StructParams` by `m_Index` (byte offset). Note that `dxbc-spirv` emits unaccessed/generic slots as `uint4` with `asfloat(...)` casts; when replacing with named `float4`/`float4x4` declarations, preserve `packoffset` and add explicit type conversions where needed.
  3. **Textures & samplers:** match `register(t<slot>)` -> `m_TextureParams[i]` where `m_Index == slot` (recovering `_MainTex`, `_FaceTex`, etc.) and `register(s<slot>)` -> `m_SamplerIndex` (recovering `sampler_MainTex`, etc.).
  4. **SRP Batcher safety:** preserve original cbuffer names and byte offsets verbatim (`UnityPerMaterial`, `UnityPerDraw`); never rename or merge them.

### 3c. First 80 Lines of One Full Emitted Shader

**`TextMeshPro/Mobile/Distance Field Overlay`** (Fragment `ps_4_0`, 90 lines total, `InSemReplaced=4`, `OutSemReplaced=0`, `fxc` OK):

```hlsl
cbuffer cb0_buf : register(b0)
{
    uint4 cb0_m0 : packoffset(c0);
    uint4 cb0_m1 : packoffset(c1);
    uint4 cb0_m2 : packoffset(c2);
    uint4 cb0_m3 : packoffset(c3);
    uint4 cb0_m4 : packoffset(c4);
    uint4 cb0_m5 : packoffset(c5);
    uint4 cb0_m6 : packoffset(c6);
    uint4 cb0_m7 : packoffset(c7);
    uint4 cb0_m8 : packoffset(c8);
    uint4 cb0_m9 : packoffset(c9);
    uint4 cb0_m10 : packoffset(c10);
    uint4 cb0_m11 : packoffset(c11);
    uint4 cb0_m12 : packoffset(c12);
    uint4 cb0_m13 : packoffset(c13);
    uint4 cb0_m14 : packoffset(c14);
    uint4 cb0_m15 : packoffset(c15);
    uint4 cb0_m16 : packoffset(c16);
    uint4 cb0_m17 : packoffset(c17);
    uint4 cb0_m18 : packoffset(c18);
    uint4 cb0_m19 : packoffset(c19);
    uint4 cb0_m20 : packoffset(c20);
    uint4 cb0_m21 : packoffset(c21);
    uint4 cb0_m22 : packoffset(c22);
    uint4 cb0_m23 : packoffset(c23);
    uint4 cb0_m24 : packoffset(c24);
    uint4 cb0_m25 : packoffset(c25);
    float2 cb0_m26 : packoffset(c26);
    float2 cb0_m27 : packoffset(c26.z);
};

SamplerState s0 : register(s0);
Texture2D<float4> t0 : register(t0);

static float4 COLOR;
static float2 TEXCOORD;
static float4 TEXCOORD1;
static float4 TEXCOORD2;
static float4 SV_Target;

struct SPIRV_Cross_Input
{
    float4 COLOR : COLOR0;
    float2 TEXCOORD : TEXCOORD0;
    float4 TEXCOORD1 : TEXCOORD1;
    float4 TEXCOORD2 : TEXCOORD2;
};

struct SPIRV_Cross_Output
{
    float4 SV_Target : SV_Target0;
};

void frag_main()
{
    precise float _46 = cb0_m27.x - cb0_m26.x;
    precise float _47 = cb0_m27.y - cb0_m26.y;
    precise float _56 = _46 - abs(TEXCOORD2.x);
    precise float _57 = _47 - abs(TEXCOORD2.y);
    precise float _62 = _56 * TEXCOORD2.z;
    precise float _63 = _57 * TEXCOORD2.w;
    precise float _66 = clamp(_63, 0.0f, 1.0f) * clamp(_62, 0.0f, 1.0f);
    precise float _84 = clamp(mad(t0.Sample(s0, float2(TEXCOORD.x, TEXCOORD.y)).w, TEXCOORD1.x, -TEXCOORD1.w), 0.0f, 1.0f);
    precise float _93 = _84 * COLOR.x;
    precise float _94 = _84 * COLOR.y;
    precise float _95 = _84 * COLOR.z;
    precise float _96 = _84 * COLOR.w;
    precise float _97 = _66 * _93;
    precise float _98 = _66 * _94;
    precise float _99 = _66 * _95;
    precise float _100 = _66 * _96;
    SV_Target.x = _97;
    SV_Target.y = _98;
    SV_Target.z = _99;
    SV_Target.w = _100;
}

SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
{
```

---

## 4. Scenario A Decision Table (Windows / DXBC-Only Shaders)

| Option | Conversion Rate (stripped DXBC) | `fxc` Recompile Rate | Signature / Slot Fidelity | Output Quality | Effort / Risk |
| --- | ---: | ---: | --- | --- | --- |
| **(i) DXDecompiler disassembly-only fallback** | 100% (parses `ISGN`/`OSGN`/`SHEX`) | N/A (not HLSL) | Exact raw DXBC asm | Read-only asm stub (cannot re-import into Unity) | Already built; zero risk |
| **(ii) DXDecompiler HLSL with patched `RDEF`** | **not attempted** (unmodified: 0/174 `NullReferenceException`) | **not attempted** | Unknown | Unknown (upstream README marks HLSL decompiler "very early development") | Medium–High: must synthesize `RDEF` AND fix any downstream decompiler bugs |
| **(iii) `dxbc-spirv` (`--logical`) + `spirv-cross` + `HlslSemanticRestorer`** | **60 / 60 (100.0%)** | **58 / 60 raw (96.7%)**; **56 / 60 restored (93.3%)** | **55 / 56 (98.2%)** SemName In/Out; **100%** real `SHEX` slots | Clean, typed, recompilable HLSL; `packoffset` & D3D `register(b#/t#/s#)` preserved | **Low** — already patched, built, and verified end-to-end |

### Recommendation
- **Primary DXBC route:** **Option (iii)** (`dxbc_compiler.exe --logical` -> `spirv-cross --hlsl --shader-model 50` -> `HlslSemanticRestorer`, with component-mask-aware packing fix planned for Stage 5).
- **Fallback route:** **Option (i)** (`DXDecompiler` disassembly-only stub) for any shader hitting `UNSUPPORTED_PHYSICAL_POINTERS` or failing `dxbc_compiler`/`spirv-cross`/`fxc`.
- **Decision on Option (ii):** Synthesizing a fake `RDEF` for `DXDecompiler` is **not recommended** given Option (iii)'s 100% conversion / 96.7% `fxc` pass rate on real stripped Unity Player builds.

---

## 5. Culture Bug Fix (Item 5)

- **Root cause:** On `de-DE` systems, `DXDecompiler`'s `BytecodeContainer.ToString()` formatted float literals using `CultureInfo.CurrentCulture` (`l(0,5, 0, 0,5, 0,5)`).
- **Fixes applied:**
  - Set `CultureInfo.DefaultThreadCurrentCulture`, `DefaultThreadCurrentUICulture`, `CurrentCulture`, and `CurrentUICulture` to `CultureInfo.InvariantCulture` in `ShaderRipper.App/Program.cs` and `ShaderRipper.Cli/Program.cs`.
  - Added `[ModuleInitializer]` in `ShaderRipper.Tests/TestCultureInitializer.cs`.
  - Audited float/double formatting in `ShaderLabWriter.cs` (clean — all `InvariantCulture`), `ShaderParser.cs` (clean), and `Conversion/` (fixed `ExternalProcessRunner.cs:91` timeout message to use `CultureInfo.InvariantCulture`).
  - Added `DxbcSpikeConverter.RunWithInvariantCulture<T>(...)` scope around `BytecodeContainer.Parse` / `.ToString()` and `HLSLDecompiler.Decompile`.
- **Tests:** Added `ShaderRipper.Tests/CultureInvariantTests.cs` running both `ShaderLabWriter.Write(...)` and `DxbcSpikeConverter.Convert(...)` under explicit `new CultureInfo("de-DE")`, asserting dot decimals and zero comma-decimals.

---

## 6. Stage 4b Carryover Results (Item 6)

### 6a. GLSL `#version` Rewrite Re-Measure

Implemented `GlslSpikeConverter.RewriteVersionForGlslang`:
- `#version 130`–`329` (desktop) -> `#version 330`
- `#version 300 es` -> `#version 310 es`
- `#version 100` (GLES 2.0) -> left untouched (uses `attribute`/`varying`/`gl_FragColor`/`texture2D`, which require syntax translation beyond a version bump)

| Scenario | Before (Stage 4a) | After (Stage 4c) | Breakdown by Original `#version` |
| --- | ---: | ---: | --- |
| **B — `2022.3.62f3/android` GLES** | 0 / 140 (0.0%) | **4 / 40 (10.0%)** | `#version 300 es`: **4/4 (100.0%)**; `#version 100`: **0/36 (0.0%)** |
| **D — `2022.3.62f3/linux` GLCore** | 16 / 108 (14.8%) | **21 / 40 (52.5%)** | `#version 150`: **21/36 (58.3%)**; `#version 100`: **0/4 (0.0%)** |

Every shader that passed `glslangValidator` + `spirv-cross` also passed `fxc` (100%).

### 6b. Old-Unity SPIR-V Validation & `ViewIndex` Reclassification

| Build (`n=25`, all decoded) | `spirv-val` default | `--target-env vulkan1.0` | `--target-env vulkan1.1` | `spirv-cross` | `fxc` OK | `unsupported_sm6_multiview` |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `5.6.7f1/android` | 21 / 25 | 21 / 25 | 21 / 25 | 21 / 25 | 21 / 25 | 0 |
| `2019.4.41f2/linux` | 19 / 25 | 19 / 25 | 19 / 25 | 19 / 25 | 19 / 25 | 0 |
| `2022.3.62f3/linux` | 25 / 25 | 25 / 25 | 25 / 25 | 25 / 25 | 25 / 25 | 0 |

- **Target-env mismatch ruled out:** `vulkan1.0`, `vulkan1.1`, and default validation gave identical pass counts on all three builds.
- **`5.6.7f1/android` (4/25 errors):** `ID '34[%34]' has not been defined` (3x), `ID '12[%12]' has not been defined` (1x).
- **`2019.4.41f2/linux` (6/25 errors):** `Operand '14[%14]' / '13[%13]' cannot be a type` (6x). Both point to legacy Unity/HLSLcc SPIR-V or SMOL-V opcode-table edge cases to inspect in Stage 5.
- **`ViewIndex` (`SV_ViewID`) reclassification:** Added `SpirvSpikeConverter.IsSm6MultiViewError(...)` to classify SM 6.1+ stereo multiview failures separately from converter bugs (`unsupported_sm6_multiview`). Zero appeared in the first 25 variants of `2022.3.62f3/linux`; in Stage 4a's larger runs they accounted for `1/70` (Scenario C) and `10/108` (Scenario D).
