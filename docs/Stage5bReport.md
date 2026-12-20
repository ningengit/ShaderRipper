# Stage 5b Report — Semantics, Names, Readability, and Full-Denominator Verification

## Overview

Stage 5b addresses the correctness gaps between "compiles with `fxc.exe`" and "binds and behaves correctly in Unity":

1. Full non-empty pass denominators across reports and CLI summaries (Item 0).
2. Non-DXBC (`GLSL`, `GLES`, `SPIR-V`) vertex, interpolator, and builtin semantic restoration with `// semantics unresolved` guard and ground-truth comparison against original DXBC `ISGN`/`OSGN` (Item 1).
3. DXBC name restoration using retained Unity parameter tables (`UnityPerMaterial`/`UnityPerDraw`/`UnityPerCamera` preserved, `$Globals` emitted as loose uniforms, `row_major floatRx4` matrices, `t`/`sampler<Tex>` links) with mechanical `fxc` RDEF verification (Item 2).
4. Configurable readability modes (`Off` / `Conservative` [default] / `Readable` with `maxExpressionDepth=4`) wired into core, Settings, and export toolbar (Item 3).
5. Fixes for the open Stage 5a failures: `Legacy Shaders/VertexLit/ShadowCaster` (`X3004: undeclared identifier '_36'` on Vulkan/Linux) and all 124 `5.5.6f1/android` GLES fragment `glslangValidator` failures, plus a `DXDecompiler` concurrency fix uncovered by parallel tests (Item 4).
6. End-to-end verification across all four builds with cold and warm caches and full denominators (Item 5).

> **Data hygiene:** All commercial-game exports and raw reports live exclusively in git-ignored `local_reports/`. Every shader code sample in this document comes strictly from Unity's own built-in or package shaders (`Hidden/Internal-*`, `TextMeshPro/Bitmap`, `Sprites/Default`).

---

## 0. Report Hygiene — Stage 5a Old vs Full-Denominator Recomputed

In Stage 5a, both-pass percentages dropped passes that failed or fell back on either stage. Recomputing with the **full non-empty pass denominator** (every fallback, unsupported, or failed pass counts as not passing):

| Build | Stage 5a Reported (Subset) | Recomputed Full-Denominator | Stage 5b Final (Full-Denominator) |
| --- | ---: | ---: | ---: |
| **Game Build** (`2020.3.49f1`, Win DXBC) | 269/269 (100.0%) VS+FS pairs | **273/273 (100.0%)** (incl. 4 FS-only) | **273/273 (100.0%)** |
| **Android GLES3** (`2022.3.62f3/android`) | 280/280 (100.0%) | **280/286 (97.9%)** | **280/286 (97.9%)** |
| **Vulkan / Linux** (`2022.3.62f3/linux`) | 139/140 (99.3%) | **139/141 (98.6%)** | **140/141 (99.3%)** |
| **Old 5.x GLES** (`5.5.6f1/android`) | 68/68 (100.0%) | **68/192 (35.4%)** | **192/192 (100.0%)** |

---

## 1. Non-DXBC Vertex, Interpolator, and Builtin Semantic Restoration

Implemented `HlslStructSemanticParser` and `HlslNonDxbcSemanticRestorer` (wired into `GlslConverter` and `SpirvConverter`, bumped to `v1.1.1`).

### Read-Only Reference Citations (`HLSLcc` naming conventions, no code copied)
- `../HLSLcc-master/src/toGLSL.cpp:28-91` — IO prefixes (`in_`, `vs_`, `hs_`, `ds_`, `gs_`, `patch`).
- `../HLSLcc-master/src/HLSLCrossCompilerContext.cpp:169-277` — `<prefix><semanticName><semanticIndex>` naming.
- `../HLSLcc-master/src/toGLSLDeclaration.cpp:2188-2207, 3775-3860` — system-value builtins (`gl_Position`, `gl_FragCoord`, `gl_FragDepth`, `gl_VertexID`/`gl_VertexIndex`, `gl_InstanceID`/`gl_InstanceIndex`, `gl_FrontFacing`, `gl_PrimitiveID`/`gl_PrimitiveIDIn`, `gl_SampleID`, `gl_Layer`, `gl_ViewportIndex`).
- `../HLSLcc-master/src/decode.cpp:549` — `SV_Target`.

### Two-Pass Duplicate-Semantic Guard
Initial integration exposed `X4503: output TEXCOORD0/6/7 used more than once` when an unresolved field kept `TEXCOORD0` and a later resolved field (`vs_TEXCOORD0`) also targeted `TEXCOORD0`. `HlslNonDxbcSemanticRestorer` now runs two passes per struct: Pass 1 reserves all `SV_*`, already-matching targets, and unresolved `TEXCOORD<n>` slots; Pass 2 only rewrites when the target semantic is free, otherwise preserves the original slot (or picks the next unused `TEXCOORD<k>` if the original itself collided) and marks `// semantics unresolved`.

### Ground-Truth Comparison vs Original DXBC `ISGN`/`OSGN`

Measured across shaders carrying both DXBC and a non-DXBC backend for the same program:

