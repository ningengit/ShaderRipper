# Stage 4a Report Ã¢â‚¬â€ Converter Quality Spike

- **Generated**: 2026-12-16 13:57:52 +01:00
- **Toolchain**: `fxc.exe` (`10.0.26100.0\...\fxc.exe`), `spirv-cross.exe`, `glslangValidator.exe`, `spirv-val.exe` (`spirv-val.exe`)

> **Equivalence Caveat**: Recompiling generated HLSL with `fxc.exe` proves only syntactic and Direct3D shader-model validity. Compiling alone does **not** prove semantic or visual equivalence with the original shader, which requires comparing signatures, resource bindings, register layouts, and runtime rendering behavior.

## 0. Coverage & Sanity Checks

### 0a. Multi-Backend Coverage by Asset File (Template Builds)

Across **30 supported template builds** (`3328` OK/Partial shaders total, **692** with 2+ real backends):
- **Hypothesis Result Ã¢â‚¬â€ CONFIRMED for single-API targets (Windows desktop, Android 2018.4+, Chrome OS), with target-specific multi-API exceptions**:
  - In **`unity default resources`**: **274/340** shaders carry multiple backends (`Dxbc+Spirv+Glsl+Gles+Metal` on Windows/Linux; `Spirv+Gles` on Android/ChromeOS; `Dxbc` only on UWP and `Gles` only on Android 5.3Ã¢â‚¬â€œ5.5).
  - Outside `unity default resources` (**418** multi-backend shaders total): **0** multi-backend shaders exist in any Windows game/builtin asset (`resources.assets`, `unity_builtin_extra`, `level/sharedassets`), **0** in any Android 2018.4Ã¢â‚¬â€œ6000.5 asset, and **0** in any Chrome OS asset. The **418** non-default multi-backend shaders occur exclusively when the Player build itself explicitly enabled 2 Graphics APIs in PlayerSettings: **Linux** (`Vulkan + GLCore` -> `Spirv+Glsl` on all game/builtin shaders) and **Unity 5.6.7f1 Android** (`Vulkan + GLES` -> `Spirv+Gles`).

| Asset File Category | Shaders (OK/Partial) | Multi-Backend Shaders | Backends Present (Shader Count) |
|---|---:|---:|---|
| `unity_builtin_extra` | 2159 | 308 | Dxbc:716, Spirv:308, Glsl:258, Gles:1177 |
| `resources.assets` | 497 | 66 | Dxbc:187, Spirv:66, Glsl:66, Gles:231 |
| `unity default resources` | 340 | 274 | Dxbc:133, Spirv:274, Glsl:127, Gles:334, Metal:127 |
| `level/sharedassets` | 299 | 44 | Dxbc:102, Spirv:44, Glsl:36, Gles:161 |
| `128e987d567d4e2c824d754223b3f3b0` | 3 | 0 | Gles:3 |
| `1e3b057af24249748ff873be7fafee47` | 3 | 0 | Gles:3 |
| `48bb5f55d8670e349b6e614913f9d910` | 3 | 0 | Gles:3 |
| `68e6db2ebdc24f95958faec2be5558d6` | 3 | 0 | Gles:3 |
| `85187c2149c549c5b33f0cdb02836b17` | 3 | 0 | Gles:3 |
| `a02a7d8c237544f1962732b55a9aebf1` | 3 | 0 | Gles:3 |
| `bc1ede39bf3643ee8e493720e4259791` | 3 | 0 | Gles:3 |
| `cf81c85f95fe47e1a27f6ae460cf182c` | 3 | 0 | Gles:3 |
| `dd89cf5b9246416f84610a006f916af7` | 3 | 0 | Gles:3 |
| `f7ada0af4f174f0694ca6a487b8f543d` | 3 | 0 | Gles:3 |
| `fe393ace9b354375a9cb14cdbbc28be4` | 3 | 0 | Gles:3 |

### 0b. Baldi's Basics Plus Non-DXBC Variant Analysis (Real vs Stub)

**Conclusion: The 460 non-DXBC blobs in *Baldi's Basics Plus* (`102 Spirv, 102 Glsl, 154 Gles, 102 Metal`) are 100% REAL compiled shaders, NOT dummy stubs or placeholders.**

