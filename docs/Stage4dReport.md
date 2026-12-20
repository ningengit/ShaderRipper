# Stage 4d Report â€” Self-Contained Repo, SMOL-V Fix, Semantic Restorer, Readability Spike, Parameter Tables, GLSL Sample, and External Refs

**Date:** 2026-12-20  
**Scope:** Items 0â€“8 executed strictly in order. No UI converter wiring, no `git commit` or `git push`. `DXDecompiler` remains strictly for disassembly fallback and test comparisons (`RDEF` work skipped). Primary DXBC route: patched `dxbc-spirv --logical` + `spirv-cross` + `HlslSemanticRestorer`.

---

## 1. Self-Contained Repository & Fresh-Clone Verification (Items 0â€“1)

- **Git guard (Item 0):** Confirmed `git rev-parse --show-toplevel` returns `<repo>`.
- **Vendored libraries:**
  - `third_party/DXDecompiler/` â€” `src/DXDecompiler/` only (394 `.cs` files, MIT, unmodified) + `LICENSE`, `README.md`, `PATCHES.md`.
  - `third_party/dxbc-spirv/` â€” patched sources (55 `.cpp` files, MIT) + vendored Khronos `SPIRV-Headers` (`spirv.hpp`, `GLSL.std.450.h` from Vulkan SDK `1.4.363.1`, MIT) + `LICENSE`, `README.md`, `PATCHES.md`.
  - `patches/dxbc-spirv-logical.patch` â€” 437-line diff against unmodified `../dxbc-spirv-main.zip`.
- **Static native build (`tools/build-native.ps1`):** Finds Visual Studio via `vswhere.exe`, builds with `/MT` static CRT using relative paths only, copies `dxbc_compiler.exe` (`1,729,024` B) to `tools/`. `dumpbin /dependents` confirms **only `KERNEL32.dll`**.
- **Missing-tool fallback (Item 1d):** `DxbcSpirvSpikeConverter` populates `RawDisassembly` and returns a clear fallback message without crashing when `dxbc_compiler.exe` or `spirv-cross.exe` is missing (unit test added).
- **Hygiene & docs:** Added `.gitignore` (ignoring `bin/`, `obj/`, `testdata.json`, `tools/classdata.tpk`, `build-native/`, archives/installers; keeping `tools/*.exe` and `tools/*.sha256`), unstaged 280 tracked build/log/config/tpk files with `git rm --cached`, added `tools/classdata.sha256` + `tools/fetch-tools.ps1` (because `TypeTreeDumps` data has no license file), added `testdata.example.json` (and made `TestDataConfig.Load()` return empty defaults if absent), added `global.json` (`11.0.101`, `latestFeature`), root `README.md`, `docs/Dependencies.md`, and updated `THIRD_PARTY_NOTICES.txt`.
- **Fresh-clone verification (Item 1i):** Copied all 629 files from `git ls-files -co --exclude-standard` into `%TEMP%\ShaderRipper-fresh-verify` (outside `<workspace>`):
  - `dotnet restore`: OK
  - `dotnet build`: **0 errors**
  - `dotnet test`: **76 passed, 9 skipped (all data-dependent), 0 failed**
  - `tools/build-native.ps1` + `dumpbin /dependents`: **OK (`KERNEL32.dll` only)**

---

## 2. SMOL-V Decoder Fix (Item 2)

**Root cause proven via `spirv-dis` + raw SMOL-V hex dump:**
- Unity `5.6.7f1` and `2019.4.41f2` emit **SMOL-V version 0** (`verWord = 0x00010000`) using the **pre-2016-08-31** unsigned delta encoding for `OpDecorate` and `OpDeltaFromResult` (for example, raw byte `0x09` encodes `OpDecorate %9 RelaxedPrecision`, not zigzag `-5` = `%4294967291`; raw `0x04` encodes `9 + 4 = %13`; `OpLoad %10 %12` encodes raw delta `1`, not zigzag `%14`).
- `SmolVDecoder.TryDecode` tried zigzag (`use20160831ZeroVersion: false`) first and did not validate decoded ID bounds `[1, bound)`, so those 4 (`5.6.7f1`) and 6 (`2019.4.41f2`) modules silently produced corrupted IDs instead of retrying pre-2016-08-31 v0.
- **Fix (`SmolVDecoder.cs`):** For `smolVersion == 0`, try `use20160831ZeroVersion: true` first (falling back to `false` on decode/bounds error), and validate `ResultId`, `OpDecorate` target ID, and `OpDeltaFromResult` relative IDs are within `[1, bound)`. Added unit regression test `TryDecode_LegacyVersion0_UsesUnsignedDecorateAndLoadDeltas`.