| Backend | Programs Compared | Input Semantic Match | Output Semantic Match | Resolved Fields | Unresolved Fields |
| --- | ---: | ---: | ---: | ---: | ---: |
| `Glsl` | 666 | **666/666 (100.0%)** | **666/666 (100.0%)** | 1,939 | **0** |
| `Gles` | 272 | **272/272 (100.0%)** | **264/272 (97.1%)** | 776 | **0** |
| `Spirv` | 666 | **85/666 (12.8%)** | **418/666 (62.8%)** | 750 | **1,189** |

- **`Spirv` caveat:** Unity strips `OpName` debug names from compiled Vulkan SPIR-V, so fields appear as `_11`, `_9`, etc. Rather than guessing, these fields keep their original `TEXCOORD<n>` slot and receive `// semantics unresolved`. (Before the two-pass guard, `Spirv` input match was `107/666 = 16.1%` with `1,145` unresolved; the conservative guard prevented 22 colliding rewrites against unresolved slots.)
- **Sample `Spirv` mismatches:** `Hidden/InternalErrorShader (Vertex)` (`origIn=[POSITION:0]` vs `gotIn=[TEXCOORD:0]`, `unres=1`), `Hidden/InternalClear (Vertex)` (`origIn=[COLOR:0,POSITION:0]` vs `gotIn=[TEXCOORD:0,TEXCOORD:1]`, `unres=3`).

---

## 2. DXBC Name Restoration & Mechanical `fxc` RDEF Verification

Implemented `DxbcNameRestorer` (wired into `DxbcConverter` `v1.1.0`):
- Named cbuffers (`UnityPerMaterial`, `UnityPerDraw`, `UnityPerCamera`, etc.) preserve exact Unity names, member offsets, and `packoffset` annotations.
- `$Globals` is emitted as loose top-level uniforms in ascending byte order (with `uintN _sr_pad_<slot>_<offset>_u<comps>` gap padding and 16-byte HLSL array stride advancement) so `fxc`/Unity recreates `$Globals` at identical offsets and sizes.
- Members are renamed only on exact `(byteOffset, byteSize, type)` match; split/mismatched entries stay generic with an explanatory comment.
- Matrices are emitted as `row_major floatRx4` only when all consecutive unsplit `float4` rows match (`cbN_m(base+r)` rewritten to `Name[r]`).
- Textures (`t<slot>`) and explicitly linked samplers (`s<slot>` -> `sampler<TexName>`) are renamed only when `TextureParams.SamplerIndex` links them; unlinked `SamplerFlags` entries are logged without guessing.

### Mechanical `fxc` RDEF Match Rates

Each renamed program was recompiled with `fxc.exe` (reflection retained), parsed with `DXDecompiler`, and compared against Unity's parameter tables:

| Metric | 60 DXBC Programs | Game Build (102 shaders, 542 DXBC) |
| --- | ---: | ---: |
| Converted OK (full denom) | **60/60 (100.0%)** | **542/542 (100.0%)** |
| Recompiled w/ `fxc` (full denom) | **60/60 (100.0%)** | **542/542 (100.0%)** |
| RDEF Cbuffer name + slot match | **102/102 (100.0%)** | **869/869 (100.0%)** |
| RDEF Used member name match | **72/174 (41.4%)** | **782/1,756 (44.5%)** |
| RDEF Used member exact offset + size | **72/174 (41.4%)** | **782/1,756 (44.5%)** |
| RDEF Texture name + slot match | **72/72 (100.0%)** | **499/499 (100.0%)** |
| RDEF Sampler name + slot match | **49/49 (100.0%)** | **398/398 (100.0%)** |

Unmatched used members (all conservatively kept generic with no partial renaming):
- **60 DXBC:** `78x kept_generic_type_or_split`, `24x kept_generic_matrix_layout`.
- **Game Build:** `692x kept_generic_type_or_split`, `282x kept_generic_matrix_layout`.

### Diagnosis of `offset_not_in_unity_cb_table` (170 total)
From Stage 5a's unmatched referenced cbuffer members:
- `13` — sub-register split inside a scalar/vector param (e.g., `float2 cb0_m3 @ byte 40 (c2.z)` inside `_MainTex_ST(dim=4)@32`; `float cb3_m16 @ byte 188 (c11.w)` inside `_SquashPlaneNormal(dim=4)@176`).
- `28` — interior offsets of a matrix param.
- `0` — inside vector arrays (`ArraySize > 1`).
- `0` — inside struct ranges.
- `129` — truly absent from Unity's `cbDef` table (e.g., certain `$Globals` slots in `Skybox/Procedural`, `Hidden/Internal-DeferredShading`, and `TextMeshPro/Distance Field (Surface)` where Unity stripped or omitted reflection entries).
- Observed unlinked `SamplerFlags`: `4x 0x0@0`, `3x 0x55@0`, `2x 0x54@0` (not guessed).

---

## 3. Readability Modes (`Off` / `Conservative` / `Readable`)

Promoted `HlslReadabilityTransforms` into `ShaderRipper.Core/Conversion/` and wired `ReadabilityMode` (default: **`Conservative`**) plus `MaxExpressionDepth` (default: **`4`**) into `AppSettings`, `ConversionOptions` (included in `ComputeOptionsHash()`), `SettingsWindow`, and the per-export toolbar `ComboBox`.