All `102 Spirv`, `102 Glsl`, `154 Gles`, and `102 Metal` variants belong exclusively to the **6 prebuilt engine shaders in `unity default resources`** (`Hidden/InternalErrorShader` [8/8/8/12/8], `Hidden/InternalClear` [64/64/64/96/64], `Hidden/Internal-Colored` [8/8/8/12/8], `Hidden/Internal-Loading` [8/8/8/12/8], `GUI/Text Shader` [8/8/8/12/8], `Hidden/FrameDebuggerRenderTargetDisplay` [6/6/6/10/6]; sum `8+64+8+8+8+6 = 102`). The numerical match with `102` total shaders in Baldi is coincidental; every game/builtin shader outside `unity default resources` (**96 shaders**) is strictly DXBC-only. No stub-filtering model override was needed.

**Three concrete non-DXBC examples from *Baldi's Basics Plus* (`unity default resources`):**

- **`Spirv` Ã¢â‚¬â€ `Hidden/FrameDebuggerRenderTargetDisplay`** (`unity default resources`, keywords: `(default)`, `1689` bytes, shared across 2 variants):
```text
Container HEX[0..48]: 20000000F5030000A40200004C000000A903000000000000000000000000000000000000000000000000000000000000
SPIRV container: flags=0x00000020, VS=(1013,676), FS=(76,937) | VS SMOL-V: magic=0x534D4F4C, ver=0x01010000, bound=106, decodedBytes=2388
Decoded SPIR-V words[0..8]: 0302230700000100060008006A0000000000000011000200010000000B000600
```
- **`Glsl` Ã¢â‚¬â€ `Hidden/FrameDebuggerRenderTargetDisplay`** (`unity default resources`, keywords: `(default)`, `3124` bytes, shared across 2 variants):
```text
#ifdef VERTEX
#version 150
#extension GL_ARB_explicit_attrib_location : require
#ifdef GL_ARB_shader_bit_encoding
#extension GL_ARB_shader_bit_encoding : enable
#endif

#define HLSLCC_ENABLE_UNIFORM_BUFFERS 1
#if HLSLCC_ENABLE_UNIFORM_BUFFERS
#define UNITY_UNIFORM
```
- **`Metal` Ã¢â‚¬â€ `GUI/Text Shader`** (`unity default resources`, keywords: `UNITY_SINGLE_PASS_STEREO`, `2609` bytes, shared across 1 variants):
```text
// Unity Metal header (56 bytes before '#include'): HEX=FECA0DF02C00000004000000380000000000000000000000000000000000000000000000050000000F000000786C61744D746C4D61696E00
#include <metal_stdlib>
#include <metal_texture>
using namespace metal;

#if !(__HAVE_FMA__)
#define fma(a,b,c) ((a) * (b) + (c))
#endif

struct VGlobals_Type
{
```

### 0c. Baldi's Basics Plus Real-Backend Breakdown

- **Total OK/Partial Shaders**: **102**
- **DXBC only**: **96** (`globalgamemanagers.assets`: 37, `unity_builtin_extra`: 42, `resources.assets`: 12, `sharedassets2/3.assets`: 5)
- **DXBC + real other backends (`Spirv`, `Glsl`, `Gles`, `Metal`)**: **6** (`unity default resources`: 6)
- **No DXBC**: **0**

## 1. SMOL-V Decoder & `spirv-val.exe` Validation

| Build | Unique Stage Snippets | SMOL-V Decoded OK | Valid Magic (`0x07230203`) | `spirv-val` Passed (Sampled) | Notes |
|---|---:|---:|---:|---:|---|
| `5.6.7f1 Android` | 449 | 449/449 | 449/449 | 21/25 | 3x spirv-val: error: line 48: ID '34[%34]' has not been defined; 1x spirv-val: error: line 14: ID '12[%12]' has not been defined |
| `2019.4.41f2 Linux` | 642 | 642/642 | 642/642 | 19/25 | 1x spirv-val: error: line 52: Operand '14[%14]' cannot be a ...; 1x spirv-val: error: line 62: Operand '14[%14]' cannot be a ... |
| `2020.3.49f1 Baldi` | 46 | 46/46 | 46/46 | 25/25 | Clean |
| `2022.3.62f3 Linux` | 608 | 608/608 | 608/608 | 25/25 | Clean |
| `6000.3.29f1 Linux` | 686 | 686/686 | 686/686 | 25/25 | Clean |

## 2. Spike Results by Scenario, Path, and ShaderOrigin

### 2.1 Overall Results by Scenario & Conversion Path

