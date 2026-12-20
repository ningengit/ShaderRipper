# ShaderRipper Stage 5 Backlog

Updated after Stage 5b completion (`docs/Stage5bReport.md`).

## Completed in Stage 5b
- **Full-denominator reporting** (`Stage5aRunner`, `Stage5bRunner`, reports).
- **Non-DXBC semantic restoration** (`HlslNonDxbcSemanticRestorer`, `HlslStructSemanticParser`, two-pass duplicate-semantic guard, `// semantics unresolved` comments): `Glsl` **666/666 (100.0%)** in/out, `Gles` **272/272 (100.0%)** in / **264/272 (97.1%)** out, `Spirv` **85/666 (12.8%)** in / **418/666 (62.8%)** out (1,189 unresolved honestly flagged).
- **DXBC name restoration** (`DxbcNameRestorer`, `fxc` RDEF mechanically verified: **60/60** and **542/542** OK, **100.0%** cbuffer/texture/sampler match, **72/174 = 41.4%** and **782/1,756 = 44.5%** exact used member offset+size match).
- **Readability modes** (`Off` / `Conservative` [default] / `Readable` w/ `maxExpressionDepth=4`, **0** `fxc` regressions across 60 DXBC).
- **Stage 5a bug fixes:** `Legacy Shaders/VertexLit/ShadowCaster` (`X3004: undeclared identifier '_36'`) fixed via spec-constant hoisting; all 124 `5.5.6f1/android` GLES fragment failures fixed via missing `precision highp float;` insertion (`68/192 -> 192/192`); `DXDecompiler` `EnumExtensions` concurrency bug fixed (`ConcurrentDictionary`).

---

## Stage 5c — Variant Dispatch by Keyword
1. **Uncomment & wire keyword pragmas:** Replace the commented `// #pragma multi_compile ...` lines emitted by `HlslStageAssembler` with real pragmas once all corresponding variants are emitted.
2. **Keyword dispatch emission:** Generate `#if/#elif/#else` chains (ending in `#else`) per stage/keyword combination inside each pass, or optional split `.hlsl` include files for shaders with large variant counts (consider a `#ifdef SHADER_STAGE_*` dispatcher layout).
3. **Variant merging:** Deduplicate identical converted variant bodies by `ProgramHash` across keywords so redundant variants collapse cleanly.
4. **Cross-stage loose-global naming consistency:** Verify `$Globals` loose uniform names and padding stay consistent when dispatching multiple variants per pass.

## Stage 5d — Unity Import Validation & Compatibility
1. **Unity Editor import validation:** Re-import exported `.shader` files into matching installed Unity Editors (`2020.3`, `2022.3`, `6000.x`) and capture real Unity shader compiler errors/warnings (beyond standalone `fxc`).
2. **GLES 2.0 (`#version 100`) translation:** 4 passes in `2022.3.62f3/android` (11,809 programs counted across template builds); add syntax lowering (`attribute`/`varying`/`gl_FragColor`/`texture2D`) before `glslangValidator -G`.
3. **Stereo & SM 6.1+ multiview:** Decide handling for `GL_AMD_vertex_shader_layer` (2 Android + 1 Linux partial fallbacks in `Hidden/VR/BlitFromTex2DToTexArraySlice`) and SM 6.1+ `ViewIndex` / `SV_ViewID`.
4. **Cross-backend semantic enrichment for stripped SPIR-V:** Optionally borrow semantic names from sibling DXBC/GLSL variants when present on the same shader pass to reduce the 1,189 unresolved `Spirv` fields.
5. **Remaining DXBC name restoration gaps:**
   - Sub-register splits (13) and matrix interior offsets (28) kept generic with comments; consider safe swizzle/row extraction only where provably equivalent.
   - `129` `trulyAbsent` `$Globals` entries and unlinked `SamplerFlags` (`0x0`/`0x54`/`0x55`) — never guess names.
   - Rare `ParameterBlob` layouts (non-zero header words `8..23`, `structCount > 0`, binding kinds other than `0`/`1`).
   - Keep `HlslMacroRefolder` opt-in and exact-match only.
6. **Minor open items:**
   - `XROcclusionMesh` output semantic split (`SV_RenderTargetArrayIndex` split across `r0.g` + `TEXCOORD:1@r0.r` on recompile).
   - Unknown binary wrapper bytes: continue logging DXBC (`1..37`), Vulkan (`20..175`), and Metal binary headers without guessing field names.
   - Review `Tmds.DBus.Protocol 0.20.0` (`NU1903`) upgrade path with Avalonia.
