# TypeTree & `classdata.tpk` Source Guide (Unity `6000.0â€“6000.5` and `5.6.x`)

## 1. Why This Is Needed

All 55 template builds in `testdata/template` are stripped player builds (`TypeTreeEnabled == false`). When Unity strips TypeTrees, ShaderRipper falls back to our version-branched binary parser (`BinaryFallback`). For Unity `6000.0â€“6000.5` (and `5.6.7f1`), shader parameters inside `SerializedProgramParameters` (`m_CommonParameters` / `m_StructParams` / `m_ConstantBuffers`) and the 24-byte trailer after `m_ShaderIsBaked` vary beyond what we should guess by hex inspection.

Loading a matching **TypeTree ClassDatabase (`classdata.tpk`)** lets `AssetsTools.NET` supply the exact field tree for `Shader` (`ClassID 48`) so `ShaderParser.ParseFromTypeTree` (`ParseMode = "ClassDatabase"`) reads every field without guessing offsets.

---

## 2. Verification of `AssetsTools.NET`, Formats, and Local Coverage

1. **Is `classdata.tpk` bundled with `AssetsTools.NET`?**
   - **No.** Checked both the NuGet package (`<nuget-cache>\assetstools.net\3.0.6\`) and the reference repository (`../AssetsTools.NET-main`): no `.tpk` file is shipped in either location.
2. **Exact format `AssetsTools.NET` consumes (verified in `../AssetsTools.NET-main`)**:
   - `ClassPackageFile.Read` (`AssetTools.NET/Standard/ClassDatabaseFile/ClassPackage.cs`) and `ClassPackageHeader.Read` (`ClassPackageHeader.cs`) expect the **`TPK*` binary format** (`FileVersion <= 2`).
   - Supported `ClassFileCompressionType` values (`ClassFileCompressionType.cs` + `ClassPackage.cs`):
     - `Uncompressed`
     - `Lz4` *(recommended)*
     - `Lzma`
   - **Important:** `AssetsTools.NET` does **not** support Brotli-compressed `.tpk` files (`// Brotli` is commented out in `ClassFileCompressionType.cs`).
   - Raw JSON/binary dumps produced directly by `TypeTreeDumper` (`info.json`, `structs.json`, `structs.dump`) or `TypeTreeRipper` (`.ttbin`) **cannot** be loaded directly by `AssetsTools.NET` until packed into a `TPK*` file.
3. **Does community `classdata.tpk` cover Unity `6000.x`?**
   - **Yes**, when sourced from **`AssetRipper/Tpk`** (which compiles **`AssetRipper/TypeTreeDumps`** and tracks official Unity releases including Unity `3.4.0` through Unity `6000.x` and `5.6.7f1`).
   - Legacy UABE/AssetsTools `classdata.tpk` bundles archived in older releases do **not** cover Unity `6000.x` â€” use the `AssetRipper/Tpk` artifact or build one locally from your installed Unity Editors.
4. **Installed local Unity Editors verified on this machine (`C:\Program Files\Unity\Hub\Editor`)**:
   - Releases in scope: `5.6.7f1`, `6000.3.29f1`, `6000.5.11f1` (plus `5.3.1f1`, `5.4.6f3`, `5.5.6f1`, `2018.4.36f1`, `2019.4.41f2`, `2020.3.49f1`, `2022.3.30f1`, `2022.3.62f3`).
   - Pre-release editors present (out of scope for Stage 2b): `6000.6.12f1`, `6000.7.0f1`, `7000.0.0a23`.

---

## 3. Option A (Fastest): Download Prebuilt LZ4 `classdata.tpk` from `AssetRipper/Tpk`

1. Download the **LZ4** TypeTree `.tpk` artifact from **`AssetRipper/Tpk`**:
   - Primary link: `https://nightly.link/AssetRipper/Tpk/workflows/type_tree_tpk/master/lz4_file.zip`
   - Alternatives (if needed): `lzma_file.zip` or `uncompressed_file.zip` from `https://github.com/AssetRipper/Tpk`
   - Do **not** download `brotli_file.zip` (`AssetsTools.NET` cannot decompress Brotli `.tpk`).
2. Extract the `.tpk` file inside the zip (typically named `lz4.tpk` or `classdata.tpk`).
3. Rename/place it at:
   `ShaderRipper\tools\classdata.tpk`

---

## 4. Option B: Dump Exact `6000.x` TypeTrees Locally from Your Unity Editors

If a specific patch version (for example `6000.3.29f1`, `6000.5.11f1`, or `6000.3.19f1` / `6000.5.2f1`) is missing from the prebuilt `.tpk` or you want an exact local dump:

### Using `DaZombieKiller/TypeTreeDumper` (or `TypeTreeRipper`) + `AssetRipper/Tpk`

1. **Tool notes**:
   - **`DaZombieKiller/TypeTreeDumper`** (`https://github.com/DaZombieKiller/TypeTreeDumper`) attaches to / injects into a local `Unity.exe` (via Dia2/PDB symbols) to export type trees and struct JSON/dump files (`info.json`, `structs.json`, `structs.dump`). It is in maintenance mode; to build from source, run `./GenDia2Lib.bat` in a **Visual Studio Developer PowerShell** and build `TypeTreeDumper.sln`.
   - **`DaZombieKiller/TypeTreeRipper`** (`https://github.com/DaZombieKiller/TypeTreeRipper`) is its C++ successor that works without PDB symbols, producing `.ttbin` files convertible with `TypeTreeRipper.Converter` into `TypeTreeDumps` JSON/dump files.
2. **Generate dumps against your installed editors**:
   Run your chosen dumper against your installed `6000.3.29f1`, `6000.5.11f1` (and optionally `5.6.7f1`) editors:
   - `C:\Program Files\Unity\Hub\Editor\6000.3.29f1\Editor\Unity.exe`
   - `C:\Program Files\Unity\Hub\Editor\6000.5.11f1\Editor\Unity.exe`
   - `C:\Program Files\Unity\Hub\Editor\5.6.7f1\Editor\Unity.exe`
   (Or grab the pre-dumped JSON folders directly from `https://github.com/AssetRipper/TypeTreeDumps`.)
3. **Convert the dumps into an `AssetsTools.NET`-compatible `.tpk`**:
   - Clone `https://github.com/AssetRipper/Tpk` and place the version dump folders (`info.json`, `structs.json`, etc.) into the input folder expected by the `Tpk` builder.
   - Export with **LZ4** compression (`ClassFileCompressionType.Lz4`), saving the resulting `TPK*` file as `ShaderRipper\tools\classdata.tpk`.

### Alternative for Testing `.bundle` TypeTrees Directly
Building a small AssetBundle in `6000.3.29f1` or `6000.5.11f1` without `BuildAssetBundleOptions.DisableWriteTypeTree` embeds Unity's native `Shader` (`ClassID 48`) TypeTree directly inside the bundle, which tests the embedded `ParseMode = "TypeTree"` path without needing `classdata.tpk`. Put the folder containing your `.bundle` files in `testdata.json` under `"bundles"`.

---

## 5. How to Feed `classdata.tpk` into ShaderRipper

Once you have `classdata.tpk` (`TPK*`, LZ4/LZMA/uncompressed):

1. **Default automatic location (recommended)**:
   Copy it to `ShaderRipper\tools\classdata.tpk` (next to `spirv-cross.exe` and `glslangValidator.exe`).
   - `BundleLoader` checks `AppSettings.ClassDataTpkPath`, `tools/classdata.tpk` (relative to app base dir / working dir), and `classdata.tpk`.
2. **Or configure a custom path**:
   - **Desktop GUI**: Open **Settings** -> set **classdata.tpk** -> **Save**.
   - **Config file (`testdata.json`)**: Set `"classDataTpkPath"` to your file path.
   - **CLI flag**: Pass `--tpk <path-to-classdata.tpk>`.
3. **Re-run the Stage 2b scan & tests**:
   ```powershell
   dotnet run --project ShaderRipper.Cli -- --out docs\Stage2Report.md
   dotnet test ShaderRipper.sln --verbosity normal
   ```
   When `classdata.tpk` covers a stripped build's Unity version, `docs\Stage2Report.md` will switch from `BinaryFallback` to `ClassDatabase` and report the loaded `.tpk` path and version range in its header.