| Build (`n=25`) | SMOL-V Version | Before (`spirv-val`) | After (`spirv-val`) | `legacyFalse` Only | `legacyTrue` |
| --- | --- | ---: | ---: | ---: | ---: |
| `5.6.7f1/android` | v0 (25/25) | 21 / 25 | **25 / 25 (100%)** | 0 / 25 | 25 / 25 |
| `2019.4.41f2/linux` | v0 (25/25) | 19 / 25 | **25 / 25 (100%)** | 0 / 25 | 25 / 25 |
| `2020.3.49f1/linux` | v1 (25/25) | 25 / 25 | **25 / 25 (100%)** | 25 / 25 | 25 / 25 |
| `2022.3.62f3/linux` | v1 (25/25) | 25 / 25 | **25 / 25 (100%)** | 25 / 25 | 25 / 25 |
| `6000.3.29f1/linux` | v1 (25/25) | 25 / 25 | **25 / 25 (100%)** | 25 / 25 | 25 / 25 |

---

## 3. Component-Mask-Aware `HlslSemanticRestorer` & 60-Program Re-Measure (Item 3)

- **3a:** Updated `HlslSemanticRestorer` to store all signature entries per register sorted by lowest component-mask bit (`R < G < B < A`), matching packed fields first by normalized SPIRV-Cross debug name (`TEXCOORD_1` -> `TEXCOORD0`, `TEXCOORD6`), then by HLSL component count, then by unused mask order, while never emitting duplicate semantics.
- **3b:**
  - `Hidden/Internal-GUIRoundedRectWithColorPerBorder` (`X4503`) -> **FIXED**
  - `TextMeshPro/Bitmap Custom Atlas` (`X4503`) -> **FIXED**
  - `TextMeshPro/Distance Field (Surface)` (`X3536`, packed `r2`/`r3` inputs) -> **FIXED** (even beat raw `fxc`!)
  - `Hidden/TextCore/Distance Field SSD` (`SemIn` mismatch) -> **FIXED**
  - `Hidden/GraphView/GraphViewUIE` (`X4532`): `spirv-cross --shader-model 50` emits `ddx_coarse`/`ddy_coarse` (SM 5.0 intrinsics preserving exact coarse/fine derivative semantics). Recompiling with **`ps_5_0`** succeeds cleanly (**60 / 60**). Chosen approach: escalate `#pragma target 5.0` when `X4532` requires SM 5.0 derivatives rather than altering shader logic.

| Metric (60 DXBC programs: 45 Baldi + 15 UWP `2022.3.62f3`) | Before (Stage 4c) | After (Stage 4d) |
| --- | ---: | ---: |
| `dxbc_compiler --logical` / `spirv-val` / `spirv-cross` | 60 / 60 | **60 / 60 (100%)** |
| `fxc` raw (matching original profile) | 58 / 60 | 58 / 60 |
| `fxc` restored (matching original profile) | 56 / 60 (93.3%) | **59 / 60 (98.3%)** |
| `fxc` restored (w/ SM 5.0 retry on `X4532`) | â€” | **60 / 60 (100.0%)** |
| `SemNameIn` (subset of orig `ISGN`) | 55 / 56 (98.2%) | **59 / 59 (100.0%)** |
| `SemNameOut` (exact match w/ orig `OSGN`) | 55 / 56 (98.2%) | **58 / 59 (98.3%)** |
| `ShexSlots` (all diffs = synthetic `SPIRV_Cross_VertexInfo`) | 50 / 56 | 53 / 59 (**100%** real Unity slots) |

Remaining single output semantic diff: `Hidden/Universal Render Pipeline/XR/XROcclusionMesh` (`SV_RenderTargetArrayIndex` split by FXC across `r0.g` + `TEXCOORD:1@r0.r`).

---

## 4. Readability Spike on the Same 60 Programs (Item 4)

Measured `baseline`, `(a) strip_precise`, `(b1) spv_opt_O` (`spirv-opt -O`), `(b2) spv_opt_passes` (`--eliminate-dead-code-aggressive --convert-local-access-chains --simplify-instructions`), `(c) inline_temps` (provably-safe straight-line single-use temp inliner), and `combined_abc` (`a + b1 + c`).