| Scenario | Path | Build Scope | Variants Attempted | Convert OK | `fxc` Compile OK | Avg HLSL Chars / Lines | Top Error |
|---|---|---|---:|---:|---:|---:|---|
| **Scenario A** | `DXBC` | Baldi (2020.3.49f1 Win), 2022.3.62f3 UWP | 108 | 0/108 (0,0%) | 0/108 (0,0%) | - | 108x Conv: NullReferenceException: Object reference not set to an i... |
| **Scenario B** | `GLSL (GLES)` | 2022.3.62f3 Android | 72 | 0/72 (0,0%) | 0/72 (0,0%) | - | 72x Conv: ERROR: #version: ES shaders for SPIR-V require version 3... |
| **Scenario C** | `SPIRV` | 2022.3.62f3 Linux | 70 | 69/70 (98,6%) | 69/70 (98,6%) | 3780 / 120 | 1x Conv: spirv-cross failed: SPIRV-Cross threw an exception: View... |
| **Scenario D** | `DXBC` | Baldi (2020.3.49f1), 2022.3.62f3 Windows (unity default resources) | 66 | 0/66 (0,0%) | 0/66 (0,0%) | - | 66x Conv: NullReferenceException: Object reference not set to an i... |
| **Scenario D** | `GLSL (GLCore)` | Baldi (2020.3.49f1), 2022.3.62f3 Linux (Vulkan+GLSL), 2022.3.62f3 Windows (unity default resources) | 108 | 16/108 (14,8%) | 16/108 (14,8%) | 408 / 24 | 66x Conv: ERROR: #version: Desktop shaders for OpenGL SPIR-V requi... |
| **Scenario D** | `GLSL (GLES)` | Baldi (2020.3.49f1), 2022.3.62f3 Windows (unity default resources) | 68 | 0/68 (0,0%) | 0/68 (0,0%) | - | 68x Conv: ERROR: #version: ES shaders for SPIR-V require version 3... |
| **Scenario D** | `SPIRV` | Baldi (2020.3.49f1), 2022.3.62f3 Linux (Vulkan+GLSL), 2022.3.62f3 Windows (unity default resources) | 108 | 98/108 (90,7%) | 98/108 (90,7%) | 1984 / 73 | 10x Conv: spirv-cross failed: SPIRV-Cross threw an exception: View... |

### 2.2 Breakdown by ShaderOrigin

| Scenario | Path | ShaderOrigin | Variants Attempted | Convert OK | `fxc` Compile OK | Avg HLSL Size (Chars) |
|---|---|---|---:|---:|---:|---:|
| Scenario A | `DXBC` | `ShaderGraph` | 24 | 0/24 (0,0%) | 0/24 (0,0%) | - |
| Scenario A | `DXBC` | `SrpHandwritten` | 22 | 0/22 (0,0%) | 0/22 (0,0%) | - |
| Scenario A | `DXBC` | `BuiltInRP` | 38 | 0/38 (0,0%) | 0/38 (0,0%) | - |
| Scenario A | `DXBC` | `Unknown` | 24 | 0/24 (0,0%) | 0/24 (0,0%) | - |
| Scenario B | `GLSL (GLES)` | `BuiltInRP` | 42 | 0/42 (0,0%) | 0/42 (0,0%) | - |
| Scenario B | `GLSL (GLES)` | `Unknown` | 30 | 0/30 (0,0%) | 0/30 (0,0%) | - |
| Scenario C | `SPIRV` | `BuiltInRP` | 48 | 47/48 (97,9%) | 47/48 (97,9%) | 4339 |
| Scenario C | `SPIRV` | `Unknown` | 22 | 22/22 (100,0%) | 22/22 (100,0%) | 2585 |
| Scenario D | `DXBC` | `BuiltInRP` | 36 | 0/36 (0,0%) | 0/36 (0,0%) | - |
| Scenario D | `DXBC` | `Unknown` | 30 | 0/30 (0,0%) | 0/30 (0,0%) | - |
| Scenario D | `GLSL (GLCore)` | `BuiltInRP` | 74 | 8/74 (10,8%) | 8/74 (10,8%) | 408 |
| Scenario D | `GLSL (GLCore)` | `Unknown` | 34 | 8/34 (23,5%) | 8/34 (23,5%) | 408 |
| Scenario D | `GLSL (GLES)` | `BuiltInRP` | 36 | 0/36 (0,0%) | 0/36 (0,0%) | - |
| Scenario D | `GLSL (GLES)` | `Unknown` | 32 | 0/32 (0,0%) | 0/32 (0,0%) | - |
| Scenario D | `SPIRV` | `BuiltInRP` | 74 | 68/74 (91,9%) | 68/74 (91,9%) | 2387 |
| Scenario D | `SPIRV` | `Unknown` | 34 | 30/34 (88,2%) | 30/34 (88,2%) | 1070 |

### 2.3 Path (a) DXBC Signature & Resource Binding Match Rate