| Mode | Programs Tested | Avg Lines | Avg Temps (`_NN`) | Avg Max Depth | `fxc` OK (Full Denom) | Status Changes vs `Off` |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `Off` | 60 | 180.1 | 62.1 | 2.8 | **60/60 (100.0%)** | — |
| `Conservative` (default) | 60 | 180.1 | 62.1 | 2.8 | **60/60 (100.0%)** | **0** |
| `Readable` (`maxDepth=4`) | 60 | **151.1** | **33.1** | 3.9 | **60/60 (100.0%)** | **0** |

*Caveat:* `Conservative` and `Readable` strip the `precise` qualifier, which may allow FMA contraction and tiny last-bit ULP differences.

### Before / After Samples (Unity Built-in Shaders Only)

#### Sample 1 — `Hidden/Internal-StencilWrite (Vertex)`
`Off`:
```hlsl
void vert_main()
{
    precise float _40 = POSITION.y * unity_ObjectToWorld[1].x;
    precise float _41 = POSITION.y * unity_ObjectToWorld[1].y;
    precise float _42 = POSITION.y * unity_ObjectToWorld[1].z;
    precise float _43 = POSITION.y * unity_ObjectToWorld[1].w;
    precise float _52 = mad(unity_ObjectToWorld[0].x, POSITION.x, _40);
    precise float _54 = mad(unity_ObjectToWorld[0].y, POSITION.x, _41);
    precise float _55 = mad(unity_ObjectToWorld[0].z, POSITION.x, _42);
    precise float _56 = mad(unity_ObjectToWorld[0].w, POSITION.x, _43);
    precise float _65 = mad(unity_ObjectToWorld[2].x, POSITION.z, _52);
    precise float _66 = mad(unity_ObjectToWorld[2].y, POSITION.z, _54);
    precise float _67 = mad(unity_ObjectToWorld[2].z, POSITION.z, _55);
    precise float _68 = mad(unity_ObjectToWorld[2].w, POSITION.z, _56);
    precise float _75 = _65 + unity_ObjectToWorld[3].x;
    precise float _76 = _66 + unity_ObjectToWorld[3].y;
    precise float _77 = _67 + unity_ObjectToWorld[3].z;
    precise float _78 = _68 + unity_ObjectToWorld[3].w;
```
`Readable` (`maxDepth=4`):
```hlsl
void vert_main()
{
    float _65 = mad(unity_ObjectToWorld[2].x, POSITION.z, (mad(unity_ObjectToWorld[0].x, POSITION.x, (POSITION.y * unity_ObjectToWorld[1].x))));
    float _66 = mad(unity_ObjectToWorld[2].y, POSITION.z, (mad(unity_ObjectToWorld[0].y, POSITION.x, (POSITION.y * unity_ObjectToWorld[1].y))));
    float _67 = mad(unity_ObjectToWorld[2].z, POSITION.z, (mad(unity_ObjectToWorld[0].z, POSITION.x, (POSITION.y * unity_ObjectToWorld[1].z))));
    float _68 = mad(unity_ObjectToWorld[2].w, POSITION.z, (mad(unity_ObjectToWorld[0].w, POSITION.x, (POSITION.y * unity_ObjectToWorld[1].w))));
    float _75 = _65 + unity_ObjectToWorld[3].x;
    float _76 = _66 + unity_ObjectToWorld[3].y;
    float _77 = _67 + unity_ObjectToWorld[3].z;
    float _78 = _68 + unity_ObjectToWorld[3].w;
```

#### Sample 2 — `Hidden/Internal-GUITexture (Vertex)`
`Off`:
```hlsl
void vert_main()
{
    precise float _51 = POSITION.y * unity_ObjectToWorld[1].x;
    precise float _52 = POSITION.y * unity_ObjectToWorld[1].y;
    precise float _53 = POSITION.y * unity_ObjectToWorld[1].z;
    precise float _54 = POSITION.y * unity_ObjectToWorld[1].w;
    precise float _63 = mad(unity_ObjectToWorld[0].x, POSITION.x, _51);
    precise float _65 = mad(unity_ObjectToWorld[0].y, POSITION.x, _52);
    precise float _66 = mad(unity_ObjectToWorld[0].z, POSITION.x, _53);
    precise float _67 = mad(unity_ObjectToWorld[0].w, POSITION.x, _54);
    precise float _76 = mad(unity_ObjectToWorld[2].x, POSITION.z, _63);
    precise float _77 = mad(unity_ObjectToWorld[2].y, POSITION.z, _65);
    precise float _78 = mad(unity_ObjectToWorld[2].z, POSITION.z, _66);
    precise float _79 = mad(unity_ObjectToWorld[2].w, POSITION.z, _67);
    precise float _86 = _76 + unity_ObjectToWorld[3].x;
    precise float _87 = _77 + unity_ObjectToWorld[3].y;
    precise float _88 = _78 + unity_ObjectToWorld[3].z;
    precise float _89 = _79 + unity_ObjectToWorld[3].w;
```
`Readable` (`maxDepth=4`):
```hlsl
void vert_main()
{
    float _76 = mad(unity_ObjectToWorld[2].x, POSITION.z, (mad(unity_ObjectToWorld[0].x, POSITION.x, (POSITION.y * unity_ObjectToWorld[1].x))));
    float _77 = mad(unity_ObjectToWorld[2].y, POSITION.z, (mad(unity_ObjectToWorld[0].y, POSITION.x, (POSITION.y * unity_ObjectToWorld[1].y))));
    float _78 = mad(unity_ObjectToWorld[2].z, POSITION.z, (mad(unity_ObjectToWorld[0].z, POSITION.x, (POSITION.y * unity_ObjectToWorld[1].z))));
    float _79 = mad(unity_ObjectToWorld[2].w, POSITION.z, (mad(unity_ObjectToWorld[0].w, POSITION.x, (POSITION.y * unity_ObjectToWorld[1].w))));
    float _86 = _76 + unity_ObjectToWorld[3].x;
    float _87 = _77 + unity_ObjectToWorld[3].y;
    float _88 = _78 + unity_ObjectToWorld[3].z;
    float _89 = _79 + unity_ObjectToWorld[3].w;
```

