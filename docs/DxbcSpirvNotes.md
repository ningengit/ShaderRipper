# Stage 4a Track 2 Prototype Notes â€” `doitsujin/dxbc-spirv`

- **Evaluated Source**: `<workspace>\dxbc-spirv-main` (extracted read-only from `dxbc-spirv-main.zip`, MIT License, `Copyright (c) 2025 Philip Rebohle`).
- **Scope**: Out-of-tree prototype & measurement only. Zero modifications to `../dxbc-spirv-main`, zero code copied, zero integration into `ShaderRipper.Core`, and zero system-wide software installed.

---

## 2a. Architecture, Feature Support, Input Requirements, and API (`README.md` & `ir/ir.md`)

### Supported Features
- **Shader Models**: Direct3D Shader Models 1.0â€“3.0 (`sm3/`) and Shader Models 4.0â€“5.1 (`dxbc/`), including VS, PS, GS, HS, DS, and CS.
- **Custom SSA IR (`ir/`)**: Converts register-based SM3/DXBC bytecode into a strongly typed SSA IR with passes for control-flow structuring (`ir_pass_cfg_convert`, eliminating arbitrary scopes into structured constructs), SSA construction (`ir_pass_ssa`), type propagation (`ir_pass_propagate_types`, `ir_pass_propagate_resource_types`), descriptor indexing/CSE, minimum-precision lowering (`min10float`/`min16float` and 16-bit ints), SM 5.0 interfaces/class linkage, SM 5.1 dynamic resource arrays, scalarization, scratch array lowering, and barrier insertion.
- **SPIR-V Target (`spirv/`)**: Lowers IR directly to **SPIR-V 1.6** using `VulkanMemoryModel` + `PhysicalStorageBuffer64` (and optional `SPV_KHR_float_controls2`). Backwards compatibility with older SPIR-V versions is explicitly not a goal of `dxbc-spirv`.

### Input Requirements (Why Unity-Stripped DXBC Works)
- From `dxbc/dxbc_container.h` and `dxbc/dxbc_container.cpp`: `dxbc::Container` looks up only:
  - Input signature (`ISG1` / `ISGN`)
  - Output signature (`OSG1` / `OSG5` / `OSGN`)
  - Patch constant signature (`PSG1` / `PCSG`)
  - Code chunk (`SHEX` / `SHDR`)
  - Interface chunk (`IFCE`)
- It **never reads or requires `RDEF`** (Resource Definition). Therefore, Unity player DXBC blobs (which strip `RDEF`) parse and compile natively through `dxbc::Container`, `dxbc::Disassembler`, and `dxbc::Converter`.

### Resource & Shader I/O Lowering (Why `dxbc_compiler` CLI SPIR-V Is Debugging-Only)
1. **Default Resource Mapping (`spirv::BasicResourceMapping`)**: In `tools/dxbc_compiler.cpp` and `spirv/spirv_mapping.cpp`, `BasicResourceMapping::mapDescriptor` ignores `regSpace` and `regIndex` and assigns monotonic sequential descriptor bindings `(set = 0, binding = 0, 1, 2, ...)` in declaration order across samplers, CBVs, SRVs, and UAVs (e.g., `cb0..cb4`, `s0..s7`, `t0..t7`). It also emits anonymous vector arrays/structs (`cb0_buf`, `cb1_buf`, etc.) without original user variable names because `RDEF` is absent.
2. **Legacy Built-in Lowering (`ir::LowerIoPass`)**: `dxbc_compiler` maps legacy SM3 built-ins (constants, alpha test, fog, clip planes, sampler state) into synthetic CBVs `0..8` at space `0`, overlapping DX10+ CBV registers.
3. **Shader I/O & Semantics**: `dxbc::IoMap` emits `DclInput` / `DclOutput` / `DclInputBuiltIn` / `DclOutputBuiltIn` tagged with IR `Semantic` instructions (e.g., `POSITION`, `NORMAL`, `TEXCOORD`, `SV_TARGET`) and consecutive `Location` decorations matching the DXBC signature register slots.
4. **Critical `spirv-cross` Blocker â€” `OpMemoryModel PhysicalStorageBuffer64 Vulkan`**: `SpirvBuilder::emitMemoryModel()` (`spirv/spirv_builder.cpp:2827-2836`) unconditionally emits:
   ```spirv
   OpCapability PhysicalStorageBufferAddresses
   OpCapability VulkanMemoryModel
   OpMemoryModel PhysicalStorageBuffer64 Vulkan
   ```
   Even when a vertex/pixel shader uses **zero** physical storage buffer pointers (`Pointer` / BDA), the SPIR-V module header still declares `PhysicalStorageBuffer64`. `spirv-cross.exe --hlsl --shader-model 50` immediately aborts on this memory model:
   `SPIRV-Cross threw an exception: Only Logical addressing model can be used with HLSL.`

