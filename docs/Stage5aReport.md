# Stage 5a Report — End-to-End Single-Variant HLSL Export

## Overview

Stage 5a promoted the Stage 4 converters into production `IBackendConverter` implementations (`ShaderRipper.Core/Conversion/`), added `BackendSelector`, SHA-256 disk-backed `ConversionCache` with in-flight deduplication and bounded parallelism (`ShaderConversionService`), implemented single-variant stage assembly (`HlslStageAssembler`), and wired everything into `ShaderLabWriter`, `ShaderExporter`, `SettingsWindow`, and lazy background conversion in the Avalonia `ShaderLab` and `Programs` tabs.

A key bug caught during Item 6 verification was that `DxbcConverter.ExtractHlslEntryPoint` matched `void vert_main()` / `void frag_main()` before `main(...)`, causing `HlslStageAssembler` to rename `vert_main` instead of `main`. Fixing `ExtractHlslEntryPoint` and checking `vert_main`/`frag_main` first in `HlslStageAssembler.ClassifyTopLevelItem` raised the both-pass `fxc` rate on the game build and Android GLES3 build from `0%` to **`100.0%`**.

> **Important note on samples & commercial game data:** All detailed game-derived outputs and exports live under git-ignored `local_reports/`. Every code sample in this tracked report comes exclusively from Unity's own built-in or package shaders (`TextMeshPro/Bitmap`, `Sprites/Default`) in the template builds.

---

## 1. End-to-End Verification (Item 6)

Every assembled pass with HLSL was written to a single temp `.hlsl` file and compiled **twice** with `fxc.exe` against the **same file** (`/T <vsProfile> /E vert` and `/T <psProfile> /E frag`).

| Build | Shaders (OK/Total) | Passes (Conv / Partial / Stub / Unsup) | Vertex `fxc` (`-E vert`) | Fragment `fxc` (`-E frag`) | Both Pass (Same File) | Cold Run (Cache Hits) | Warm Run (Cache Hits) |
| --- | ---: | --- | ---: | ---: | ---: | ---: | ---: |
| **Game Build** (Unity `2020.3.49f1`, Win DXBC) | 102 / 102 | 273 / 0 / 0 / 0 | **269 / 269 (100.0%)** | **273 / 273 (100.0%)** | **269 / 269 (100.0%)** | `4.17s` (75/542, 13.8%) | **`0.60s` (542/542, 100.0%)** |
| **Android GLES3** (`2022.3.62f3/android`) | 132 / 132 | 280 / 2 / 0 / 4 | **280 / 280 (100.0%)** | **282 / 282 (100.0%)** | **280 / 280 (100.0%)** | `4.42s` (292/572, 51.0%) | **`0.11s` (572/572, 100.0%)** |
| **Vulkan / Linux** (`2022.3.62f3/linux`) | 65 / 65 | 140 / 1 / 0 / 0 | **139 / 140 (99.3%)** | **140 / 141 (99.3%)** | **139 / 140 (99.3%)** | `1.13s` (4/282, 1.4%) | **`0.07s` (282/282, 100.0%)** |
| **Old 5.x GLES** (`5.5.6f1/android`) | 66 / 66 | 68 / 124 / 0 / 0 | **192 / 192 (100.0%)** | **68 / 68 (100.0%)** | **68 / 68 (100.0%)** | `3.59s` (135/384, 35.2%) | **`1.51s` (260/384, 67.7%)** |

### Both-Pass Rate by Selected Backend
- **Game Build (`2020.3.49f1`):** `Dxbc = 269/269 (100.0%)` (plus 4 fragment-only deferred passes passing `-E frag`, total `273/273` converted). Export report confirmed **102/102 converted, 0 fallback stubs, 0 unsupported, 0 failed**.
- **Android GLES3 (`2022.3.62f3/android`):** `Gles = 250/250 (100.0%)`, `Spirv = 30/30 (100.0%)`.
- **Vulkan / Linux (`2022.3.62f3/linux`):** `Dxbc = 15/15 (100.0%)`, `Spirv = 124/125 (99.2%)`.
- **Old 5.x GLES (`5.5.6f1/android`):** `Gles = 68/68 (100.0%)` (124 fragment stages failed `glslangValidator` and were intentionally **not** cached because they are non-unsupported tool errors).