| Variant | Avg Lines | Med Lines | Avg Temps (`_NN`) | Avg Max Depth | FXC OK | FXC Status Changes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `baseline` | 181.2 | 147 | 62.1 | 2.8 | 59 / 60 | â€” |
| `strip_precise` | 181.2 | 147 | 62.1 | 2.8 | 59 / 60 | **0** |
| `spv_opt_O` | 180.2 | 147 | 64.8 | 2.6 | 59 / 60 | **0** |
| `spv_opt_passes` | 181.2 | 147 | 62.1 | 2.8 | 59 / 60 | **0** |
| `inline_temps` | **143.2 (-21.0%)** | **110 (-25.2%)** | **24.1 (-61.2%)** | 7.5 | 59 / 60 | **0** |
| `combined_abc` | **138.9 (-23.3%)** | **110 (-25.2%)** | **23.5 (-62.2%)** | 7.7 | 59 / 60 | **0** |

> **Important caveats:** Stripping `precise` allows fused multiply-add (FMA) and may introduce tiny last-bit (ULP) differences. Only **compile status (`fxc`)** was verified; pixel/numerical equivalence against the original shaders was **not** executed on a GPU.

### Readability Before / After Samples (Function Bodies, up to 25 lines)

**Sample 1 â€” `Hidden/Internal-GUIRoundedRectWithColorPerBorder` (`vs_4_0`: 154L/40T/d3 -> 120L/6T/d7)**
- *Before:*
```hlsl
void vert_main()
{
    precise float _60 = POSITION.y * cb1_m1.x;
    precise float _61 = POSITION.y * cb1_m1.y;
    precise float _62 = POSITION.y * cb1_m1.z;
    precise float _63 = POSITION.y * cb1_m1.w;
    precise float _72 = mad(cb1_m0.x, POSITION.x, _60);
    precise float _74 = mad(cb1_m0.y, POSITION.x, _61);
    precise float _75 = mad(cb1_m0.z, POSITION.x, _62);
    precise float _76 = mad(cb1_m0.w, POSITION.x, _63);
    precise float _85 = mad(cb1_m2.x, POSITION.z, _72);
    precise float _86 = mad(cb1_m2.y, POSITION.z, _74);
    precise float _87 = mad(cb1_m2.z, POSITION.z, _75);
    precise float _88 = mad(cb1_m2.w, POSITION.z, _76);
    precise float _95 = _85 + cb1_m3.x;
    precise float _96 = _86 + cb1_m3.y;
    precise float _97 = _87 + cb1_m3.z;
    precise float _98 = _88 + cb1_m3.w;
```
- *After (`strip_precise` + `inline_temps`):*
```hlsl
void vert_main()
{
    float _95 = (mad(cb1_m2.x, POSITION.z, (mad(cb1_m0.x, POSITION.x, (POSITION.y * cb1_m1.x))))) + cb1_m3.x;
    float _96 = (mad(cb1_m2.y, POSITION.z, (mad(cb1_m0.y, POSITION.x, (POSITION.y * cb1_m1.y))))) + cb1_m3.y;
    float _97 = (mad(cb1_m2.z, POSITION.z, (mad(cb1_m0.z, POSITION.x, (POSITION.y * cb1_m1.z))))) + cb1_m3.z;
    float _98 = (mad(cb1_m2.w, POSITION.z, (mad(cb1_m0.w, POSITION.x, (POSITION.y * cb1_m1.w))))) + cb1_m3.w;
    gl_Position.x = (mad(cb2_m24.x, _98, (mad(cb2_m23.x, _97, (mad(cb2_m21.x, _95, (_96 * cb2_m22.x)))))));
    gl_Position.y = (mad(cb2_m24.y, _98, (mad(cb2_m23.y, _97, (mad(cb2_m21.y, _95, (_96 * cb2_m22.y)))))));
    gl_Position.z = (mad(cb2_m24.z, _98, (mad(cb2_m23.z, _97, (mad(cb2_m21.z, _95, (_96 * cb2_m22.z)))))));
    gl_Position.w = (mad(cb2_m24.w, _98, (mad(cb2_m23.w, _97, (mad(cb2_m21.w, _95, (_96 * cb2_m22.w)))))));
```