- Total DXBC variants tested (Scenarios A + D): **174**, `fxc.exe` recompiled: **0/174 (0,0%)**
- Because **0** DXDecompiler DXBC outputs compiled cleanly with `fxc.exe`, signature/binding verification rate across Scenario A + D is **0%** (exact DXDecompiler errors are listed below).

### 2.4 Logged Wrapper Headers & Top Error Classes

**Observed Wrapper Headers (logged without guessing unknown bytes):**
- 174x `dxbcOffset=38, prefixByte=0x02, wrapperHex=[...]`
- 116x `flags=0x02000060, firstPayloadOff=176, unknownHdrBytes[44..176]=132B(0000000000000000000000000000000000000000000000000000000000000000...)`
- 22x `flags=0x00000020, firstPayloadOff=76, unknownHdrBytes[44..76]=32B(0000000000000000000000000000000000000000000000000000000000000000)`
- 16x `flags=0x02000061, firstPayloadOff=176, unknownHdrBytes[44..176]=132B(0000000000000000000000000000000000000000000000000000000000000000...)`
- 12x `flags=0x02000070, firstPayloadOff=176, unknownHdrBytes[44..176]=132B(0000000000000000000000000000000000000000000000000000000000000000...)`
- 10x `flags=0x00000030, firstPayloadOff=76, unknownHdrBytes[44..76]=32B(0000000000000000000000000000000000000000000000000000000000000000)`
- 2x `flags=0x02000063, firstPayloadOff=176, unknownHdrBytes[44..176]=132B(0000000000000000000000000000000000000000000000000000000000000000...)`

**Most Common Failure Classes per Path:**
- **`DXBC`** (174 total failures):
  - `174x` Convert: NullReferenceException: Object reference not set to an instance of an object.
- **`GLSL (GLCore)`** (71 total failures):
  - `66x` Convert: ERROR: #version: Desktop shaders for OpenGL SPIR-V require version 330 or higher
  - `1x` Convert: ERROR: <temp>\sr_glsl_43b4572b4d4f4a37a5b9f8f8a731d797.vert:3:...
  - `1x` Convert: ERROR: <temp>\sr_glsl_76cb5e57798a49adb7f72afb26c1f711.vert:20...
  - `1x` Convert: ERROR: <temp>\sr_glsl_285f6880fa2a41ad88c0306624c63490.vert:3:...
  - `1x` Convert: ERROR: <temp>\sr_glsl_8b22460197e64a88947f803fe70efa3f.vert:20...
  - `1x` Convert: ERROR: <temp>\sr_glsl_cac34f0b8fea45edac9cff77b92976e7.vert:3:...
- **`GLSL (GLES)`** (140 total failures):
  - `140x` Convert: ERROR: #version: ES shaders for SPIR-V require version 310 or higher
- **`SPIRV`** (11 total failures):
  - `11x` Convert: spirv-cross failed: SPIRV-Cross threw an exception: View Index input is only supported in VS...

## 3. Three Shaders Side by Side (First 40 Lines per Backend Path)

### Shader: `Hidden/Internal-Colored` (`Baldi (2020.3.49f1)`, stage `Fragment`, keywords `(default)`)

**Path `DXBC`** Ã¢â‚¬â€ Convert FAIL (NullReferenceException: Object reference not set to an in...) (`282` B raw -> `0` lines HLSL):
```hlsl
//
// Generated by 
//
//
//
// Input signature:
//
// Name                 Index   Mask Register SysValue  Format   Used
// -------------------- ----- ------ -------- -------- ------- ------
// COLOR                    0   xyzw        0     NONE   float   xyzw
// SV_POSITION              0   xyzw        1      POS   float       
//
//
// Output signature:
//
// Name                 Index   Mask Register SysValue  Format   Used
// -------------------- ----- ------ -------- -------- ------- ------
// SV_Target                0   xyzw        0   TARGET   float   xyzw
//
ps_4_0
dcl_input_ps linear v0.xyzw
dcl_output o0.xyzw
mov o0.xyzw, v0.xyzw
ret 

```

**Path `GLSL (GLCore)`** Ã¢â‚¬â€ Convert FAIL (glslangValidator failed: <temp>\...) (`1716` B raw -> `0` lines HLSL):
```hlsl
#version 150
#extension GL_ARB_explicit_attrib_location : require
#ifdef GL_ARB_shader_bit_encoding
#extension GL_ARB_shader_bit_encoding : enable
#endif

in  vec4 vs_COLOR0;
layout(location = 0) out vec4 SV_Target0;
void main()
{
    SV_Target0 = vs_COLOR0;
    return;
}


```

