# ShaderRipper

Cross-platform desktop GUI (Avalonia 11) and CLI tool for extracting Unity `Shader` assets from AssetBundles / serialized files and reconstructing editable ShaderLab `.shader` files.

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

- **Unix packaging & macOS `.app` bundle:** `.zip` archives produced on Windows do not preserve POSIX executable permission bits and do not contain a macOS `.app` bundle. Proper `.tar.gz` archives and `.app` bundles can only be produced reliably on Linux/macOS (planned for CI in the next stage). As a safety net, ShaderRipper sets executable bits on bundled tools at startup on Linux/macOS via `File.SetUnixFileMode`.
- **macOS Gatekeeper / quarantine:** Downloaded unsigned binaries on macOS may fail to launch with a quarantine error. When a tool fails to start on macOS, ShaderRipper logs the exact command hint: `xattr -d com.apple.quarantine "<path>"`.
- **`fxc.exe` verification:** Windows SDK `fxc.exe` recompilation checks are optional and Windows-only; non-Windows runs skip them cleanly.
- **Native tools on non-Windows RIDs:** Only `win-x64` binaries are committed today; `linux-x64`, `osx-arm64`, and `osx-x64` packages emit a clear warning during publish and degrade gracefully until native tools are supplied in `tools/<rid>/`, Settings, or `PATH`.

## Optional Local Setup

- **Test data config (`testdata.json`):** Copy `testdata.example.json` to `testdata.json` (git-ignored) and fill in your local sample build or game paths.
- **Unity editors:** Optional; only needed if dumping custom TypeTrees (see `docs/TypeTreeSource.md`).
- **Windows SDK `fxc.exe`:** Optional; Windows-only, used by CLI verification spikes to recompile emitted HLSL.
- **Visual Studio C++ Build Tools (2022/2026):** Optional; only needed to rebuild `tools/dxbc_compiler.exe` from `third_party/dxbc-spirv`:

```powershell
powershell -ExecutionPolicy Bypass -File tools\build-native.ps1
```

## Third-Party Licenses

See `THIRD_PARTY_NOTICES.txt` and `docs/Dependencies.md`.