**Sample 2 â€” `Hidden/TextCore/Distance Field SSD` (`ps_4_0`: 81L/27T/d2 -> 64L/10T/d5)**
- *Before:*
```hlsl
void frag_main()
{
    float4 _56 = t0.Sample(s0, float2(TEXCOORD.x, TEXCOORD.y));
    float _57 = _56.w;
    precise float _63 = abs(ddy(_57)) + abs(ddx(_57));
    precise float _68 = 1.0f - cb0_m8.x;
    precise float _73 = cb0_m5.y * cb0_m6.x;
    precise float _74 = mad(_63, _68, _73);
    precise float _77 = cb0_m3.x * cb0_m6.x;
    precise float _79 = mad(-_77, 0.5f, 0.5f);
    precise float _80 = _74 + _79;
    precise float _81 = _79 - _74;
    precise float _82 = _80 - _81;
    precise float _83 = _57 - _81;
    precise float _84 = 1.0f / _82;
    precise float _85 = _84 * _83;
    precise float _86 = clamp(_85, 0.0f, 1.0f);
    precise float _88 = _86 * _86;
    precise float _89 = _88 * mad(_86, -2.0f, 3.0f);
```
- *After (`strip_precise` + `inline_temps`):*
```hlsl
void frag_main()
{
    float4 _56 = t0.Sample(s0, float2(TEXCOORD.x, TEXCOORD.y));
    float _57 = _56.w;
    float _63 = abs(ddy(_57)) + abs(ddx(_57));
    float _74 = mad(_63, (1.0f - cb0_m8.x), (cb0_m5.y * cb0_m6.x));
    float _79 = mad(-(cb0_m3.x * cb0_m6.x), 0.5f, 0.5f);
    float _81 = _79 - _74;
    float _86 = clamp(((1.0f / ((_74 + _79) - _81)) * (_57 - _81)), 0.0f, 1.0f);
    float _89 = (_86 * _86) * mad(_86, -2.0f, 3.0f);
    float4 _110 = t1.Sample(s1, float2(TEXCOORD1.x, TEXCOORD1.y));
    float _111 = _110.w;
    SV_Target.x = ((_89 * COLOR.x) * _111);
    SV_Target.y = ((_89 * COLOR.y) * _111);
    SV_Target.z = ((_89 * COLOR.z) * _111);
    SV_Target.w = ((_89 * COLOR.w) * _111);
}
```

**Sample 3 â€” `Hidden/GraphView/GraphViewUIE` (`ps_4_0`: 249L/117T/d4 -> 205L/73T/d7)**
- *Before:*
```hlsl
void frag_main()
{
    uint _130 = cvt_f32_u32(TEXCOORD3.x);
    precise float _151 = float(cb1_m[_130].z >= TEXCOORD.z) + float(TEXCOORD.z >= cb1_m[_130].x);
    precise float _152 = float(cb1_m[_130].w >= TEXCOORD.w) + float(TEXCOORD.w >= cb1_m[_130].y);
    precise float _167 = float(TEXCOORD4.x >= cb0_m15.x) + _151;
    precise float _168 = float(TEXCOORD4.y >= cb0_m15.y) + _152;
    precise float _177 = float(cb0_m16.x >= TEXCOORD4.x) + _167;
    precise float _178 = float(cb0_m16.y >= TEXCOORD4.y) + _168;
    bool _181 = dp3_f32(float3(_177, _178, 1.0f), float3(1.0f, 1.0f, -7.94999980926513671875f)) < 0.0f;
    if (_181) { discard; }
```
- *After (`strip_precise` + `inline_temps`):*
```hlsl
void frag_main()
{
    uint _130 = cvt_f32_u32(TEXCOORD3.x);
    bool _181 = dp3_f32(float3((float(cb0_m16.x >= TEXCOORD4.x) + (float(TEXCOORD4.x >= cb0_m15.x) + (float(cb1_m[_130].z >= TEXCOORD.z) + float(TEXCOORD.z >= cb1_m[_130].x)))), (float(cb0_m16.y >= TEXCOORD4.y) + (float(TEXCOORD4.y >= cb0_m15.y) + (float(cb1_m[_130].w >= TEXCOORD.w) + float(TEXCOORD.w >= cb1_m[_130].y)))), 1.0f), float3(1.0f, 1.0f, -7.94999980926513671875f)) < 0.0f;
    if (_181) { discard; }
```

---

## 5. Retained Unity Parameter Tables & Name-Match Coverage (Item 5)

- Extended `ShaderModels.cs` with `ShaderProgramParameters` (cbuffers, members, cbuffer bindings, textures, buffers, UAVs, samplers) attached to `ShaderProgramVariant.Parameters`.
- Parsed and retained in `ShaderParser.cs` for both `TypeTree`/`ClassDatabase` (fixed pre-2020.3.2 flattened `SerializedSubProgram` fields!) and `BinaryFallback`, plus verified `2021.2+` `ParameterBlob` (`magic 202012090`) in `ShaderSubProgramBlobParser.TryParseParameterBlob` (with safe bailout if header words `8..23` are non-zero, `structCount > 0`, or unknown `bindKind`).
- Extended `CrossCheck_ClassDatabaseAndBinaryFallback_ProduceIdenticalModels` to assert parameter-table count parity -> **PASS**.
- **60-program match coverage (`variantsWithParams = 57 / 60`, no HLSL renaming yet):**