### Library API Flow
From `tools/dxbc_compiler.cpp` and `dxbc/dxbc_converter.h`:
1. Wrap stripped DXBC bytes in `dxbc::Container container(util::ByteReader(data, size))`.
2. Instantiate `dxbc::Converter converter(std::move(container), options)` (`includeDebugNames = true` keeps semantic/register names) and call `converter.convertShader(builder)` to populate `ir::Builder`.
3. Configure `ir::CompileOptions` and run `ir::legalizeIr(builder, compileOptions)` (SSA construction, type propagation, structured CFG conversion, dead code removal).
4. Optional IR passes (`ir::LowerIoPass`) and custom IR inspection/transform passes.
5. Implement a custom `spirv::ResourceMapping` subclass (`mapDescriptor`, `mapPushData`), instantiate `spirv::SpirvBuilder spirvBuilder(builder, mapping, spirvOptions)`, call `buildSpirvBinary()`, and retrieve SPIR-V dwords via `getSpirvBinary()`. Alternatively, consume the linearized SSA `ir::Builder` directly (skipping `SpirvBuilder`) to emit HLSL or Logical-addressing SPIR-V.

---

## 2b. Build Requirements & Machine Audit

- **Official `meson.build` Requirements**:
  - `meson >= 1.0`, `ninja`, Python 3, and a C++17 compiler (`cpp_std=c++17`, `warning_level=2`, `cpp_eh=none`).
  - **Zero external library dependencies**: all 49 core `.cpp` files + 2 tool `.cpp` files live inside `dxbc-spirv-main/`.
  - **Submodule note**: `dxbc-spirv` includes `../submodules/spirv_headers/include/spirv/unified1/spirv.hpp`. A GitHub archive `.zip` leaves `submodules/spirv_headers/` empty (`SPIRV-Headers` is a git submodule); the file already exists locally in the Vulkan SDK (`C:\VulkanSDK\1.4.363.1\Include\spirv\unified1\spirv.hpp`).
- **Already Present on This Machine**:
  - Visual Studio Community 2022 (`MSVC 14.44.35207`) and Visual Studio Community 2026 (`MSVC 14.52.37025`) with `vcvars64.bat`.
  - `ninja.exe` and `cmake.exe` bundled inside VS 2026 (`C:\Program Files\Microsoft Visual Studio\18\Community\Common7\IDE\CommonExtensions\Microsoft\CMake\Ninja\ninja.exe`, not on global `PATH`).
  - Python `3.14.11` and `3.15` (`py.exe`), Vulkan SDK `1.4.363.1` (`spirv.hpp`).
- **Missing on This Machine (for official Meson builds)**:
  - `meson` is **not installed** (and `ninja` is not on global `PATH`).
- **How to Install (NOT run; ask user first)**:
  ```powershell
  py -3.14 -m pip install --user meson ninja
  # or via winget:
  winget install mesonbuild.meson Ninja-build.Ninja
  ```
- **Prototype Out-of-Tree Build Method Used Here**:
  - Without installing any system software or modifying `../dxbc-spirv-main`, we generated a scratch `build.ninja` using MSVC 2022 `cl.exe` (`/std:c++17 /O2 /W2 /EHsc /GR- /MD /DDXBC_SPV_ENABLE_SM3 /DDXBC_SPV_ENABLE_SM5 /DDXBC_SPV_ENABLE_SPIRV`), supplied `spirv/unified1/` from `C:\VulkanSDK\1.4.363.1\Include` via a scratch `-I` shim directory, and built with VS 2026 `ninja.exe` -> produced `dxbc_disasm.exe` (`178,688` B) and `dxbc_compiler.exe` (`1,482,752` B) cleanly (`exit code 0`).