#### Sample 3 — `Hidden/Internal-GUIRoundedRectWithColorPerBorder (Vertex)`
`Off`:
```hlsl
void vert_main()
{
    precise float _60 = POSITION.y * unity_ObjectToWorld[1].x;
    precise float _61 = POSITION.y * unity_ObjectToWorld[1].y;
    precise float _62 = POSITION.y * unity_ObjectToWorld[1].z;
    precise float _63 = POSITION.y * unity_ObjectToWorld[1].w;
    precise float _72 = mad(unity_ObjectToWorld[0].x, POSITION.x, _60);
    precise float _74 = mad(unity_ObjectToWorld[0].y, POSITION.x, _61);
    precise float _75 = mad(unity_ObjectToWorld[0].z, POSITION.x, _62);
    precise float _76 = mad(unity_ObjectToWorld[0].w, POSITION.x, _63);
    precise float _85 = mad(unity_ObjectToWorld[2].x, POSITION.z, _72);
    precise float _86 = mad(unity_ObjectToWorld[2].y, POSITION.z, _74);
    precise float _87 = mad(unity_ObjectToWorld[2].z, POSITION.z, _75);
    precise float _88 = mad(unity_ObjectToWorld[2].w, POSITION.z, _76);
```
`Readable` (`maxDepth=4`):
```hlsl
void vert_main()
{
    float _85 = mad(unity_ObjectToWorld[2].x, POSITION.z, (mad(unity_ObjectToWorld[0].x, POSITION.x, (POSITION.y * unity_ObjectToWorld[1].x))));
    float _86 = mad(unity_ObjectToWorld[2].y, POSITION.z, (mad(unity_ObjectToWorld[0].y, POSITION.x, (POSITION.y * unity_ObjectToWorld[1].y))));
    float _87 = mad(unity_ObjectToWorld[2].z, POSITION.z, (mad(unity_ObjectToWorld[0].z, POSITION.x, (POSITION.y * unity_ObjectToWorld[1].z))));
    float _88 = mad(unity_ObjectToWorld[2].w, POSITION.z, (mad(unity_ObjectToWorld[0].w, POSITION.x, (POSITION.y * unity_ObjectToWorld[1].w))));
```

---

## 4. Open Stage 5a Problems Fixed

1. **Vulkan/Linux `Legacy Shaders/VertexLit/ShadowCaster` (`X3004: undeclared identifier '_36'`):**
   - *Root cause:* SPIRV-Cross emitted `#ifndef SPIRV_CROSS_CONSTANT_ID_0 / #define ... / #endif` + `static const int _36 = SPIRV_CROSS_CONSTANT_ID_0;` after `cbuffer _38_40` (and stage-local static prefixing renamed `_36` to `_vs__36`), while `_40_m0[_36]` referenced `_36` as an array bound.
   - *Fix:* `HlslStageAssembler` hoists `#ifndef SPIRV_CROSS_CONSTANT_ID_* ... #endif` guards and matching `static const` declarations above `mergedResources` without renaming. Result: **FIXED** (`125/125 = 100.0%` SPIR-V passes pass `fxc`).

2. **Old 5.x GLES (`5.5.6f1/android`) — 124 Fragment Failures:**
   - *Root cause:* Diagnostic sample (`28/28 = 100%`) showed `'float' : type requires declaration of default precision qualifier` — Unity `5.5.6f1` omits `precision highp float;` in ES fragment shaders.
   - *Fix:* `GlslConverter.RewriteVersionForGlslang(glsl, stage, out note)` inserts `precision highp float;` immediately after `#version` for ES fragment shaders that lack an explicit `highp`/`mediump`/`lowp` default float precision declaration (explicit qualifiers still override; vertex shaders untouched).
   - *Result:* **All 124 fragment failures resolved** — `5.5.6f1/android` rose from **`68/192 (35.4%)`** to **`192/192 (100.0%)`**.

3. **Additional Stage 5b fixes caught during verification:**
   - *Cross-stage cbuffer-member & texture symbol collisions (`X3003`):* First `item5` run hit `51x cb*_m*` collisions in Game Build (distinct-named cbuffers sharing `b#` emitted colliding member names) and `4x _ShaderInfoTex` collisions in Android GLES3 (same symbol name across distinct `t#` slots). Fixed in `HlslStageAssembler.MergeResources` via a unified `emittedGlobalSymbols` set and selective `RenameCbufferMembers` (preserving exact Unity cbuffer names and non-colliding members).
   - *`DXDecompiler` thread-safety bug:* Parallel xUnit runs uncovered `InvalidOperationException` on `DXDecompiler.Chunks.EnumExtensions.AttributeValues` (`Dictionary`). Patched outer caches to `ConcurrentDictionary` (recorded in `third_party/DXDecompiler/PATCHES.md`).

