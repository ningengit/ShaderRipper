# ShaderRipper

Cross-platform desktop GUI (Avalonia 11) and CLI tool for extracting Unity `Shader` assets from AssetBundles / serialized files and reconstructing editable ShaderLab `.shader` files.

> **Current Status (Alpha):**
> - **Single-variant export per pass:** Currently emits the default keyword variant per pass only; multi-variant `#pragma multi_compile` keyword dispatch is planned for **Stage 5c**.
> - **Not yet Unity Editor re-import tested:** Exported HLSL is mechanically verified with standalone `fxc.exe` (and native toolchain smoke tests in CI), not yet validated by re-importing into live Unity Editors (**Stage 5d**).
> - **Unsigned macOS `.app` & untested Unix desktops:** The macOS `.app` bundle is unsigned/unnotarized (see Gatekeeper `xattr` instructions below), and Linux/macOS GUI rendering, drag-and-drop, and file dialogs have not yet been manually tested on physical hardware. All four CI targets build, pass unit tests, and pass `--smoke-test`.

## Supported Platforms

| RID | Status | Bundled Native Tools |
| --- | --- | --- |
| `win-x64` | Supported | Yes (`dxbc_compiler.exe`, `spirv-cross.exe`, `glslangValidator.exe`, `spirv-val.exe`) |
| `linux-x64` | Cross-platform code & self-contained publish ready (runtime UI/tools unverified on real Linux desktop) | Put native binaries in `tools/linux-x64/` (or Settings / `PATH`) |
| `osx-arm64` | Cross-platform code & self-contained publish ready (runtime UI/tools unverified on real macOS desktop) | Put native binaries in `tools/osx-arm64/` (or Settings / `PATH`) |
| `osx-x64` | Cross-platform code & self-contained publish ready (runtime UI/tools unverified on real macOS desktop) | Put native binaries in `tools/osx-x64/` (or Settings / `PATH`) |
| `win-arm64`, `linux-arm64` | Runs without crashing; reports **"No native tools available for `<rid>`"** | Configure manually via Settings or `PATH` |

When native tools are missing for any platform, converters degrade safely (DXBC -> disassembly stub; SPIR-V / GLSL -> missing-tool fallback / unsupported) and the UI indicates which tool is missing for the current OS/RID.

## Prerequisites

- **.NET SDK 11.0.101** (or compatible feature band; pinned in `global.json`).
- **PowerShell 7+** (`pwsh`) on Linux/macOS (or Windows PowerShell 5.1+ / `pwsh` on Windows) for `scripts/publish.ps1`.

## Build & Run

```powershell
# Restore & build the full solution
dotnet restore ShaderRipper.sln
dotnet build ShaderRipper.sln

# Run the Avalonia desktop app
dotnet run --project ShaderRipper.App

# Run the CLI tool
dotnet run --project ShaderRipper.Cli -- --help
```

## Publish Self-Contained Packages

`scripts/publish.ps1` publishes both `ShaderRipper.App` and `ShaderRipper.Cli` self-contained (no trimming, no NativeAOT) into `artifacts/<rid>/` and packages `artifacts/ShaderRipper-<rid>.zip`:

```powershell
# All 4 target RIDs (Release)
pwsh ./scripts/publish.ps1 -Rid all -Configuration Release

# Single platform examples
pwsh ./scripts/publish.ps1 -Rid win-x64 -Configuration Release
pwsh ./scripts/publish.ps1 -Rid linux-x64 -Configuration Release
pwsh ./scripts/publish.ps1 -Rid osx-arm64 -Configuration Release
pwsh ./scripts/publish.ps1 -Rid osx-x64 -Configuration Release
```

On Windows without `pwsh`, use `powershell -ExecutionPolicy Bypass -File scripts\publish.ps1 -Rid all`.

## Tests

```powershell
dotnet test ShaderRipper.sln --verbosity normal
```

Data-dependent tests and Windows-only `fxc.exe` verification tests automatically **skip** when `testdata.json`, sample builds, `tools/classdata.tpk`, or `fxc.exe` are absent (or on non-Windows OSes).

## Native Tools (`tools/`) & Lookup Order

At runtime, `ToolLocator` checks in order:
1. `tools/<rid>/<name>` (`.exe` suffix only on Windows)
2. `tools/<name>`
3. Configured path in **Settings**
4. `PATH`

| Windows File | Size | Purpose | Tracked in Git |
| --- | ---: | --- | --- |
| `tools/dxbc_compiler.exe` | ~1.65 MB | Patched `dxbc-spirv` (`--logical`), statically linked (`/MT`, `KERNEL32.dll` only) | Yes |
| `tools/spirv-cross.exe` | ~2.17 MB | SPIRV-Cross (SPIR-V -> HLSL) | Yes |
| `tools/glslangValidator.exe` | ~5.08 MB | glslang (GLSL -> SPIR-V) | Yes |
| `tools/spirv-val.exe` | ~2.61 MB | SPIRV-Tools validator | Yes |
| `tools/classdata.tpk` | ~0.33 MB | Unity TypeTree ClassDatabase for stripped builds | **No** (see below) |