---

## 2c. 10-Program *Baldi's Basics Plus* DXBC Evaluation

*Baldi's Basics Plus* (`Unity 2020.3.49f1` Windows) contains **1,126 unique DXBC programs** (`280` VS SM40, `45` VS SM50, `753` PS SM40, `47` PS SM50, `1` GS SM40). Ten programs were selected programmatically across code-size bands (`176 B` to `13,380 B` after stripping the 38-byte Unity v2 wrapper), balancing Vertex/Fragment and SM40/SM50.

### Pipeline Stage Pass Rates

| Stage | Passed / Tested | Rate | Exact Result / Failure Reason |
|---|---:|---:|---|
| Unity wrapper strip (`'DXBC'` scan) | **10 / 10** | **100%** | All 10 had 38-byte v2 wrapper (`prefixByte=0x02`). |
| `dxbc_disasm.exe` | **10 / 10** | **100%** | Parsed signatures + all opcodes cleanly on stripped DXBC. |
| `DXDecompiler` disassembly (`BytecodeContainer.Parse`) | **10 / 10** | **100%** | Parsed `ISGN`/`OSGN`/`SHEX` cleanly on all 10. |
| `DXDecompiler` HLSL (`HLSLDecompiler.Decompile`) | **0 / 10** | **0%** | `NullReferenceException` in `ResourceDefinitionParser.Parse` (missing `RDEF`). |
| `dxbc_compiler.exe --spv` (DXBC -> IR -> SPIR-V 1.6) | **10 / 10** | **100%** | Zero errors, even on 13.3 KB `UberPost` & SM50 `ShaderGraph`. |
| `tools/spirv-val.exe` | **10 / 10** | **100%** | Every emitted SPIR-V binary passed `spirv-val` cleanly. |
| `tools/spirv-cross.exe --hlsl --shader-model 50` | **0 / 10** | **0%** | `Only Logical addressing model can be used with HLSL.` (`OpMemoryModel PhysicalStorageBuffer64 Vulkan`). |
| `fxc.exe` (`vs_5_0`/`ps_5_0` and orig SM) | **0 / 10** | **0%** | Blocked upstream because `spirv-cross --hlsl` failed (`0/10`) and `DXDecompiler` threw NRE (`0/10`). |

### Per-Program Matrix

| # | Shader (Baldi) | Stage / Model | Size (B) | `dxbc_disasm` | `dxbc_compiler` | `spirv-val` | `spirv-cross --hlsl` | `DXDecompiler` HLSL |
|---:|---|---|---:|---|---|---|---|---|
| 01 | `Hidden/Universal Render Pipeline/XR/XROcclusionMesh` | Frag `SM40` | 176 | OK (13L) | OK | OK | FAIL (`PhysicalStorageBuffer64`) | FAIL (`RDEF` NRE) |
| 02 | `Hidden/Universal Render Pipeline/MaterialError` | Frag `SM50` | 216 | OK (16L) | OK | OK | FAIL (`PhysicalStorageBuffer64`) | FAIL (`RDEF` NRE) |
| 03 | `Hidden/Universal Render Pipeline/XR/XROcclusionMesh` | Vert `SM40` | 288 | OK (17L) | OK | OK | FAIL (`PhysicalStorageBuffer64`) | FAIL (`RDEF` NRE) |
| 04 | `Hidden/Universal Render Pipeline/MaterialError` | Vert `SM50` | 536 | OK (27L) | OK | OK | FAIL (`PhysicalStorageBuffer64`) | FAIL (`RDEF` NRE) |
| 05 | `Standard` | Vert `SM40` | 1792 | OK (76L) | OK | OK | FAIL (`PhysicalStorageBuffer64`) | FAIL (`RDEF` NRE) |
| 06 | `Hidden/Internal-DeferredShading` | Frag `SM40` | 3616 | OK (133L) | OK | OK | FAIL (`PhysicalStorageBuffer64`) | FAIL (`RDEF` NRE) |
| 07 | `Shader Graphs/TileStandardWPoster_AlphaClip` | Frag `SM50` | 4768 | OK (171L) | OK | OK | FAIL (`PhysicalStorageBuffer64`) | FAIL (`RDEF` NRE) |
| 08 | `Shader Graphs/TileStandardWPoster_AlphaClip` | Vert `SM50` | 4892 | OK (174L) | OK | OK | FAIL (`PhysicalStorageBuffer64`) | FAIL (`RDEF` NRE) |
| 09 | `Hidden/GraphView/GraphViewUIE` | Vert `SM40` | 6476 | OK (220L) | OK | OK | FAIL (`PhysicalStorageBuffer64`) | FAIL (`RDEF` NRE) |
| 10 | `Hidden/Universal Render Pipeline/UberPost` | Frag `SM40` | 13380 | OK (418L) | OK | OK | FAIL (`PhysicalStorageBuffer64`) | FAIL (`RDEF` NRE) |

