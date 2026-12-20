# External References (Read-Only Analysis)

> **License warning:** `Ruri.ShaderDecompiler` is licensed under **GNU Affero General Public License v3 (AGPL-3.0)**. This document summarizes its architecture and ideas in our own words from read-only inspection only. **No code, class structures, or comments may be copied or translated into ShaderRipper.** No builds or binaries were executed.

---

## 1. `Ruri.ShaderDecompiler-main.zip`

- **Location:** Extracted read-only to `../Ruri.ShaderDecompiler-main` (original zip kept intact next to the repo).
- **Language & Structure:** C# / .NET library and CLI (`Ruri.ShaderDecompiler.csproj`, `Program.cs`, `ShaderDecompiler.cs`) organized into `Binding/`, `Cli/`, `Pipeline/` (`Frontend/`, `Backend/`, `Naming/`, `Native/`, `Batching/`, `Diagnostics/`), `Spirv/` (`Analysis/`, `ConstantBuffers/`, `Interstage/`, `ScalarLayout/`, `SymbolInjection/`), `Symbols/`, and `Unity/` (`ShaderLab/`, `Smolv/`).
  - Refs: `Ruri.ShaderDecompiler-main/README.md:1-70`, `CLAUDE.md:1-10`, `Pipeline/DecompilePipeline.cs:14-98`.
- **License:** **AGPL-3.0** (`Ruri.ShaderDecompiler-main/LICENSE`, 34,523 bytes). Strong copyleft (network-use trigger). **Ideas only â€” do not copy code.**

### DXBC â†’ SPIR-V When Unity Strips `RDEF`
- Routes all compiled inputs (DXBC, DXIL, SPIR-V) into a single SPIR-V intermediate representation (`Pipeline/Frontend/SpirvFrontend.cs:19-75`).
- Format detection checks for DXIL/ILDB/ILDN chunks inside a DXBC container first so SM 6.x blobs are not mistakenly sent through legacy DXBC paths (`Pipeline/Frontend/ShaderBinaryFormatDetector.cs:14-94`).
- Calls **Hans-Kristian Arntzen's `dxil-spirv`** C shared library (`dxil-spirv-c-shared.dll`) in-process via P/Invoke rather than spawning a CLI process (`Pipeline/Native/DxilSpirvLibrary.cs:6-76`). It uses static `[UnmanagedCallersOnly]` callbacks to remap SRV/UAV descriptors as SSBOs (`--ssbo-srv --ssbo-uav` equivalents) and pins input bytes in place (`DxilSpirvLibrary.cs:13-23`).
- Reads the DXBC `ISGN` chunk alongside conversion because translation discards semantic names and leaves only numeric locations (`SpirvFrontend.cs:15-17`, `74`).

### Injecting Unity Names into SPIR-V
- Pipeline runs in explicit stages: frontend â†’ scalar-layout vectorization (`ScalarBlockVectorizer`) â†’ interstage slot assignment â†’ constant buffer structuring (`ConstantBufferStructurer`) â†’ host symbol binders (`IModuleSymbolBinder`) â†’ debug-name injection (`DebugNameInjector`) â†’ SPIRV-Cross emission (`Pipeline/DecompilePipeline.cs:58-82`).
- Constant buffer structuring converts opaque flat `float4 _m0[N]` arrays back into typed, named struct blocks across a 10-stage schedule (`module-shape-scan`, `aliased-binding-merge`, `symbol-buffer-match`, `block-layout`, `member-type`, `access-admission`, `block-type-emit`, `access-retarget`, `component-read-lowering`, `dead-access-prune`), halting all-or-nothing if no buffer matches or rewrites cannot be safely admitted (`Spirv/ConstantBuffers/ConstantBufferStructurer.cs:30-101`).
- Name injection **deletes** existing machine-generated `OpName` / `OpMemberName` instructions before inserting recovered names at the end of the contiguous `OpSource..OpExtension` debug block, preventing the emitter's uniquifier from preferring old placeholder names (`Spirv/SymbolInjection/DebugNameInjector.cs:12-119`).
- Unrecovered fields are never guessed; they are labeled explicitly via centralized markers (`Stripped_<byteOffset>`, `Unstructured`, `Unmapped`) (`CLAUDE.md:2-3`).

### "Variant Dispatcher HLSL"
- Unity compiles each keyword permutation Ã— stage into a separate bytecode blob, whereas ShaderLab expects a single `.shader` source file (`Unity/ShaderLab/VariantChainWriter.cs:3-10`).
- `VariantChainWriter` wraps every variant body in two preprocessor guard layers (`VariantChainWriter.cs:12-21`):
  1. **Outer stage guard:** `#ifdef SHADER_STAGE_*` (requires `#include "HLSLSupport.cginc"` so Unity defines the macros inside plain `HLSLPROGRAM` blocks, `VariantChainWriter.cs:41-46`).
  2. **Inner permutation chain:** `#if / #elif / #else` ending unconditionally in `#else` (never a bare `#endif`) so every permutation reaches a body instead of failing with *"Did not find shader kernel 'main'"* (`VariantChainWriter.cs:16-21`).
- For shaders with many variants, `ShaderLabWriter.WriteSplit` writes per-variant `.hlsl` files into a sibling folder and `#include`s them to avoid stalling Unity editor imports (`Unity/ShaderLab/ShaderLabWriter.cs:28-44`).
- Declares individual `#pragma multi_compile_local _ <KEYWORD>` lines per keyword (rather than bundling independent toggles together) and resolves keyword indices using either shader-level names or pre-2021.2 pass-level `m_NameIndices` (`VariantChainWriter.cs:62-67`, `88-105`).

### Readability Measures & Ideas
- Main readability lever is constant-buffer structuring (turning flat `cb0_m#` arrays back into typed, named struct members) plus replacing SPIRV-Cross debug names cleanly (`ConstantBufferStructurer.cs:7-12`, `DebugNameInjector.cs:12-25`).
- Both `README.md:25` and `CLAUDE.md:9` note an **unimplemented TODO**: recompiling SPIRV-Cross HLSL to DXBC to optimize instruction count and decompiling back for higher readability.
- Also notes setting a minimum emit shader model floor (`MinimumEmitShaderModel = 67`) when emitting via SPIRV-Cross so backend intrinsic gates do not reject valid operations (`DecompilePipeline.cs:32-41`).

### Pitfalls & Limits Noted
- Unity's compiler path in `VariantChainWriter` emits `#pragma target 5.0` and `#pragma use_dxc` because SM 5.1+ register spaces / templated buffer loads fail the legacy FXC path (`VariantChainWriter.cs:35-39`).
- `DecompilePipeline` is **not** thread-safe (one instance per worker thread; binders are called concurrently) (`DecompilePipeline.cs:26-28`, `CLAUDE.md:7`).
- Editing `PackageReference` versions requires deleting `obj/` and `bin/` before rebuilding, or `dxil_spv_parse_dxil_blob` fails with `(-4)` (`CLAUDE.md:6`).
- Engine-internal metadata stripping puts hard limits on recovering stripped names unless backed by cooked bytes or exact-hash metadata dumps (`CLAUDE.md:2-5`).
- Provides `--debug-dump` writing `.01.after-frontend`, `.02.after-structuring`, and `.03.after-symbol-injection` `.spv` snapshots for isolating which stage failed (`CLAUDE.md:8`).

---

## 2. `Ruri.RipperHook-main.zip`

- **Status:** **Not found** next to the `ShaderRipper/` repository (`<workspace>\Ruri.RipperHook-main.zip` does not exist). Only `Ruri.ShaderDecompiler-main.zip` was present.
