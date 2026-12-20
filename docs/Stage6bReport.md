# Stage 6b Report — Native Tools, GitHub Actions, and Packaging

## Summary

Stage 6b established cross-platform native tool building (without modifying upstream `third_party/dxbc-spirv` beyond our recorded `--logical` patch), pinned Khronos tool sources with verified SHA-256 hashes, created original CI smoke-test fixtures with zero Unity/game bytes, added SHA-pinned GitHub Actions build and tag-release workflows, implemented Unix `.tar.gz` and unsigned macOS `.app` bundle packaging, and documented Linux runtime dependencies and macOS Gatekeeper steps.

---

## 1. Decisions & Rationale

### Khronos Toolchain: Build from Pinned Source Tag (`vulkan-sdk-1.4.363.0`)
- **Decision:** Build `spirv-cross`, `spirv-val` (`SPIRV-Tools`), and `glslangValidator` (`glslang`) from the single pinned Khronos release tag **`vulkan-sdk-1.4.363.0`** (with `SPIRV-Headers` at the same tag), recorded in `tools/tool-sources.json`.
- **Why not prebuilt release assets?** While `glslang` publishes prebuilt binaries for Linux/macOS/Windows, **`SPIRV-Cross` and `SPIRV-Tools` do not ship standalone prebuilt release assets covering all four RIDs** (`win-x64`, `linux-x64`, `osx-arm64`, `osx-x64`). Source builds cover every RID uniformly with verifiable SHA-256 archive hashes and are cached per RID in GitHub Actions (`actions/cache`).

| Component | Repository | Tag | Tarball Size | Verified SHA-256 | License |
| --- | --- | --- | ---: | --- | --- |
| `SPIRV-Cross` | `KhronosGroup/SPIRV-Cross` | `vulkan-sdk-1.4.363.0` | 2,032,974 B | `f708982e88b763ef5b0394ed468fc2c3628f68cdab89f2e7a946cd628c04e721` | Apache-2.0 |
| `glslang` | `KhronosGroup/glslang` | `vulkan-sdk-1.4.363.0` | 4,636,143 B | `cda24ec765e6d2845d106b7caa593f34127195a88524cf87821ff0088fb6edec` | BSD-3-Clause / Apache-2.0 / MIT |
| `SPIRV-Tools` | `KhronosGroup/SPIRV-Tools` | `vulkan-sdk-1.4.363.0` | 3,556,753 B | `e6c83a215538fbfd265ccf398d3877985055df1273dbed73912bd05307664688` | Apache-2.0 |
| `SPIRV-Headers` | `KhronosGroup/SPIRV-Headers` | `vulkan-sdk-1.4.363.0` | 594,073 B | `5b3a0d099f5c7649e29c0938476c462e71d66ad89a0bde42fa1ba3eb476956c9` | MIT |

### Tracking Policy
- Flat Windows `tools/*.exe` remain tracked in git as before.
- Per-RID tool folders (`tools/win-x64/`, `tools/linux-x64/`, `tools/osx-arm64/`, `tools/osx-x64/`) and build caches (`tools/build/`, `tools/build-cache/`) are git-ignored.
- `scripts/package-unix.sh` is tracked with executable mode **`100755`** in the git index (`git update-index --chmod=+x`).

### Linux Packaging: `.tar.gz` vs AppImage
- **Decision:** Ship plain **`.tar.gz`** as the first Linux package (no AppImage yet).
- **Rationale:** Plain `.tar.gz` avoids the `libfuse2` / FUSE2 dependency missing on Ubuntu 22.04+/24.04+ and containers, bundles both `ShaderRipper.App` and `ShaderRipper.Cli` cleanly alongside `tools/linux-x64/`, preserves POSIX execute bits natively, and requires no third-party `appimagetool` in CI.
- **Avalonia Linux runtime deps (documented in `README.md`):**
  - Debian/Ubuntu: `sudo apt install libx11-6 libice6 libsm6 libfontconfig1`
  - Fedora/RHEL: `sudo dnf install libICE libSM fontconfig`