### Same-Program Output Comparison (`#05 Standard`, Vertex SM40, `DIRECTIONAL FOG_LINEAR SHADOWS_SCREEN`)

Because both `spirv-cross --hlsl` (`PhysicalStorageBuffer64` error) and `DXDecompiler.HLSLDecompiler.Decompile` (`RDEF == null` NRE) produced 0 HLSL lines for `#05`, below are the exact produced outputs on the same program (first 60 lines of `dxbc-spirv`'s SPIR-V disassembly and SSA IR `--ir-asm`, next to `DXDecompiler`'s failure + `BytecodeContainer` fallback):

**`dxbc_compiler` -> Legalized SSA IR (`--ir-asm --no-colors`, first 60 lines â€” ready for Logical SPIR-V or direct HLSL lowering):**
```text
                %eefaea9851de0418a2463eb28307bca9 = EntryPoint %main Vertex
 [precise]             f32  %779 = SetFpMode %eefaea9851de0418a2463eb28307bca9 NearestEven Flush
            d    f32x4 %POSITION = DclInput %eefaea9851de0418a2463eb28307bca9 0 0
            d      f32x3 %NORMAL = DclInput %eefaea9851de0418a2463eb28307bca9 1 0
            d    f32x2 %TEXCOORD = DclInput %eefaea9851de0418a2463eb28307bca9 2 0
            d   f32x2 %TEXCOORD1 = DclInput %eefaea9851de0418a2463eb28307bca9 3 0
            d    f32x4 %TEXCOORD = DclOutput %eefaea9851de0418a2463eb28307bca9 1 0
            d   f32x4 %TEXCOORD1 = DclOutput %eefaea9851de0418a2463eb28307bca9 2 0
            d   f32x4 %TEXCOORD2 = DclOutput %eefaea9851de0418a2463eb28307bca9 3 0
            d   f32x4 %TEXCOORD3 = DclOutput %eefaea9851de0418a2463eb28307bca9 4 0
            d   f32x4 %TEXCOORD4 = DclOutput %eefaea9851de0418a2463eb28307bca9 5 0
            d   f32x3 %TEXCOORD5 = DclOutput %eefaea9851de0418a2463eb28307bca9 6 0
            d   f32x4 %TEXCOORD7 = DclOutput %eefaea9851de0418a2463eb28307bca9 7 0
 [invariant] d  f32x4 %SV_POSITION = DclOutputBuiltIn %eefaea9851de0418a2463eb28307bca9 Position
               {u32x4,...,f32x4}  %cb0 = DclCbv %eefaea9851de0418a2463eb28307bca9 0 0 1
               {u32x4,...,f32x4}  %cb1 = DclCbv %eefaea9851de0418a2463eb28307bca9 0 1 1
               {f32x3,f32}        %cb2 = DclCbv %eefaea9851de0418a2463eb28307bca9 0 2 1
               {f32x4,...,u32}    %cb3 = DclCbv %eefaea9851de0418a2463eb28307bca9 0 3 1
               {u32x4,...,f32x4}  %cb4 = DclCbv %eefaea9851de0418a2463eb28307bca9 0 4 1
                             %17 = Semantic %POSITION 0 "POSITION"
                             %20 = Semantic %NORMAL 0 "NORMAL"
                             %23 = Semantic %TEXCOORD 0 "TEXCOORD"
                             %26 = Semantic %TEXCOORD1 1 "TEXCOORD"
                             %29 = Semantic %SV_POSITION 0 "SV_POSITION"
```