---

## 5. Full-Denominator End-to-End Verification (Item 5)

Every non-empty pass was assembled into a single `.hlsl` file and compiled twice with `fxc.exe` (`/E vert` and `/E frag`).

| Build | Shaders (OK/Total) | Passes (Conv / Partial / Stub / Unsup) | Vertex `fxc` | Fragment `fxc` | Overall (Full Denom) | Unresolved Semantics | Cold Run (Cache Hits) | Warm Run (Cache Hits) |
| --- | ---: | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| **Game Build** (`2020.3.49f1`, Win DXBC) | 102/102 | 273 / 0 / 0 / 0 | **269/269 (100.0%)** | **273/273 (100.0%)** | **273/273 (100.0%)** | 0 | `3.37s` (68/542, 12.5%) | **`0.17s` (542/542, 100.0%)** |
| **Android GLES3** (`2022.3.62f3/android`) | 132/132 | 280 / 2 / 0 / 4 | **280/286 (97.9%)** | **280/286 (97.9%)** | **280/286 (97.9%)** | 110 | `4.10s` (287/572, 50.2%) | **`0.12s` (572/572, 100.0%)** |
| **Vulkan / Linux** (`2022.3.62f3/linux`) | 65/65 | 140 / 1 / 0 / 0 | **140/141 (99.3%)** | **140/141 (99.3%)** | **140/141 (99.3%)** | 640 | `1.16s` (5/282, 1.8%) | **`0.05s` (282/282, 100.0%)** |
| **Old 5.x GLES** (`5.5.6f1/android`) | 66/66 | 192 / 0 / 0 / 0 | **192/192 (100.0%)** | **192/192 (100.0%)** | **192/192 (100.0%)** | 56 | `3.13s` (189/384, 49.2%) | **`0.05s` (384/384, 100.0%)** |

### Per-Backend Full-Denominator Pass Rates
- **Game Build:** `Dxbc = 273/273 (100.0%)`
- **Android GLES3:** `Gles = 250/256 (97.7%)`, `Spirv = 30/30 (100.0%)`
  - Remaining: `4x` Unsupported (`GLES 2.0 #version 100`), `2x` PartialFallback (`GL_AMD_vertex_shader_layer`).
- **Vulkan / Linux:** `Dxbc = 15/15 (100.0%)`, `Spirv = 125/125 (100.0%)`, `Glsl = 0/1 (0.0%)`
  - Remaining: `1x` PartialFallback (`GL_AMD_vertex_shader_layer`).
- **Old 5.x GLES:** `Gles = 192/192 (100.0%)`

> **Caveat:** `fxc.exe` passing on both entry points confirms syntax, declaration merging, and SM4/SM5 legality. It does **not** prove pixel-exact equivalence or Unity Editor import validity (Stage 5d).

---

## 6. Exported `.shader` Samples (Unity Built-in / Package Shaders Only, First 120 Lines)