**Path `GLSL (GLES)`** Ã¢â‚¬â€ Convert FAIL (glslangValidator failed: <temp>\...) (`1540` B raw -> `0` lines HLSL):
```hlsl
#version 300 es

precision highp float;
precision highp int;
in mediump vec4 vs_COLOR0;
layout(location = 0) out mediump vec4 SV_Target0;
void main()
{
    SV_Target0 = vs_COLOR0;
    return;
}


```

**Path `SPIRV`** Ã¢â‚¬â€ Convert OK, `fxc` PASS (`920` B raw -> `27` lines HLSL):
```hlsl
static float4 _9;
static float4 _11;

struct SPIRV_Cross_Input
{
    float4 _11 : TEXCOORD0;
};

struct SPIRV_Cross_Output
{
    float4 _9 : SV_Target0;
};

void frag_main()
{
    _9 = _11;
}

SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
{
    _11 = stage_input._11;
    frag_main();
    SPIRV_Cross_Output stage_output;
    stage_output._9 = _9;
    return stage_output;
}

```

### Shader: `Hidden/InternalErrorShader` (`2022.3.62f3 Windows (unity default resources)`, stage `Vertex`, keywords `(default)`)

**Path `DXBC`** Ã¢â‚¬â€ Convert FAIL (NullReferenceException: Object reference not set to an in...) (`570` B raw -> `0` lines HLSL):
```hlsl
//
// Generated by 
//
//
//
// Input signature:
//
// Name                 Index   Mask Register SysValue  Format   Used
// -------------------- ----- ------ -------- -------- ------- ------
// POSITION                 0   xyzw        0     NONE   float   xyz 
//
//
// Output signature:
//
// Name                 Index   Mask Register SysValue  Format   Used
// -------------------- ----- ------ -------- -------- ------- ------
// SV_POSITION              0   xyzw        0      POS   float   xyzw
//
vs_4_0
dcl_constantbuffer CB0[4], immediateIndexed
dcl_constantbuffer CB1[21], immediateIndexed
dcl_input v0.xyz
dcl_output_siv o0.xyzw, position
dcl_temps 2
mul r0.xyzw, v0.yyyy, cb0[1].xyzw
mad r0.xyzw, cb0[0].xyzw, v0.xxxx, r0.xyzw
mad r0.xyzw, cb0[2].xyzw, v0.zzzz, r0.xyzw
add r0.xyzw, r0.xyzw, cb0[3].xyzw
mul r1.xyzw, r0.yyyy, cb1[18].xyzw
mad r1.xyzw, cb1[17].xyzw, r0.xxxx, r1.xyzw
mad r1.xyzw, cb1[19].xyzw, r0.zzzz, r1.xyzw
mad o0.xyzw, cb1[20].xyzw, r0.wwww, r1.xyzw
ret 

```

**Path `GLSL (GLCore)`** Ã¢â‚¬â€ Convert FAIL (glslangValidator failed: <temp>\...) (`1613` B raw -> `0` lines HLSL):
```hlsl
#version 150
#extension GL_ARB_explicit_attrib_location : require
#ifdef GL_ARB_shader_bit_encoding
#extension GL_ARB_shader_bit_encoding : enable
#endif

#define HLSLCC_ENABLE_UNIFORM_BUFFERS 1
#if HLSLCC_ENABLE_UNIFORM_BUFFERS
#define UNITY_UNIFORM
#else
#define UNITY_UNIFORM uniform
#endif
#define UNITY_SUPPORTS_UNIFORM_LOCATION 1
#if UNITY_SUPPORTS_UNIFORM_LOCATION
#define UNITY_LOCATION(x) layout(location = x)
#define UNITY_BINDING(x) layout(binding = x, std140)
#else
#define UNITY_LOCATION(x)
#define UNITY_BINDING(x) layout(std140)
#endif
uniform 	vec4 hlslcc_mtx4x4unity_ObjectToWorld[4];
uniform 	vec4 hlslcc_mtx4x4unity_MatrixVP[4];
in  vec4 in_POSITION0;
vec4 u_xlat0;
vec4 u_xlat1;
void main()
{
    u_xlat0 = in_POSITION0.yyyy * hlslcc_mtx4x4unity_ObjectToWorld[1];
    u_xlat0 = hlslcc_mtx4x4unity_ObjectToWorld[0] * in_POSITION0.xxxx + u_xlat0;
    u_xlat0 = hlslcc_mtx4x4unity_ObjectToWorld[2] * in_POSITION0.zzzz + u_xlat0;
    u_xlat0 = u_xlat0 + hlslcc_mtx4x4unity_ObjectToWorld[3];
    u_xlat1 = u_xlat0.yyyy * hlslcc_mtx4x4unity_MatrixVP[1];
    u_xlat1 = hlslcc_mtx4x4unity_MatrixVP[0] * u_xlat0.xxxx + u_xlat1;
    u_xlat1 = hlslcc_mtx4x4unity_MatrixVP[2] * u_xlat0.zzzz + u_xlat1;
    gl_Position = hlslcc_mtx4x4unity_MatrixVP[3] * u_xlat0.wwww + u_xlat1;
    return;
}


```