**`dxbc_compiler --spv` -> `spirv-dis` (first 30 lines showing `PhysicalStorageBuffer64` blocker & `cb0..cb4` layout):**
```spirv
; SPIR-V Version: 1.6 (passes spirv-val 10/10, rejected by spirv-cross --hlsl)
               OpCapability Shader
               OpCapability PhysicalStorageBufferAddresses
               OpCapability VulkanMemoryModel
               OpCapability RoundingModeRTE
               OpCapability DenormFlushToZero
         %71 = OpExtInstImport "GLSL.std.450"
               OpMemoryModel PhysicalStorageBuffer64 Vulkan
               OpEntryPoint Vertex %main "main" %cb0 %cb1 %cb2 %cb3 %cb4 %POSITION %NORMAL %TEXCOORD %TEXCOORD1 %SV_POSITION ...
               OpName %cb0_buf "cb0_buf"
               OpName %cb0 "cb0"
               OpMemberDecorate %cb0_buf 0 Offset 0
               OpMemberDecorate %cb0_buf 1 Offset 16
               ...
               OpDecorate %cb0 DescriptorSet 0
               OpDecorate %cb0 Binding 0
```

**`DXDecompiler` (`HLSLDecompiler.Decompile` + `BytecodeContainer.Parse` fallback) on the same `#05` program:**
```text
HLSLDecompiler.Decompile result:
  NullReferenceException: Object reference not set to an instance of an object.
  (at DXDecompiler.Decompiler.DxbcParser.ResourceDefinitionParser.Parse(IrShader, ResourceDefinitionChunk) when RDEF is stripped)
```

---

## 2d. Disassembler Comparison: `dxbc_disasm` vs `DXDecompiler`

- **Reliability on Unity-stripped DXBC**: **Both succeeded 10 / 10 (100%)** (`176 B` to `13,380 B`, SM40 and SM50). Neither requires `RDEF`.
- **Completeness & Formatting Differences Observed**:
  1. **Locale invariance**: `DXDecompiler` has a real localization bug on non-English systems (`de-DE` on this machine) â€” it formats float constants inside `l(...)` with a decimal comma instead of decimal point! For example on `#05` line 62:
     - `DXDecompiler`: `mul r1.xzw, r0.xxwy, l(0,5, 0, 0,5, 0,5)`
     - `dxbc_disasm`: `51: mul r1.xzw, r0.xxwy, (0.500000f, 0.000000f, 0.500000f, 0.500000f)`
  2. **OSGN `Used` column**: `DXDecompiler` inverts `OSGN`'s never-written mask so `Used` displays the active written channels (`xyzw`), whereas `dxbc_disasm` prints the raw uninverted mask (often blank in `OSGN`).
  3. **Instruction metadata**: `dxbc_disasm` prints total token count (`ps_4_0 (3297 tok)`) and numbered, block-indented lines (`21: if_nz r1.y` / `22: mul ...`), making large shaders like `#10 UberPost` (`418` lines) much easier to read; `DXDecompiler` omits line numbers and indentation, and emits empty `// Generated by ` when `RDEF` is missing.
  4. **Declaration details**: `dxbc_disasm` decodes `(dynamicallyindexed)` cleanly (`dcl_constant_buffer (dynamicallyindexed) cb2[12].xyzw`) vs `DXDecompiler` (`dcl_constantbuffer CB2[12], dynamicIndexed`) and prints typed constant literals (`0.000000f` / unsigned / int) directly. Neither failed any instruction across all 10 programs (`13` to `426` lines).

---

## 2e. Effort & Risk Assessment for Turning `dxbc-spirv` into a Production Converter