### GitHub Runner Labels & Action Pinning
- Verified official GitHub-hosted runner labels: `windows-latest`, `ubuntu-latest`, `macos-15` (`arm64`), and `macos-15-intel` (`x64`; note GitHub schedules `macos-15-intel` for retirement in **November 2027**, after which Intel macOS workflows should transition to Apple Silicon).
- Every GitHub Action is pinned to its verified full 40-character commit SHA from `git ls-remote`:

| Action | Tag | Verified Commit SHA |
| --- | --- | --- |
| `actions/checkout` | `v4.3.1` | `34e114876b0b11c390a56381ad16ebd13914f8d5` |
| `actions/setup-dotnet` | `v5.4.0` | `26b0ec14cb23fa6904739307f278c14f94c95bf1` |
| `actions/cache` | `v4.2.3` | `5a3ec84eff668545956fd18022155c47e93e2684` |
| `actions/upload-artifact` | `v4.6.2` | `ea165f8d65b6e75b540449e92b4886f43607fa02` |
| `actions/download-artifact` | `v4.3.0` | `d3f86a106a0bac45b974a628896c90dbdf5c8093` |

- **Workflow safety:** No extra secrets, no code signing, no `pull_request_target`, default `permissions: contents: read`; only the `release` job in `release.yml` grants `contents: write` and uses built-in `gh release create` with `GITHUB_TOKEN`. `build.yml` runs on `push: main`, `workflow_dispatch`, and `workflow_call`; `release.yml` runs on `push: tags: ['v*']` (preventing double builds on tag push).

---

## 2. Verified Locally (Windows)

- **`dxbc-spirv` portability audit:** `0` occurrences of `windows.h`, `_WIN32`, or `__declspec` in `third_party/dxbc-spirv/`.
- **`tools/dxbc-spirv/CMakeLists.txt` + `tools/build-native.ps1`:** Built `dxbc_compiler.exe` (**`1,698,816 B`**) and `dxbc_disasm.exe` via CMake + Ninja + MSVC `/MT` (`58/58` targets). `dumpbin /dependents tools/dxbc_compiler.exe` reports **`KERNEL32.dll` only**.
- **CI smoke-test fixtures (`tests/fixtures/`, 3,131 B total, 100% original):**
  - `smoke_vs.hlsl` -> `smoke_vs.dxbc` (`540 B`, compiled w/ `/Qstrip_reflect`)
  - `smoke_vs.vert` -> `smoke_vs.spv` (`1,308 B`)
  - `smoke_combined.glsl` (`443 B`)
  - `dotnet run --project ShaderRipper.Cli -- --smoke-test tests/fixtures`:
    - `PASS [DXBC]`: stripped DXBC -> logical SPIR-V -> HLSL (`SV_Position` + `cbuffer SmokeParams`)
    - `PASS [SPIR-V]`: `spirv-val` + `spirv-cross` -> HLSL (`SV_Position` + `SmokeUniforms`)
    - `PASS [GLSL]`: combined ES 3.0 -> `glslang` + `spirv-val` + `spirv-cross` -> HLSL (`SV_Position` + `POSITION` + `SmokeUniforms` + `SV_Target0`)
  - `SmokeTestFixtureTests.cs`: **PASS** (`1/1`, `839 ms`).
- **Full test suite & fresh-clone check:** See final Stage 6b verification summary.

---

## 3. Not Verified (Requires GitHub Actions / Real Linux & macOS Hardware)

1. **Linux GCC & macOS Clang builds of `dxbc-spirv` and Khronos tools:**
   - Not compiled locally because this host is Windows. First push / manual `workflow_dispatch` on GitHub Actions will verify `dxbc-spirv` (`-fno-exceptions -fno-rtti`, `-static-libstdc++ -static-libgcc` on Linux GCC) and the 3 Khronos builds on Ubuntu and macOS (`arm64` and `x64`).
