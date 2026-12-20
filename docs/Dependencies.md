# External Dependencies & Neighbor Reference Inventory

Audit of every zip/folder located next to the `ShaderRipper/` repository (read-only; none of the user's neighbor folders or zips were moved, renamed, or deleted).

| Name | Present Next to Repo | Role | License | Flag | Recommended Action |
| --- | --- | --- | --- | --- | --- |
| `AssetRipper` (`AssetRipper-master` / `.zip`) | Yes | Reference only (binary format research) | **GPL-3.0** | **Copyleft (GPLv3)** | Keep outside repo as read-only reference; never copy/translate code into ShaderRipper. |
| `AssetsTools.NET` (`AssetsTools.NET-main` / `.zip`) | Yes | Build & Run (consumed via **NuGet `3.0.6`**) | MIT | OK | Keep NuGet reference; neighbor source folder is reference only. |
| `Avalonia` (`Avalonia-main.zip`) | Yes | Build & Run (consumed via **NuGet `11.2.5`**) | MIT | OK | Keep NuGet reference; zip is optional reference only. |
| `DirectXShaderCompiler` | No | Not used (SM 6.x DXC not integrated) | N/A (upstream: Apache-2.0 w/ LLVM exceptions) | Not present | Optional future addition only if SM 6.1+ (`SV_ViewID`) decompilation is requested. |
| `dxbc-spirv` (`dxbc-spirv-main` / `.zip`) | Yes | **Build & Run** (primary DXBC -> SPIR-V route) | MIT (`Copyright (c) 2025 Philip Rebohle`) | OK (patched) | **Vendored** (patched) in `third_party/dxbc-spirv/`; diff saved in `patches/dxbc-spirv-logical.patch`; built to `tools/dxbc_compiler.exe` via `tools/build-native.ps1`. |
| `DXDecompiler` (`DXDecompiler-master` / `.zip`) | Yes | **Build & Run** (disassembly fallback & reflection tests only) | MIT (`spacehamster` / `tgjones` SlimShader) | OK | **Vendored** (`src/DXDecompiler` only) in `third_party/DXDecompiler/`. |
| `dxil-spirv` | No | Not used | N/A | Not present | Not needed unless DXIL (SM 6.x) support is added. |
| `glslang` (`glslang-main` / `.zip`) | Yes | Run (prebuilt `tools/glslangValidator.exe`) | Multi-license (BSD-3-Clause / Apache-2.0 / MIT) | OK | Ship prebuilt `tools/glslangValidator.exe` (`5,328,312` B); bundle full license text in Stage 5. |
| `HLSLcc` (`HLSLcc-master` / `.zip`) | Yes | Reference only (understand Unity's generated GLSL/Metal/SPIR-V) | Permissive BSD-style (`James Jones` / `Unity Technologies`) | OK | Keep outside repo as read-only reference. |
| `lz4_file` (`lz4_file` / `.zip`) | Yes | Optional Run/Test (`classdata.tpk` for stripped builds) | Tooling (`AssetRipper/Tpk`): MIT; **Data (`TypeTreeDumps`): NO LICENSE FILE** | **Unclear data license** | **Do not commit** `tools/classdata.tpk`; fetch locally via `tools/fetch-tools.ps1` with SHA-256 verification (`tools/classdata.sha256`). |
| `ShaderDecompiler` (`ShaderDecompiler-master.zip`) | Yes | Reference only | MIT (`Copyright (c) 2020 Xenos6666`) | OK | Keep outside repo as reference only (not used). |
| `SPIRV-Cross` (`SPIRV-Cross-main` / `.zip`) | Yes | Run (prebuilt `tools/spirv-cross.exe`) | Apache-2.0 | OK | Ship prebuilt `tools/spirv-cross.exe` (`2,278,840` B); bundle full Apache-2.0 text in Stage 5. |
| `Ruri.ShaderDecompiler` (`Ruri.ShaderDecompiler-main.zip`) | Yes | Reference only (Item 7 `docs/ExternalRefs.md`) | **AGPL-3.0** | **Strong Copyleft (AGPLv3)** | Keep outside repo as read-only ideas reference; **never** copy/translate code. |
| `Ruri.RipperHook` (`Ruri.RipperHook-main.zip`) | **No** | Not present | Unknown | Missing | Report missing in `docs/ExternalRefs.md`. |

## Vendored Inside `ShaderRipper/`

- `third_party/DXDecompiler/` — MIT (`src/DXDecompiler` only)
- `third_party/dxbc-spirv/` — MIT (patched; see `patches/dxbc-spirv-logical.patch`)
- `third_party/dxbc-spirv/submodules/spirv_headers/` — MIT (`spirv.hpp`, `GLSL.std.450.h` from Khronos SPIRV-Headers via Vulkan SDK `1.4.363.1`)

## Bundled Executables (`tools/`)

| File | Size (Bytes) | Size (MB) | License | Git Status |
| --- | ---: | ---: | --- | --- |
| `tools/dxbc_compiler.exe` | 1,729,024 | 1.65 | MIT (patched `dxbc-spirv`, `/MT` static CRT) | Tracked |
| `tools/spirv-cross.exe` | 2,278,840 | 2.17 | Apache-2.0 (`KhronosGroup/SPIRV-Cross`) | Tracked |
| `tools/spirv-val.exe` | 2,737,592 | 2.61 | Apache-2.0 (`KhronosGroup/SPIRV-Tools`) | Tracked |
| `tools/glslangValidator.exe` | 5,328,312 | 5.08 | BSD-3-Clause / Apache-2.0 / MIT (`KhronosGroup/glslang`) | Tracked |
| `tools/classdata.tpk` | 344,820 | 0.33 | Unclear (`TypeTreeDumps` has no license file) | **Ignored** (use `tools/fetch-tools.ps1`) |