### Error Classes & Fallback / Unsupported Reasons
- **Game Build:** None.
- **Android GLES3 (`2022.3.62f3/android`):**
  - `2x` PartialFallback: `Hidden/VR/BlitFromTex2DToTexArraySlice` — `Requires unsupported GL extension GL_AMD_vertex_shader_layer.`
  - `4x` Unsupported: `Hidden/VideoDecodeAndroid` — `GLES 2.0 (#version 100) is unsupported (requires attribute/varying/texture2D syntax lowering).`
- **Vulkan / Linux (`2022.3.62f3/linux`):**
  - `1x` FXC error (VS & FS on same assembled pass): `X3004: undeclared identifier '_36'` in `Legacy Shaders/VertexLit/ShadowCaster`.
  - `1x` PartialFallback: `Hidden/VR/BlitFromTex2DToTexArraySlice` — `Requires unsupported GL extension GL_AMD_vertex_shader_layer.`
- **Old 5.x GLES (`5.5.6f1/android`):**
  - `124` PartialFallback passes (36 shaders, e.g., `Legacy Shaders/VertexLit`, `Legacy Shaders/Diffuse`, `UI/Default`, `Hidden/Internal-*`): fragment stage failed `glslangValidator` (logged for Stage 5d investigation).

> **Caveat:** `fxc.exe` passing on both entry points verifies HLSL syntax, declaration merging, and SM4/SM5 compile legality — it does **not** prove GPU pixel equivalence or Unity Editor import validity (planned for Stage 5d).

---

## 2. Referenced-Only Parameter Match Coverage (Item 7)

Measured on the 60 DXBC programs (`57` with retained `ShaderProgramParameters`) after stripping top-level declarations (`cbuffer`, `struct`, `Texture*`, `Sampler*`) so only identifiers referenced in executable function bodies are counted:

| Category | Declared (Stage 4d) | Referenced (Stage 5a) | Referenced Matched | Match Rate (Referenced) | Stage 4d Rate (All Declared) |
| --- | ---: | ---: | ---: | ---: | ---: |
| Cbuffer members (`cbN_mK`) | 3,088 | **551** | **324** | **58.8%** | 10.7% (`331/3,088`) |
| Textures (`tN`) | 84 | **84** | **72** | **85.7%** | 85.7% |
| Samplers (`sN`) | 70 | **70** | **49** | **70.0%** | 70.0% |

Removing unreferenced DXBC constant-buffer padding/unused slots raises real cbuffer member match coverage **5.5×** (`10.7% -> 58.8%`).

### Unmatched Referenced Reasons
- **Cbuffer members (227 unmatched):**
  - `169x` `offset_not_in_unity_cb_table`
  - `47x` `slot_absent_in_unity_cb_bindings`
  - `8x` `cb_def_missing_in_params`
  - `2x` `no_parameter_table_on_variant`
  - `1x` `indexed_cb_array_base_offset_only`
- **Textures (12 unmatched):**
  - `12x` `slot_absent_in_unity_tex_params`
- **Samplers (21 unmatched):**
  - `21x` `implicit_or_shared_sampler_no_tex_link`

---

## 3. Exported `.shader` Samples (First 120 Lines Each, Unity Built-in / Package Shaders Only)

> *Note:* The available template builds contain Built-in RP and TextMeshPro package shaders only (no URP Shader Graph shaders). The commercial-game Shader Graph export sample is kept exclusively in git-ignored `local_reports/`.

### Sample 1 — Unity Package Shader (`2022.3.62f3/UWP`, DXBC): `TextMeshPro/Bitmap` (293 total lines)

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

            cbuffer cb0_buf : register(b0)
            {
                uint4 cb0_m0 : packoffset(c0);
                uint4 cb0_m1 : packoffset(c1);
                float2 cb0_m2 : packoffset(c2);
                float2 cb0_m3 : packoffset(c2.z);
                float4 cb0_m4 : packoffset(c3);
                float2 cb0_m5 : packoffset(c4);
                uint2 cb0_m6 : packoffset(c4.z);
                float4 cb0_m7 : packoffset(c5);
                float2 cb0_m8 : packoffset(c6);
                uint2 cb0_m9 : packoffset(c6.z);
            };
            cbuffer cb1_buf : register(b1)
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
            cbuffer cb2_buf : register(b2)
            {
                float4 cb2_m0 : packoffset(c0);
                float4 cb2_m1 : packoffset(c1);
                float4 cb2_m2 : packoffset(c2);
                float4 cb2_m3 : packoffset(c3);
            };
            cbuffer cb3_buf : register(b3)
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
            SamplerState s0 : register(s0);
            SamplerState s1 : register(s1);
            Texture2D<float4> t0 : register(t0);
            Texture2D<float4> t1 : register(t1);

            // ===== Vertex Stage =====
            static float4 _vs_gl_Position;
            static float4 _vs_POSITION;
            static float4 _vs_COLOR;
            static float2 _vs_TEXCOORD;