2. **Linux/macOS GUI launch, rendering, drag-and-drop, and file dialogs:**
   - Download the CI artifact (`ShaderRipper-linux-x64.tar.gz`, `ShaderRipper-osx-arm64-app.tar.gz`, or `ShaderRipper-osx-x64-app.tar.gz`).
   - **Linux:** Install Avalonia runtime deps (`apt`/`dnf` above), `tar -xzf ShaderRipper-linux-x64.tar.gz`, run `./ShaderRipper.App`. Verify dark theme, drop zone, Inter font, AvalonEdit highlighting, tabs, Settings, About/Licenses, drag-and-drop of a folder with spaces/parentheses/apostrophe, and Open/Export dialogs.
   - **macOS:** `tar -xzf ShaderRipper-osx-arm64-app.tar.gz`, run `xattr -dr com.apple.quarantine ShaderRipper.app`, then `open ShaderRipper.app`. Verify launch, Gatekeeper flow, drag-and-drop, native `NSOpenPanel` dialogs, and Settings tool detection.
3. **macOS `.app` bundle Info.plist & icon/Retina scaling:**
   - Built by `scripts/package-unix.sh` in CI; confirm high-DPI rendering (`NSHighResolutionCapable=true`) and that Finder launches `Contents/MacOS/ShaderRipper.App` cleanly with bundled `tools/osx-*/`.
4. **Live GitHub Release upload (`release.yml`):**
   - Push a test tag (e.g., `v0.1.0-alpha.1`) after reviewing `build.yml` green results, and confirm `.zip`, `.tar.gz`, `-app.tar.gz`, and `SHA256SUMS.txt` attach to the release.

---

## 4. Workflow Steps Most Likely to Fail First (Ranked)

If the first GitHub Actions run fails, check these steps first and paste the corresponding job log back:

1. **`Setup .NET SDK from global.json` (`11.0.101`):**
   - If `actions/setup-dotnet@v5.4.0` cannot yet resolve `.NET 11.0.101` from the standard channel feed on a runner image, it will report an SDK-not-found error (may need `dotnet-quality: preview` or channel config depending on runner feed state).
2. **`Build native tools (Linux / macOS)` — `dxbc-spirv` with GCC / Apple Clang:**
   - Written and verified on MSVC only so far. Possible first-run issues: missing `<cstdint>`/`<cstring>` transitive header on newer GCC/Clang, warnings from `-Wsign-compare`, or `-static-libstdc++` failing if `libstdc++-static` is absent on Ubuntu. (If blocked, `-SkipDxbcOnError` allows shipping the rest cleanly while recording the exact compiler errors.)
3. **`Build native tools (Linux / macOS)` — `glslang` binary name / `SPIRV-Tools` Python3 / `CMAKE_EXE_LINKER_FLAGS`:**
   - `glslang` `vulkan-sdk-1.4.363.0` builds target `glslang-standalone` (outputting `glslang` or `glslangValidator`); our script checks both. On Ubuntu, `-static-libstdc++ -static-libgcc` in `CMAKE_EXE_LINKER_FLAGS` requires `libstdc++` static archives installed; on macOS, `SPIRV-Tools` requires Python 3 (preinstalled on `macos-15`, occasionally PATH-ordered differently).
4. **`Build native tools (Windows)` on `windows-latest`:**
   - `tools/build-native.ps1` relies on `vswhere.exe` finding `vcvars64.bat` and Ninja; confirm `windows-latest` VS layout matches (`VS 2022` / `VS 2026`).
5. **`Package Unix archives` on macOS (`cp -a` / `tar`):**
   - BSD `cp -a` and `tar -czf` on macOS generally match GNU flags, though AppleDouble `._*` metadata files can occasionally appear if `COPYFILE_DISABLE=1` is not set.
6. **`macos-15-intel` queue / build time:**
   - Intel macOS runners can be slower to allocate and compile the 3 Khronos C++ repos on a cold cache (cache hit skips compilation on subsequent runs).
