# ShaderRipper Stage 5 Backlog

Updated after Stage 5a completion (`docs/Stage5aReport.md`).

## Stage 5b — Name Restoration & Readability Modes
1. **Apply retained `ShaderProgramParameters` (Item 5 / Stage 5a Item 7):**
   - Rename matched `cb#` cbuffers, `(slot, byteOffset)` members (referenced coverage: **324/551 = 58.8%**), `t#` textures (**72/84 = 85.7%**), and `s#` samplers (**49/70 = 70.0%**) while preserving `packoffset` layouts.
   - **Never** rename, flatten, or merge `UnityPerMaterial` or `UnityPerDraw` cbuffers in SRP/URP/HDRP/ShaderGraph shaders (SRP Batcher safety).
   - Gate uniform/built-in renaming rules by `ParsedShader.Classification.Origin`.
   - Collapse or clearly label unreferenced `uint4 cb#_m*` padding rows honestly (never invent names).
   - Investigate the remaining `169x offset_not_in_unity_cb_table`, `47x slot_absent_in_unity_cb_bindings`, and `21x implicit_or_shared_sampler_no_tex_link` cases from Stage 5a Item 7.
2. **Configurable readability modes:**
   - Wire `HlslReadabilityTransforms` into export/UI as opt-in options:
     - `strip_precise` (with explicit ULP/FMA caveat in UI and comment header).
     - Conservative single-use temporary inlining with a configurable **max expression nesting depth cap** (default ~4–5) so readability improves without deeply nested one-liners.
   - Keep `HlslMacroRefolder` opt-in and exact-match only.
3. **Rare `ParameterBlob` layouts:** Extend `ParameterBlob` parsing only when empirically verified against real samples with non-zero header words `8..23`, `structCount > 0`, or binding kinds other than `0`/`1`.

## Stage 5c — Variant Dispatch by Keyword
1. **Uncomment & wire keyword pragmas:** Replace the commented `// #pragma multi_compile ...` lines emitted by `HlslStageAssembler` with real pragmas once all corresponding variants are emitted.
2. **Keyword dispatch emission:** Generate `#if/#elif/#else` chains (ending in `#else`) per stage/keyword combination inside each pass, or optional split `.hlsl` include files for shaders with large variant counts (and consider a `#ifdef SHADER_STAGE_*` dispatcher layout).
3. **Variant merging:** Deduplicate identical converted variant bodies by `ProgramHash` across keywords so redundant variants collapse cleanly.

## Stage 5d — Unity Import Validation & Compatibility
1. **Unity Editor import validation:** Re-import exported `.shader` files into matching installed Unity Editors (`2020.3`, `2022.3`, `6000.x`) and capture real Unity shader compiler errors/warnings (beyond standalone `fxc`).
2. **GLES 2.0 (`#version 100`) translation:** 11,809 programs counted across template builds; add syntax lowering (`attribute`/`varying`/`gl_FragColor`/`texture2D`) before `glslangValidator -G`.
3. **Unity `5.5.6f1` GLES 3.0 fragment failures:** Investigate and fix the 124/192 fragment `glslangValidator` failures observed in Stage 5a Item 6.
4. **Stereo & SM 6.1+ multiview:** Decide handling for `GL_AMD_vertex_shader_layer` (stereo extension in Android/Linux GLES/GLSL) and SM 6.1+ `ViewIndex` / `SV_ViewID`.
5. **Minor open fixes:**
   - Vulkan/Linux `Legacy Shaders/VertexLit/ShadowCaster`: `X3004: undeclared identifier '_36'` (1/140 pass failure in Stage 5a Item 6).
   - `XROcclusionMesh` output semantic split (`SV_RenderTargetArrayIndex` split across `r0.g` + `TEXCOORD:1@r0.r` on recompile).
   - Unknown binary wrapper bytes: continue logging DXBC (`1..37`), Vulkan (`20..175`), and Metal binary headers without guessing field names.
