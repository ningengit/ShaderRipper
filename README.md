# ShaderRipper

Desktop GUI and CLI tool for extracting Unity `Shader` assets from AssetBundles / serialized files and reconstructing editable ShaderLab `.shader` files.

## Prerequisites

- **.NET SDK 11.0.101** (or compatible feature band; pinned in `global.json`).
- Windows x64 (for bundled native shader conversion tools under `tools/`).

## Build & Run

```powershell
# Restore & build the full solution
dotnet restore ShaderRipper.sln
dotnet build ShaderRipper.sln

# Run the Avalonia desktop app
dotnet run --project ShaderRipper.App

# Run the CLI scanner / converter spike
dotnet run --project ShaderRipper.Cli -- --help
```

## Tests

```powershell
dotnet test ShaderRipper.sln --verbosity normal
```

Data-dependent tests automatically **skip** when `testdata.json`, sample builds, or `tools/classdata.tpk` are absent.

## Vendored Native Tools (`tools/`)

| File | Size | Purpose | Tracked in Git |
| --- | ---: | --- | --- |
| `tools/dxbc_compiler.exe` | ~1.65 MB | Patched `dxbc-spirv` (`--logical`), statically linked (`/MT`, `KERNEL32.dll` only) | Yes |
| `tools/spirv-cross.exe` | ~2.17 MB | SPIRV-Cross (SPIR-V -> HLSL) | Yes |
| `tools/glslangValidator.exe` | ~5.08 MB | glslang (GLSL -> SPIR-V) | Yes |
| `tools/spirv-val.exe` | ~2.61 MB | SPIRV-Tools validator | Yes |
| `tools/classdata.tpk` | ~0.33 MB | Unity TypeTree ClassDatabase for stripped builds | **No** (see below) |

### Fetching `tools/classdata.tpk` (Optional)

`classdata.tpk` is not committed because `AssetRipper/TypeTreeDumps` (the underlying data) has no explicit license file. To download it locally and verify its SHA-256 against `tools/classdata.sha256`:

```powershell
powershell -ExecutionPolicy Bypass -File tools\fetch-tools.ps1
```

## Optional Local Setup

- **Test data config (`testdata.json`):** Copy `testdata.example.json` to `testdata.json` (git-ignored) and fill in your local sample build or game paths.
- **Unity editors:** Optional; only needed if dumping custom TypeTrees (see `docs/TypeTreeSource.md`).
- **Windows SDK `fxc.exe`:** Optional; used by CLI verification spikes to recompile emitted HLSL.
- **Visual Studio C++ Build Tools (2022/2026):** Optional; only needed to rebuild `tools/dxbc_compiler.exe` from `third_party/dxbc-spirv`:

```powershell
powershell -ExecutionPolicy Bypass -File tools\build-native.ps1
```

## Third-Party Licenses

See `THIRD_PARTY_NOTICES.txt` and `docs/Dependencies.md`.