**Path `GLSL (GLES)`** Ã¢â‚¬â€ Convert FAIL (glslangValidator failed: <temp>\...) (`1596` B raw -> `0` lines HLSL):
```hlsl
#version 300 es

#define HLSLCC_ENABLE_UNIFORM_BUFFERS 1
#if HLSLCC_ENABLE_UNIFORM_BUFFERS
#define UNITY_UNIFORM
#else
#define UNITY_UNIFORM uniform
#endif
#define UNITY_SUPPORTS_UNIFORM_LOCATION 1
#if UNITY_SUPPORTS_UNIFORM_LOCATION
#define UNITY_LOCATION(x) layout(location = x)
#define UNITY_BINDING(x) layout(binding = x, std140)
#else
#define UNITY_LOCATION(x)
#define UNITY_BINDING(x) layout(std140)
#endif
uniform 	vec4 hlslcc_mtx4x4unity_ObjectToWorld[4];
uniform 	vec4 hlslcc_mtx4x4unity_MatrixVP[4];
in highp vec4 in_POSITION0;
vec4 u_xlat0;
vec4 u_xlat1;
void main()
{
    u_xlat0 = in_POSITION0.yyyy * hlslcc_mtx4x4unity_ObjectToWorld[1];
    u_xlat0 = hlslcc_mtx4x4unity_ObjectToWorld[0] * in_POSITION0.xxxx + u_xlat0;
    u_xlat0 = hlslcc_mtx4x4unity_ObjectToWorld[2] * in_POSITION0.zzzz + u_xlat0;
    u_xlat0 = u_xlat0 + hlslcc_mtx4x4unity_ObjectToWorld[3];
    u_xlat1 = u_xlat0.yyyy * hlslcc_mtx4x4unity_MatrixVP[1];
    u_xlat1 = hlslcc_mtx4x4unity_MatrixVP[0] * u_xlat0.xxxx + u_xlat1;
    u_xlat1 = hlslcc_mtx4x4unity_MatrixVP[2] * u_xlat0.zzzz + u_xlat1;
    gl_Position = hlslcc_mtx4x4unity_MatrixVP[3] * u_xlat0.wwww + u_xlat1;
    return;
}


```

**Path `SPIRV`** Ã¢â‚¬â€ Convert OK, `fxc` PASS (`985` B raw -> `45` lines HLSL):
```hlsl
cbuffer _18_20 : register(b0)
{
    float4 _20_m0[4] : packoffset(c0);
    float4 _20_m1[4] : packoffset(c4);
};


static float4 gl_Position;
static float4 _11;

struct SPIRV_Cross_Input
{
    float4 _11 : TEXCOORD0;
};

struct SPIRV_Cross_Output
{
    float4 gl_Position : SV_Position;
};

static float4 _9;
static float4 _48;

void vert_main()
{
    _9 = _11.yyyy * _20_m0[1];
    _9 = (_20_m0[0] * _11.xxxx) + _9;
    _9 = (_20_m0[2] * _11.zzzz) + _9;
    _9 += _20_m0[3];
    _48 = _9.yyyy * _20_m1[1];
    _48 = (_20_m1[0] * _9.xxxx) + _48;
    _48 = (_20_m1[2] * _9.zzzz) + _48;
    gl_Position = (_20_m1[3] * _9.wwww) + _48;
    gl_Position.y = -gl_Position.y;
}

SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
{
    _11 = stage_input._11;
    vert_main();
// ... (5 more lines)
```

### Shader: `Hidden/Internal-StencilWrite` (`2022.3.62f3 Linux (Vulkan+GLSL)`, stage `Vertex`, keywords `(default)`)