### 1. Library Integration vs CLI
- **Recommended: Custom C++ CLI executable** (e.g., `tools/dxbc-to-hlsl-helper.exe` or `tools/dxbc-spv-unity.exe`, statically linked against `lib_dxbc_spv`) invoked via `ExternalProcessRunner` (same pattern as `spirv-cross.exe` and `glslangValidator.exe`), **NOT** linking raw upstream `dxbc_compiler.exe` as-is and **NOT** P/Invoking a C++ DLL into `.NET`.
- **Why CLI over P/Invoke**:
  - Zero marshaling/ABI/lifetime bugs between C++ STL containers (`ir::Builder`, `std::vector`) and `.NET 11`.
  - Complete crash/hang isolation with 30 s timeouts (a bad game blob cannot take down the Avalonia GUI process).
  - Follows ShaderRipper's existing architecture (`ExternalProcessRunner`, configurable tool paths in `AppSettings`, Windows/Linux/macOS portability).

### 2. Custom Lowering Required in Our C++ Tool
`dxbc-spirv` already does the hardest compiler work cleanly on stripped Unity DXBC (parsing `ISGN`/`OSGN`/`SHEX`, SSA promotion, structured control flow, exact vector/scalar type inference, and cbuffer byte-offset struct reconstruction!). To connect it to `spirv-cross --hlsl` (or emit HLSL directly), there are two viable paths inside the C++ helper:
- **Path 2A (Logical SPIR-V -> `spirv-cross --hlsl`)**:
  1. **Addressing/Memory model fix**: `spirv_builder.cpp:2828` unconditionally sets `OpMemoryModel PhysicalStorageBuffer64 Vulkan` even when no `Pointer` / BDA ops exist. In a C++ helper linked to an adapted/forked `SpirvBuilder` option (only emitting `PhysicalStorageBuffer64` when physical buffer pointers are actually present, and lowering standard raw/structured buffers to Vulkan `StorageBuffer` SSBOs instead of BDA), shaders like all 10 Baldi samples would emit `OpMemoryModel Logical GLSL450` and become directly consumable by `spirv-cross`. *(Alternatively, skip `SpirvBuilder` completely â€” see Path 2B.)*
  2. **Custom `spirv::ResourceMapping` subclass**: Instead of `BasicResourceMapping`'s monotonic counter, map D3D register types cleanly to non-overlapping Vulkan descriptor sets/bindings (e.g., Set 0 = CBVs at `binding = regIndex`, Set 1 = SRVs `t#`, Set 2 = Samplers `s#`, Set 3 = UAVs `u#`) â€” and note `BasicResourceMapping` already names `cb0`/`t0`/`s0` in `OpName`, which helps post-processing identify exact DX slots `b#`/`t#`/`s#`.
  3. **Cbuffer layout & array folding**: `dxbc-spirv` infers fine-grained per-offset members (`Offset 0`, `Offset 16`, ...) even for matrices (`cb3[0..3]` becomes 4 `vec4` members!). Matching SPIRV-Cross `: register(b#)` + `packoffset(c#)` requires folding matrix spans or keeping `float4` packing explicit.
  4. **Shader I/O & coordinate preservation**: `dxbc-spirv` preserves D3D clip space (does **not** insert Vulkan Y-flip) and emits semantic names via `ir::OpCode::Semantic` + `OpName`, which `spirv-cross --hlsl` turns into `TEXCOORD0..N` unless mapped via `--set-hlsl-vertex-input-semantic <loc> <SEMANTIC>` / HLSL post-processing.