### Data & Cache Locations
- **Windows:** `%LOCALAPPDATA%\ShaderRipper` (`cache/`, `logs/`), `%APPDATA%\ShaderRipper\settings.json`
- **Linux:** `$XDG_DATA_HOME/ShaderRipper` (default `~/.local/share/ShaderRipper`), `$XDG_CONFIG_HOME/ShaderRipper/settings.json` (default `~/.config/ShaderRipper/settings.json`)
- **macOS:** `~/Library/Application Support/ShaderRipper` (`cache/`, `logs/`, `settings.json`)

### Fetching `tools/classdata.tpk` (Optional)

`classdata.tpk` is not committed because `AssetRipper/TypeTreeDumps` has no explicit license file. To download and verify its SHA-256 against `tools/classdata.sha256`:

```powershell
powershell -ExecutionPolicy Bypass -File tools\fetch-tools.ps1
```

## Known Limitations

- **macOS unsigned `.app` bundle & Gatekeeper:** The macOS `.app` bundle built in CI is unsigned and unnotarized. After downloading and extracting `ShaderRipper-osx-arm64-app.tar.gz` (or `osx-x64`), clear the quarantine attribute before opening:
  ```bash
  xattr -dr com.apple.quarantine ShaderRipper.app
  open ShaderRipper.app
  ```
  Alternatively, right-click `ShaderRipper.app` -> **Open**, and if macOS blocks it, go to **System Settings -> Privacy & Security -> Open Anyway**. If a native shader tool fails to start due to quarantine, ShaderRipper logs the exact `xattr -d com.apple.quarantine "<path>"` hint.
- **Intel macOS runner sunset:** GitHub's `macos-15-intel` runner is scheduled for retirement in **November 2027**; future releases will transition to Apple Silicon (`osx-arm64`) once Intel runners are retired.
- **Windows-built `.zip` vs CI `.tar.gz`:** `.zip` archives produced locally on Windows via `scripts/publish.ps1` do not preserve POSIX executable permission bits; CI packages `.tar.gz` archives via `scripts/package-unix.sh` on Linux/macOS. As a safety net, ShaderRipper sets executable bits on bundled tools at startup on Linux/macOS via `File.SetUnixFileMode`.
- **`fxc.exe` verification:** Windows SDK `fxc.exe` recompilation checks are optional and Windows-only; non-Windows runs skip them cleanly.
- **Native tools on non-Windows RIDs:** Only `win-x64` binaries are committed in git; Linux and macOS native tools are built from pinned sources in CI (`tools/tool-sources.json`, tag `vulkan-sdk-1.4.363.0`) and cached/attached to releases.

## Linux Runtime Dependencies & Packaging Choice

Avalonia relies on X11 (directly or via XWayland) and Skia/fontconfig on Linux:

- **Debian / Ubuntu / derivatives:**
  ```bash
  sudo apt install libx11-6 libice6 libsm6 libfontconfig1
  ```
- **Fedora / RHEL / Rocky Linux:**
  ```bash
  sudo dnf install libICE libSM fontconfig
  ```

**Why `.tar.gz` instead of AppImage as the first Linux package:**
- Avoids the `libfuse2` / FUSE2 runtime dependency that is not preinstalled on Ubuntu 22.04+/24.04+ and many containers.
- Ships both the GUI (`ShaderRipper.App`) and CLI (`ShaderRipper.Cli`) cleanly in one directory alongside `tools/linux-x64/` so users can inspect, script, or swap custom binaries easily.
- Preserves POSIX execute permissions natively with zero extra packaging tooling (`appimagetool`) in CI.

## Native Tool Building & CI Smoke Test

- **Rebuild `dxbc_compiler` (`third_party/dxbc-spirv` via `tools/dxbc-spirv/CMakeLists.txt`):**
  ```powershell
  pwsh ./tools/build-native.ps1 -Target dxbc
  ```
- **Build all native tools (`dxbc-spirv` + pinned Khronos `vulkan-sdk-1.4.363.0` from `tools/tool-sources.json`):**
  ```powershell
  pwsh ./tools/build-native.ps1 -Target all -Rid linux-x64 -OutputDir tools/linux-x64
  ```
- **Pre-fetch verified Khronos source archives:**
  ```powershell
  pwsh ./tools/fetch-tools.ps1 -NativeSources
  ```
- **Run end-to-end smoke test (original fixtures in `tests/fixtures/`, no Unity data needed):**
  ```powershell
  dotnet run --project ShaderRipper.Cli -- --smoke-test tests/fixtures
  ```

## Optional Local Setup

- **Test data config (`testdata.json`):** Copy `testdata.example.json` to `testdata.json` (git-ignored) and fill in your local sample build or game paths.
- **Unity editors:** Optional; only needed if dumping custom TypeTrees (see `docs/TypeTreeSource.md`).
- **Windows SDK `fxc.exe`:** Optional; Windows-only, used by CLI verification spikes to recompile emitted HLSL.
- **Visual Studio C++ Build Tools (2022/2026) / CMake + Ninja:** Optional; needed only to rebuild native tools locally.

## Third-Party Licenses

See `THIRD_PARTY_NOTICES.txt` and `docs/Dependencies.md`.