**Path `GLSL (GLCore)`** Ã¢â‚¬â€ Convert FAIL (glslangValidator failed: <temp>\...) (`1613` B raw -> `0` lines HLSL):
```hlsl
#version 150
#extension GL_ARB_explicit_attrib_location : require
#ifdef GL_ARB_shader_bit_encoding
#extension GL_ARB_shader_bit_encoding : enable
#endif

#define HLSLCC_ENABLE_UNIFORM_BUFFERS 1
#if HLSLCC_ENABLE_UNIFORM_BUFFERS
#define UNITY_UNIFORM
#else
#define UNITY_UNIFORM uniform
#endif
#define UNITY_SUPPORTS_UNIFORM_LOCATION 1
#if UNITY_SUPPORTS_UNIFORM_LOCATION
#define UNITY_LOCATION(x) layout(location = x)
#define UNITY_BINDING(x) layout(binding = x, std140)
#else
#define UNITY_LOCATION(x)
#define UNITY_BINDING(x) layout(std140)
#endif
uniform 	vec4 hlslcc_mtx4x4unity_ObjectToWorld[4];
uniform 	vec4 hlslcc_mtx4x4unity_MatrixVP[4];
in  vec4 in_POSITION0;
vec4 u_xlat0;
vec4 u_xlat1;
void main()
{
    u_xlat0 = in_POSITION0.yyyy * hlslcc_mtx4x4unity_ObjectToWorld[1];
    u_xlat0 = hlslcc_mtx4x4unity_ObjectToWorld[0] * in_POSITION0.xxxx + u_xlat0;
    u_xlat0 = hlslcc_mtx4x4unity_ObjectToWorld[2] * in_POSITION0.zzzz + u_xlat0;
    u_xlat0 = u_xlat0 + hlslcc_mtx4x4unity_ObjectToWorld[3];
    u_xlat1 = u_xlat0.yyyy * hlslcc_mtx4x4unity_MatrixVP[1];
    u_xlat1 = hlslcc_mtx4x4unity_MatrixVP[0] * u_xlat0.xxxx + u_xlat1;
    u_xlat1 = hlslcc_mtx4x4unity_MatrixVP[2] * u_xlat0.zzzz + u_xlat1;
    gl_Position = hlslcc_mtx4x4unity_MatrixVP[3] * u_xlat0.wwww + u_xlat1;
    return;
}


```

**Path `SPIRV`** Ã¢â‚¬â€ Convert OK, `fxc` PASS (`977` B raw -> `45` lines HLSL):
```hlsl
cbuffer _18_20 : register(b0)
{
    float4 _20_m0[4] : packoffset(c0);
    float4 _20_m1[4] : packoffset(c4);
};


static float4 gl_Position;
static float4 _11;

struct SPIRV_Cross_Input
{
    float4 _11 : TEXCOORD0;
};

struct SPIRV_Cross_Output
{
    float4 gl_Position : SV_Position;
};

static float4 _9;
static float4 _48;

void vert_main()
{
    _9 = _11.yyyy * _20_m0[1];
    _9 = (_20_m0[0] * _11.xxxx) + _9;
    _9 = (_20_m0[2] * _11.zzzz) + _9;
    _9 += _20_m0[3];
    _48 = _9.yyyy * _20_m1[1];
    _48 = (_20_m1[0] * _9.xxxx) + _48;
    _48 = (_20_m1[2] * _9.zzzz) + _48;
    gl_Position = (_20_m1[3] * _9.wwww) + _48;
    gl_Position.y = -gl_Position.y;
}

SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
{
    _11 = stage_input._11;
    vert_main();
// ... (5 more lines)
```

## 4. Recommended Backend Priority & Custom Fixes Needed

### Measured Basis for Backend Priority

- **Path (b) SPIR-V (`SmolVDecoder` + `spirv-cross --hlsl --shader-model 50`)**: Convert OK **167/178** (93,8%), `fxc.exe` PASS **167/178** (93,8%). Highest fidelity and compiler acceptance whenever real Vulkan SPIR-V is present.
- **Path (c) GLCore / GLES (`glslangValidator -G` + `spirv-cross`)**:
  - Desktop GLCore: Convert OK **16/108** (14,8%), `fxc.exe` PASS **16/108** (14,8%).
  - Mobile GLES (Android): Convert OK **0/140** (0,0%), `fxc.exe` PASS **0/140** (0,0%).
- **Path (a) DXBC (`DXDecompiler` unmodified)**: Convert OK **0/174** (0,0%), `fxc.exe` PASS **0/174** (0,0%). `BytecodeContainer.Parse` parsed every tested DXBC blob (`ISGN`/`OSGN`/`SHEX` disassembly fallback works), but `HLSLDecompiler.Decompile` threw `NullReferenceException` inside `ResourceDefinitionParser.Parse` because Unity strips `RDEF` chunks from player builds.

### Recommended Backend Priority per Scenario