```

### Sample 2 — Built-in RP (`2022.3.62f3/UWP`, DXBC): `Sprites/Default` (217 total lines)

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
            cbuffer cb1_buf : register(b1)
            {
                float4 cb1_m0 : packoffset(c0);
                float4 cb1_m1 : packoffset(c1);
                float4 cb1_m2 : packoffset(c2);
                float4 cb1_m3 : packoffset(c3);
            };
            cbuffer cb2_buf : register(b2)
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
            cbuffer cb3_buf : register(b3)
            {
                float4 cb3_m0 : packoffset(c0);
                float2 cb3_m1 : packoffset(c1);
                uint2 cb3_m2 : packoffset(c1.z);
            };
            SamplerState s0 : register(s0);
            Texture2D<float4> t0 : register(t0);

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
                precise float4 gl_Position : SV_Position;
            };

            void vert_main()
            {
                precise float _55 = _vs_POSITION.x * cb3_m1.x;
                precise float _56 = _vs_POSITION.y * cb3_m1.y;
                precise float _65 = _56 * cb1_m1.x;
                precise float _66 = _56 * cb1_m1.y;
                precise float _67 = _56 * cb1_m1.z;
                precise float _68 = _56 * cb1_m1.w;
                precise float _75 = mad(cb1_m0.x, _55, _65);
                precise float _77 = mad(cb1_m0.y, _55, _66);
                precise float _78 = mad(cb1_m0.z, _55, _67);
                precise float _79 = mad(cb1_m0.w, _55, _68);
                precise float _88 = mad(cb1_m2.x, _vs_POSITION.z, _75);
                precise float _89 = mad(cb1_m2.y, _vs_POSITION.z, _77);
                precise float _90 = mad(cb1_m2.z, _vs_POSITION.z, _78);
                precise float _91 = mad(cb1_m2.w, _vs_POSITION.z, _79);
                precise float _98 = _88 + cb1_m3.x;
                precise float _99 = _89 + cb1_m3.y;
```

### Sample 3 — Old Unity 5.x (`5.5.6f1/android`, GLES 3.0): `Sprites/Default` (124 total lines)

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
                float4 in_POSITION0 : TEXCOORD0;
                float4 in_COLOR0 : TEXCOORD1;
                float2 in_TEXCOORD0 : TEXCOORD2;
            };

            struct VertexOutput
            {
                float4 vs_COLOR0 : TEXCOORD0;
                float2 vs_TEXCOORD0 : TEXCOORD1;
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
                float4 vs_COLOR0 : TEXCOORD0;
                float2 vs_TEXCOORD0 : TEXCOORD1;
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

## 4. Open Problems

1. **Vulkan / Linux `Legacy Shaders/VertexLit/ShadowCaster` (`X3004: undeclared identifier '_36'`):** 1/140 pass failure in Item 6 (`Spirv = 124/125`).
2. **Unity `5.5.6f1/android` GLES 3.0 fragment failures:** 124/192 fragment stages failed `glslangValidator` (likely legacy GLES 3.0 syntax/extension difference vs `2022.3`; queued for Stage 5d).
3. **Stereo & SM 6.1+ multiview:** `GL_AMD_vertex_shader_layer` (`Hidden/VR/BlitFromTex2DToTexArraySlice`) and SM 6.1+ `ViewIndex` / `SV_ViewID`.
4. **GLES 2.0 (`#version 100`):** Explicitly flagged unsupported (11,809 programs counted across template builds); syntax lowering queued for Stage 5d.
5. **Unmatched referenced parameters (Stage 5b):** `169x offset_not_in_unity_cb_table`, `47x slot_absent_in_unity_cb_bindings`, `21x implicit_or_shared_sampler_no_tex_link`.
6. **Multi-variant dispatch (Stage 5c):** Currently only the default keyword set per pass is emitted; `multi_compile` pragmas remain commented out.
7. **Unity Editor import validation (Stage 5d):** Not yet tested inside the Unity Editor itself.