### Sample 1 — `2022.3.62f3/UWP` (DXBC, renamed + Conservative): `TextMeshPro/Bitmap` (290 lines total)
```hlsl
// Reconstructed by ShaderRipper - functionally equivalent, original names/comments are lost
// Origin: likely Unknown (Low confidence)
Shader "TextMeshPro/Bitmap"
{
    Properties
    {
        _MainTex ("Font Atlas", 2D) = "white" {}
        _FaceTex ("Font Texture", 2D) = "white" {}
        _FaceColor ("Text Color", Color) = (1,1,1,1)
        _VertexOffsetX ("Vertex OffsetX", Float) = 0
        _VertexOffsetY ("Vertex OffsetY", Float) = 0
        _MaskSoftnessX ("Mask SoftnessX", Float) = 0
        _MaskSoftnessY ("Mask SoftnessY", Float) = 0
        _ClipRect ("Clip Rect", Vector) = (-32767,-32767,32767,32767)
        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255
        _ColorMask ("Color Mask", Float) = 15
    }
    SubShader
    {
        Tags { "IgnoreProjector" = "true" "Queue" = "Transparent" "RenderType" = "Transparent" }
        Pass
        {
            Cull [_CullMode]
            ZWrite Off
            ZTest [unity_GUIZTestMode]
            Blend SrcAlpha OneMinusSrcAlpha
            ColorMask [_ColorMask]
            Stencil
            {
                Ref [_Stencil]
                ReadMask [_StencilReadMask]
                WriteMask [_StencilWriteMask]
                Comp [_StencilComp]
                Pass [_StencilOp]
            }
            Fog
            {
                Mode Off
            }
            HLSLPROGRAM
            // Variant: (default / no keywords) (1 of 4; 3 other variant(s) not emitted yet - Stage 5c)
            // Backends: Vertex=Dxbc (dxbc-spirv, vs_4_0) [OK] | Fragment=Dxbc (dxbc-spirv, ps_4_0) [OK]
            // Selection (Vertex): Selected Dxbc (DX11VertexSM40) — only available backend
            // Selection (Fragment): Selected Dxbc (DX11PixelSM40) — only available backend
            // Keyword pragmas kept commented out until Stage 5c variant dispatch:
            // #pragma multi_compile _ UNITY_UI_ALPHACLIP
            // #pragma multi_compile _ UNITY_UI_CLIP_RECT
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.0

            uint4 cb0_m0;
            uint4 cb0_m1;
            float2 cb0_m2;
            float2 cb0_m3;
            float4 cb0_m4;
            float2 cb0_m5;
            uint2 cb0_m6;
            float4 cb0_m7;
            float2 cb0_m8;
            uint2 cb0_m9;
            cbuffer UnityPerCamera : register(b1)
            {
                uint4 cb1_m0 : packoffset(c0);
                uint4 cb1_m1 : packoffset(c1);
                uint4 cb1_m2 : packoffset(c2);
                uint4 cb1_m3 : packoffset(c3);
                uint4 cb1_m4 : packoffset(c4);
                uint4 cb1_m5 : packoffset(c5);
                float2 cb1_m6 : packoffset(c6);
                uint2 cb1_m7 : packoffset(c6.z);
            };
            cbuffer UnityPerDraw : register(b2)
            {
                float4 cb2_m0 : packoffset(c0);
                float4 cb2_m1 : packoffset(c1);
                float4 cb2_m2 : packoffset(c2);
                float4 cb2_m3 : packoffset(c3);
            };
            cbuffer UnityPerFrame : register(b3)
            {
                uint4 cb3_m0 : packoffset(c0);
                uint4 cb3_m1 : packoffset(c1);
                uint4 cb3_m2 : packoffset(c2);
                uint4 cb3_m3 : packoffset(c3);
                uint4 cb3_m4 : packoffset(c4);
                float4 cb3_m5 : packoffset(c5);
                float4 cb3_m6 : packoffset(c6);
                uint4 cb3_m7 : packoffset(c7);
                uint4 cb3_m8 : packoffset(c8);
                uint4 cb3_m9 : packoffset(c9);
                uint4 cb3_m10 : packoffset(c10);
                uint4 cb3_m11 : packoffset(c11);
                uint4 cb3_m12 : packoffset(c12);
                uint4 cb3_m13 : packoffset(c13);
                uint4 cb3_m14 : packoffset(c14);
                uint4 cb3_m15 : packoffset(c15);
                uint4 cb3_m16 : packoffset(c16);
                float4 cb3_m17 : packoffset(c17);
                float4 cb3_m18 : packoffset(c18);
                float4 cb3_m19 : packoffset(c19);
                float4 cb3_m20 : packoffset(c20);
            };
            SamplerState sampler_MainTex : register(s0);
            SamplerState sampler_FaceTex : register(s1);
            Texture2D<float4> _MainTex : register(t0);
            Texture2D<float4> _FaceTex : register(t1);

            // ===== Vertex Stage =====
            static float4 _vs_gl_Position;
            static float4 _vs_POSITION;
            static float4 _vs_COLOR;
            static float2 _vs_TEXCOORD;
            static float _vs_TEXCOORD1;
            static float4 _vs_COLOR_1;
            static float2 _vs_TEXCOORD_1;
```