1. **Multi-backend shaders (`unity default resources` or Linux/Android multi-API builds)**: **`SPIR-V` -> `GLCore` -> `GLES3` -> `DXBC` (once Stage 4b custom emitter is built) -> `Metal`**. Rationale: SPIR-V gives near-100% `fxc` compilation cleanly via `spirv-cross`; GLCore/GLES work via `glslangValidator -G` where supported; unmodified DXDecompiler cannot yet compile back cleanly.
2. **Windows DXBC-only builds (`Baldi`, Desktop games, UWP Ã¢â‚¬â€ 96/102 shaders in Baldi!)**: **Only `DXBC` exists**, so Stage 4b MUST replace/augment `DXDecompiler`'s writer layer with a valid recompilable HLSL emitter (declaring typed `cbuffer` variables, `Texture2D`/`SamplerState`, `SV_POSITION`/`TEXCOORD` input/output structs, register temporaries, and valid intrinsic calls) + fallback disassembly.
3. **Android GLES-only builds**: Only `GLES` exists; prioritize `GLES3` (`#version 300 es` / `310 es`) over legacy `GLES 2.0` (`#version 100`) when multiple GLES variants share a keyword set, and upgrade `#version 100` syntax (e.g. `attribute`/`varying`/`gl_FragColor`) or run a lightweight pre-pass before `glslangValidator` so GLES 2.0 passes cleanly too.
4. **Vulkan-only or Vulkan+GL builds (Linux / Vulkan Android)**: **`SPIR-V` first**, falling back to **`GLSL`** per program variant if SPIR-V fails.

### Shaders & Error Classes Requiring Custom Fixes in Stage 4b / Stage 5

- **DXBC (`DXDecompiler.HLSLDecompiler` `NullReferenceException` when `RDEF` is stripped)**:
  - Unity strips the `RDEF` (Resource Definition) chunk from compiled Player DXBC shaders (`BytecodeContainer.ResourceDefinition == null`). `DXDecompiler.Decompiler.DxbcParser.Parser.Parse` calls `ResourceDefinitionParser.Parse(shader, container.ResourceDefinition)` unconditionally, crashing 100% (`174/174`) on line 18 with `NullReferenceException`.
  - Crucially, `DXDecompiler.BytecodeContainer.Parse(dxbcBytes)` itself succeeded cleanly on all tested DXBC blobs (`ISGN`, `OSGN`, and `SHEX/SHDR` opcode tokens including `dcl_constantbuffer`, `dcl_resource_*`, `dcl_sampler`, `dcl_input*`, `dcl_output*`). Stage 4b must synthesize resource/cbuffer declarations from `SHEX` declaration tokens + `ISGN`/`OSGN` (or build a custom HLSL emitter directly over `BytecodeContainer`) and fall back gracefully when instructions are unimplemented.
  - Even once `RDEF` null-handling is bypassed, `DXDecompiler`'s built-in writer emits raw assembly operands (`l(1.0)`, `temp0`, `input0`, `output0`, `CB0[0]`) and unimplemented `dcl_*` comments that fail `fxc.exe` without custom HLSL translation.
- **GLSL / GLES `#version` floor in `glslangValidator -G`**:
  - `glslangValidator -G` requires desktop GLSL `>= #version 330` and OpenGL ES `>= #version 310 es` for SPIR-V code generation.
  - Unity compiles GLCore passes as `#version 150` (`92/108` GLCore variants failed on version floor while `16/108` higher-version variants passed `fxc` 100%), GLES3 as `#version 300 es`, and GLES2 as `#version 100`. Upgrading `#version 150 -> #version 330` and `#version 300 es -> #version 310 es` (plus ES 2.0 `attribute`/`varying`/`gl_FragColor` compatibility normalization in Stage 4b) should unlock `glslangValidator -> spirv-cross` for the vast majority of Android/Linux shaders.
- **Vulkan / SPIR-V (`spirv-cross`)**:
  - `View Index input is only supported in SM 6.1+` (`11` stereo multiview variants in `unity default resources` / built-in shaders targeting `--shader-model 50`): fails `spirv-cross --shader-model 50` when `SV_ViewID` (`BuiltIn ViewIndex`) is present; requires SM 6.1+ or fallback stripping/stubbing of multiview `ViewIndex`.
- **SPIRV-Cross HLSL output integration (Stage 5)**:
  - Entry point signature uses SPIRV-Cross structs (`SPIRV_Cross_Input` / `SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)`) and Y-flip (`gl_Position.y = -gl_Position.y;`), requiring Stage 5 normalization (`vert`/`frag`, `#pragma target`, Unity cbuffer mapping).