- **Path 2B (Direct `ir::Builder` -> HLSL Printer in ~800â€“1,200 LOC C++/C#)**:
  - Look at the `--ir-asm` output above: `dxbc-spirv`'s legalized IR **already has** typed SSA definitions, structured `if/else/loop/switch`, exact D3D `Semantic`s, and exact DX `DclCbv`/`DclSrv`/`DclSampler`/`DclUav` register numbers (`space`, `reg`), with **no** `PhysicalStorageBuffer64` or SPIR-V 1.6 baggage. Either Path 2A (upstream-patch/custom `Logical` SPIR-V emitter + `spirv-cross`) or Path 2B works cleanly because `ir::Builder` is designed for trivial translation (`README.md`).

### 3. Restoring Cbuffer, Member, and Texture Names via Unity Reflection
Even when `RDEF` is stripped from DXBC:
- **Unity 2021.2+ (`ParameterBlob`)**: Each subprogram's `m_ParameterBlobIndices` entry inside `ShaderSubProgramBlob` contains explicit length-prefixed cbuffer names (`"UnityPerDraw"`, `"UnityPerMaterial"`, `"$Globals"`), byte sizes, member names (`"unity_ObjectToWorld"`, etc.), offsets, and texture/sampler/buffer names + bind points (already verified in `docs/ShaderFormat.md` Â§5.7).
- **Unity 5.5â€“2021.1 (`Baldi` `2020.3.49f1` uses this!)**: `SerializedPass.m_NameIndices` + `SerializedProgram.m_CommonParameters` (`SerializedProgramParameters`: `m_ConstantBuffers`, `m_ConstantBufferBindings`, `m_MatrixParams`, `m_VectorParams`, `m_TextureParams`, `m_SamplerParams`, `m_BufferParams`) + trailing `ShaderSubProgram` bind metadata store:
  - `(cbNameIndex -> bind slot b#)` in `m_ConstantBufferBindings` (`m_BufferIndex`, `m_Flags`)
  - `(memberNameIndex, byteOffset, matrixRows/cols or vecDim)` inside `m_ConstantBuffers[i]` (`m_MatrixParams`, `m_VectorParams`, `m_StructParams`)
  - `(texNameIndex, samplerIndex, bindPoint t#)` in `m_TextureParams` / `m_SamplerParams`.
- Joining `(shaderStage/variant -> slot b#/t#/s# + byteOffset)` against the emitted HLSL lets Stage 5 rename `cb0` -> `$Globals` / `UnityPerMaterial` / `UnityPerDraw` (preserving SRP Batcher layouts!), restore `unity_ObjectToWorld` / `_BaseMap` / `_MainTex`, and restore `SV_POSITION` / `NORMAL` / `TEXCOORD` semantics cleanly.

### 4. Estimated Size & Risk
- **Size Estimate**:
  - **Path 2A (C++ Logical-SPIR-V driver/lowering + `spirv-cross`)**: ~400â€“600 LOC C++ (including `Logical` memory model lowering in `SpirvBuilder` when BDA is unused + custom `ResourceMapping` + semantic CLI args) + ~400 LOC C# (`DxbcConverter` + `fxc` / reflection join). ~3â€“5 engineering days.
  - **Path 2B (Custom `ir::Builder` -> HLSL emitter, bypassing SPIR-V 1.6 / `spirv-cross` for DXBC)**: ~1,000â€“1,400 LOC C++ + ~400 LOC C#. ~5â€“7 engineering days, zero dependency on `SpirvBuilder` `PhysicalStorageBuffer64` or `spirv-cross` DX semantics limitations.
  - **Comparison vs fixing `DXDecompiler`**: Notice `DXDecompiler` lacked `RDEF` fallback, SSA/type recovery, structured control flow recovery, and had locale-comma bugs â€” adding those from scratch to `DXDecompiler` is easily 2,000â€“3,000+ LOC of fragile compiler work, whereas `dxbc-spirv`'s IR already solves **all** of them cleanly on 10/10 tested Unity-stripped blobs!
- **Key Risks**:
  1. Modifying/forking `SpirvBuilder` (outside read-only `../dxbc-spirv-main`, or maintaining a tiny patch/wrapper if shipped) is mandatory if going through `spirv-cross`, because upstream `dxbc-spirv` hardcodes `PhysicalStorageBuffer64` (`0/10` pass `spirv-cross` unmodified).
  2. Shaders that genuinely use raw/structured buffers (`ld_raw`, `ld_structured`, `ByteAddressBuffer`, `StructuredBuffer` â€” common in compute/skinning/URP light culling!) emit `Pointer` / `PhysicalStorageBuffer` ops in `dxbc-spirv` unless lowered to `StorageBuffer` SSBOs or emitted directly from the IR.
  3. Cross-platform shipping requires compiling the C++ helper binary (and adding `dxbc-spirv`'s MIT license to `THIRD_PARTY_NOTICES.txt` if distributed), plus ensuring the `SPIRV-Headers` submodule is present in CI.