### Sample 2 — `2022.3.62f3/UWP` (DXBC, renamed + Conservative): `Sprites/Default` (217 lines total)
```hlsl
// Reconstructed by ShaderRipper - functionally equivalent, original names/comments are lost
// Origin: likely BuiltInRP (Medium confidence); signals: name_prefix:BuiltInRP
Shader "Sprites/Default"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        [MaterialToggle] PixelSnap ("Pixel snap", Float) = 0
        [HideInInspector] _RendererColor ("RendererColor", Color) = (1,1,1,1)
        [HideInInspector] _Flip ("Flip", Vector) = (1,1,1,1)
        [PerRendererData] _AlphaTex ("External Alpha", 2D) = "white" {}
        [PerRendererData] _EnableExternalAlpha ("Enable External Alpha", Float) = 0
    }
    SubShader
    {
        Tags { "CanUseSpriteAtlas" = "true" "IgnoreProjector" = "true" "PreviewType" = "Plane" "Queue" = "Transparent" "RenderType" = "Transparent" }
        Pass
        {
            Cull Off
            ZWrite Off
            Blend One OneMinusSrcAlpha
            HLSLPROGRAM
            // Variant: (default / no keywords) (1 of 4; 3 other variant(s) not emitted yet - Stage 5c)
            // Backends: Vertex=Dxbc (dxbc-spirv, vs_4_0) [OK] | Fragment=Dxbc (dxbc-spirv, ps_4_0) [OK]
            // Selection (Vertex): Selected Dxbc (DX11VertexSM40) — only available backend
            // Selection (Fragment): Selected Dxbc (DX11PixelSM40) — only available backend
            // Keyword pragmas kept commented out until Stage 5c variant dispatch:
            // #pragma multi_compile _ ETC1_EXTERNAL_ALPHA
            // #pragma multi_compile _ PIXELSNAP_ON
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.0

            cbuffer cb0_buf : register(b0)
            {
                uint4 cb0_m0 : packoffset(c0);
                uint4 cb0_m1 : packoffset(c1);
                float4 cb0_m2 : packoffset(c2);
            };
            cbuffer UnityPerDraw : register(b1)
            {
                float4 cb1_m0 : packoffset(c0);
                float4 cb1_m1 : packoffset(c1);
                float4 cb1_m2 : packoffset(c2);
                float4 cb1_m3 : packoffset(c3);
            };
            cbuffer UnityPerFrame : register(b2)
            {
                uint4 cb2_m0 : packoffset(c0);
                uint4 cb2_m1 : packoffset(c1);
                uint4 cb2_m2 : packoffset(c2);
                uint4 cb2_m3 : packoffset(c3);
                uint4 cb2_m4 : packoffset(c4);
                uint4 cb2_m5 : packoffset(c5);
                uint4 cb2_m6 : packoffset(c6);
                uint4 cb2_m7 : packoffset(c7);
                uint4 cb2_m8 : packoffset(c8);
                uint4 cb2_m9 : packoffset(c9);
                uint4 cb2_m10 : packoffset(c10);
                uint4 cb2_m11 : packoffset(c11);
                uint4 cb2_m12 : packoffset(c12);
                uint4 cb2_m13 : packoffset(c13);
                uint4 cb2_m14 : packoffset(c14);
                uint4 cb2_m15 : packoffset(c15);
                uint4 cb2_m16 : packoffset(c16);
                float4 cb2_m17 : packoffset(c17);
                float4 cb2_m18 : packoffset(c18);
                float4 cb2_m19 : packoffset(c19);
                float4 cb2_m20 : packoffset(c20);
            };
            cbuffer UnityPerDrawSprite : register(b3)
            {
                float4 cb3_m0 : packoffset(c0);
                float2 cb3_m1 : packoffset(c1);
                uint2 cb3_m2 : packoffset(c1.z);
            };
            SamplerState sampler_MainTex : register(s0);
            Texture2D<float4> _MainTex : register(t0);

            // ===== Vertex Stage =====
            static float4 _vs_gl_Position;
            static float3 _vs_POSITION;
            static float4 _vs_COLOR;
            static float2 _vs_TEXCOORD;
            static float4 _vs_COLOR_1;
            static float2 _vs_TEXCOORD_1;

            struct VertexInput
            {
                float3 POSITION : POSITION;
                float4 COLOR : COLOR0;
                float2 TEXCOORD : TEXCOORD0;
            };

            struct VertexOutput
            {
                float4 COLOR_1 : COLOR0;
                float2 TEXCOORD_1 : TEXCOORD0;
                float4 gl_Position : SV_Position;
            };

            void vert_main()
            {
                float _55 = _vs_POSITION.x * cb3_m1.x;
                float _56 = _vs_POSITION.y * cb3_m1.y;
                float _65 = _56 * cb1_m1.x;
                float _66 = _56 * cb1_m1.y;
                float _67 = _56 * cb1_m1.z;
                float _68 = _56 * cb1_m1.w;
                float _75 = mad(cb1_m0.x, _55, _65);
                float _77 = mad(cb1_m0.y, _55, _66);
                float _78 = mad(cb1_m0.z, _55, _67);
                float _79 = mad(cb1_m0.w, _55, _68);
                float _88 = mad(cb1_m2.x, _vs_POSITION.z, _75);
                float _89 = mad(cb1_m2.y, _vs_POSITION.z, _77);
                float _90 = mad(cb1_m2.z, _vs_POSITION.z, _78);
                float _91 = mad(cb1_m2.w, _vs_POSITION.z, _79);
                float _98 = _88 + cb1_m3.x;
                float _99 = _89 + cb1_m3.y;
```

