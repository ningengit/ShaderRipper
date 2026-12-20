# DXDecompiler (Vendored Snapshot)

- **Upstream URL:** https://github.com/spacehamster/DXDecompiler
- **License:** MIT License (see `LICENSE`; portions derived from SlimShader, Copyright (c) tgjones, MIT License).
- **Snapshot Source:** `DXDecompiler-master.zip` (upstream `master` branch snapshot). Exact commit SHA was not recorded in the zip archive.
- **Included Scope:** `src/DXDecompiler/` only (excluding `bin/` and `obj/`).
- **Usage in ShaderRipper:** Disassembly fallback (`BytecodeContainer.Parse` / `.ToString()`) and reflection/signature test comparisons (`DxbcReflectionComparer`, `HlslSemanticRestorer`). The experimental HLSL decompiler path is not used for Unity stripped-RDEF Player DXBCs.