| Category | Matched | Total | Rate | Unmatched Reasons |
| --- | ---: | ---: | ---: | --- |
| Cbuffer slots (`register(b#)`) | **102** | 127 | **80.3%** | `23x slot_absent_in_unity_cb_bindings`, `2x no_parameter_table_on_variant` |
| Cbuffer members (`(slot, byteOffset)`) | **331** | 3,088 | **10.7%** | `2,331x unused/padding uint4 rows in full DXBC CB size`, `346x parent_cb_unmatched`, `80x cb_def_missing_in_params` |
| Texture slots (`register(t#)`) | **72** | 84 | **85.7%** | `12x slot_absent_in_unity_tex_params` |
| Sampler slots (`register(s#)`) | **49** | 70 | **70.0%** | Implicit/shared samplers without dedicated `m_SamplerIndex` |

---

## 6. Representative GLSL Sample & Metal Count (Item 6)

Added deterministic `#version` upgrade in `GlslSpikeConverter.RewriteVersionForGlslang`: when desktop GLSL `< 430` contains `layout(... location ...)` on a `uniform`/`buffer`, rewrite to `#version 430` (otherwise `#version 330`).

| Group (`n=60` each) | Builds | Before (`#version 330` / `310 es`) | After (`#version 430` when needed) | Remaining Error Classes |
| --- | --- | ---: | ---: | --- |
| **ES 3.0** (`#version 300 es` -> `310 es`) | 17 Android/Linux builds (`5.3`â€“`6000.5`) | 60 / 60 (1-build pool) | **48 / 60 (80.0%)** (`glslang`+`spirv-cross`+`fxc`) | `8x GL_AMD_vertex_shader_layer` unsupported, `4x ViewIndex` (SM 6.1+) |
| **Desktop GLSL** (`#version 150/330+`) | 6 Linux builds (`2019.4`â€“`6000.5`) | 31 / 60 (51.7%) | **60 / 60 (100.0%)** (`glslang`+`spirv-cross`+`fxc`) | None |

- **`#version 100` programs counted (not converted):** **11,809**
- **Metal programs counted:** **691** (**691 MSL text**, **0 binary/other**)
- **`MetalSpikeConverter.cs`** added: preserves MSL text verbatim inside `/* ... */` (neutralizing accidental `*/`) and marks binary `MTLB` payloads as `"unsupported"` with hex preview.

---

## 7. External References (Item 7)

See [`docs/ExternalRefs.md`](ExternalRefs.md) for the read-only study of `Ruri.ShaderDecompiler-main.zip` (**AGPL-3.0** â€” ideas only, zero code copied). `Ruri.RipperHook-main.zip` was not present next to the repository.

---

## 8. Open Problems Carried to Stage 5

1. **Nested depth cap in `inline_temps`:** Adding a configurable max-depth cap (e.g., `<= 4` or `<= 5`) to keep expressions readable alongside fewer temporaries.
2. **Name restoration (using Item 5 parameter tables):** Replace matched `cb#`/`cb#_m#`/`t#`/`s#` names (preserving `UnityPerMaterial` / `UnityPerDraw` layouts verbatim for SRP Batcher) and collapse unused `uint4` padding slots cleanly.
3. **`ParameterBlob` rare cases:** Verify any `2021.2+` `ParameterBlob` with non-zero header words `8..23`, `structCount > 0`, or binding kinds other than `0` (texture) / `1` (constant buffer).
4. **SM 5.0 escalation & stereo extensions:** Emit `#pragma target 5.0` when `X4532` (`ddx_coarse`/`ddy_coarse`) fires; decide handling for SM 6.1+ `ViewIndex` (`SV_ViewID`) and ES 3.0 `GL_AMD_vertex_shader_layer` (8/60).
5. **GLES 2.0 (`#version 100`):** 11,809 programs counted and left unconverted (requires syntax lowering of `attribute`/`varying`/`gl_FragColor`/`texture2D`).
6. **`XROcclusionMesh` output semantic split:** `SV_RenderTargetArrayIndex` split across `r0.g` + `TEXCOORD:1@r0.r` on recompile.
7. **Bundle full license texts:** Add verbatim Apache-2.0 (`SPIRV-Cross`, `SPIRV-Tools`) and `glslang` multi-license texts to `THIRD_PARTY_NOTICES.txt` in Stage 5.