### Sample 3 — `5.5.6f1/android` (GLES 3.0, restored semantics + Conservative): `Sprites/Default` (124 lines total)
```hlsl
// Reconstructed by ShaderRipper - functionally equivalent, original names/comments are lost
// Origin: likely BuiltInRP (Medium confidence); signals: name_prefix:BuiltInRP, unity_pre_srp
Shader "Sprites/Default"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        [MaterialToggle] PixelSnap ("Pixel snap", Float) = 0
    }
    SubShader
    {
        Tags { "CanUseSpriteAtlas" = "true" "IgnoreProjector" = "true" "PreviewType" = "Plane" "Queue" = "Transparent" "RenderType" = "Transparent" }
        Pass
        {
            Cull Off
            ZWrite Off
            Blend One OneMinusSrcAlpha
            HLSLPROGRAM
            // Variant: (default / no keywords) (1 of 4; 3 other variant(s) not emitted yet - Stage 5c)
            // Backends: Vertex=Gles (gles-glslang, vs_5_0) [OK] | Fragment=Gles (gles-glslang, ps_5_0) [OK]
            // Selection (Vertex): Selected Gles (GLES3) — highest priority among [GLES2(#version 100), Gles]
            // Selection (Fragment): Selected Gles (GLES3) — highest priority among [GLES2(#version 100), Gles] (matched sibling stage backend)
            // Keyword pragmas kept commented out until Stage 5c variant dispatch:
            // #pragma multi_compile _ ETC1_EXTERNAL_ALPHA
            // #pragma multi_compile _ PIXELSNAP_ON
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0

            uniform float4 hlslcc_mtx4x4glstate_matrix_mvp[4];
            uniform float4 _Color;
            Texture2D<float4> _MainTex : register(t0);
            SamplerState __MainTex_sampler : register(s0);

            // ===== Vertex Stage =====
            static float4 _vs_gl_Position;
            static float4 _vs_in_POSITION0;
            static float4 _vs_in_COLOR0;
            static float4 _vs_vs_COLOR0;
            static float2 _vs_vs_TEXCOORD0;
            static float2 _vs_in_TEXCOORD0;
            static float4 _vs_u_xlat0;

            struct VertexInput
            {
                float4 in_POSITION0 : POSITION;
                float4 in_COLOR0 : COLOR0;
                float2 in_TEXCOORD0 : TEXCOORD0;
            };

            struct VertexOutput
            {
                float4 vs_COLOR0 : COLOR0;
                float2 vs_TEXCOORD0 : TEXCOORD0;
                float4 gl_Position : SV_Position;
            };

            void vert_main()
            {
                _vs_u_xlat0 = _vs_in_POSITION0.yyyy * hlslcc_mtx4x4glstate_matrix_mvp[1];
                _vs_u_xlat0 = (hlslcc_mtx4x4glstate_matrix_mvp[0] * _vs_in_POSITION0.xxxx) + _vs_u_xlat0;
                _vs_u_xlat0 = (hlslcc_mtx4x4glstate_matrix_mvp[2] * _vs_in_POSITION0.zzzz) + _vs_u_xlat0;
                _vs_gl_Position = _vs_u_xlat0 + hlslcc_mtx4x4glstate_matrix_mvp[3];
                _vs_u_xlat0 = _vs_in_COLOR0 * _Color;
                _vs_vs_COLOR0 = _vs_u_xlat0;
                _vs_vs_TEXCOORD0 = _vs_in_TEXCOORD0;
            }

            VertexOutput vert(VertexInput stage_input)
            {
                _vs_in_POSITION0 = stage_input.in_POSITION0;
                _vs_in_COLOR0 = stage_input.in_COLOR0;
                _vs_in_TEXCOORD0 = stage_input.in_TEXCOORD0;
                vert_main();
                VertexOutput stage_output;
                stage_output.gl_Position = _vs_gl_Position;
                stage_output.vs_COLOR0 = _vs_vs_COLOR0;
                stage_output.vs_TEXCOORD0 = _vs_vs_TEXCOORD0;
                return stage_output;
            }

            // ===== Fragment Stage =====
            static float2 _fs_vs_TEXCOORD0;
            static float4 _fs_vs_COLOR0;
            static float4 _fs_SV_Target0;
            static float4 _fs_u_xlat10_0;

            struct FragmentInput
            {
                float4 vs_COLOR0 : COLOR0;
                float2 vs_TEXCOORD0 : TEXCOORD0;
            };

            struct FragmentOutput
            {
                float4 SV_Target0 : SV_Target0;
            };

            void frag_main()
            {
                _fs_u_xlat10_0 = _MainTex.Sample(__MainTex_sampler, _fs_vs_TEXCOORD0);
                _fs_u_xlat10_0 *= _fs_vs_COLOR0;
                float3 _32 = _fs_u_xlat10_0.www * _fs_u_xlat10_0.xyz;
                _fs_SV_Target0.x = _32.x;
                _fs_SV_Target0.y = _32.y;
                _fs_SV_Target0.z = _32.z;
                _fs_SV_Target0.w = _fs_u_xlat10_0.w;
            }

            FragmentOutput frag(FragmentInput stage_input)
            {
                _fs_vs_TEXCOORD0 = stage_input.vs_TEXCOORD0;
                _fs_vs_COLOR0 = stage_input.vs_COLOR0;
                frag_main();
                FragmentOutput stage_output;
                stage_output.SV_Target0 = _fs_SV_Target0;
                return stage_output;
            }
            ENDHLSL
```

---

## 7. Open Problems (Carried to Stage 5c / 5d)

1. **Stripped Vulkan SPIR-V semantics:** Unity strips `OpName` debug names on Vulkan, leaving **1,189** unresolved fields in the 666-program ground-truth set (`12.8%` input / `62.8%` output match). Honest `// semantics unresolved` comments are emitted; recovering them requires either a sibling backend (e.g., DXBC/GLSL when present) or Unity reflection metadata.
2. **Partial / unmatched DXBC cbuffer members:** `41.4%` (60 DXBC) / `44.5%` (game build) of used members match exact `(offset, size, type)`. The rest are sub-register splits (13), matrix interior offsets (28), or absent from Unity's `cbDef` table (129), plus unlinked `SamplerFlags` (`0x0`/`0x54`/`0x55`).
3. **GLES 2.0 (`#version 100`):** 4 passes in `2022.3.62f3/android` (11,809 programs across template builds) remain marked Unsupported until syntax lowering (`attribute`/`varying`/`gl_FragColor`/`texture2D`) is added in Stage 5d.
4. **Stereo / multiview:** `GL_AMD_vertex_shader_layer` causes 2 partial fallbacks in `2022.3.62f3/android` and 1 in `2022.3.62f3/linux` (`Hidden/VR/BlitFromTex2DToTexArraySlice`).
5. **Single-variant output & Unity Editor import:** Keyword variants are not dispatched yet (Stage 5c), and exported `.shader` files have not yet been re-imported into live Unity Editors (Stage 5d).
6. **Minor warnings:** `Tmds.DBus.Protocol 0.20.0` NuGet advisory `NU1903` (transitive Avalonia dependency) and `Stage4dRunner.cs` unused local `dumpedTotal` (`CS0219`).
