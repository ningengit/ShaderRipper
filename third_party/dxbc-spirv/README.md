# dxbc-spirv (Vendored & Patched Snapshot)

- **Upstream URL:** https://github.com/doitsujin/dxbc-spirv
- **License:** MIT License (Copyright (c) 2025 Philip Rebohle; see `LICENSE`).
- **Version:** `0.1.0` (from `meson.build`), snapshot from `dxbc-spirv-main.zip`. Exact commit SHA was not recorded in the zip archive.
- **Included Scope:** Sources needed to build `dxbc_compiler` and `dxbc_disasm`: `dxbc/`, `ir/`, `sm3/`, `spirv/`, `tools/`, `util/`, `meson.build`, `meson_options.txt`, plus vendored Khronos SPIRV-Headers (`spirv.hpp`, `GLSL.std.450.h`) from Vulkan SDK `1.4.363.1` under `submodules/spirv_headers/include/spirv/unified1/` (MIT License, Copyright 2014-2024 The Khronos Group Inc.; see `submodules/spirv_headers/LICENSE`).
- **Build:** Run `tools/build-native.ps1` from the repository root (links static CRT `/MT`).
- **Local Modifications:** See `PATCHES.md` and `../../patches/dxbc-spirv-logical.patch`.
