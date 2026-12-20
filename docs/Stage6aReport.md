# Stage 6a Report — Cross-Platform Readiness & Unified Publish

## Summary

Stage 6a removed Windows-only assumptions across `ShaderRipper.Core`, `ShaderRipper.App`, `ShaderRipper.Cli`, and `ShaderRipper.Tests`, added `ToolLocator` with OS/RID-aware lookup and startup Unix permission handling, hardened export path sanitization for cross-OS compatibility, added a single cross-platform publish script (`scripts/publish.ps1`), and produced self-contained `.zip` packages for all four target RIDs.

---

## 1. Windows-Specific Code Audit & Fixes

- **Line endings & binaries (`.gitattributes`):** Added root `.gitattributes` enforcing LF for source files, docs, XML/AXAML, `.sh`, and `.ps1`, and `binary` for executables, shared libraries, archives, and shader blobs. Added `artifacts/` and `*.tar.gz` to `.gitignore`.
- **Project packaging (`ShaderRipper.App.csproj`):**
  - Guarded `<ApplicationManifest>app.manifest</ApplicationManifest>` to Windows targets only.
  - Guarded the 4 flat `tools/*.exe` `<None>` items to Windows targets only so Linux/macOS publishes contain zero `.exe` files.
  - Added conditional copying of `tools/<rid>/*` when present.
- **Special folders & logging (`AppSettings`, `ConversionOptions`, `ShaderRipperLogger`):**
  - Uses `Environment.SpecialFolder.LocalApplicationData` (Windows: `%LOCALAPPDATA%`; Linux: `$XDG_DATA_HOME` / `~/.local/share`; macOS: `~/Library/Application Support`) and `ApplicationData` (settings), with safe temp-directory fallbacks if empty.
  - Moved `ShaderRipperLogger` default log file from `AppContext.BaseDirectory/logs/` into `AppSettings.GetDefaultLogDirectory()` to avoid read-only install directories on Linux/macOS.
- **`fxc.exe`, UI labels, console encoding:**
  - `AppSettings.ResolveFxcPath` skips the Windows SDK scan when `!OperatingSystem.IsWindows()`.
  - `fxc.exe` tests (`Stage4aSpikeTests`, `Stage5bTests`) use `[SkippableFact]` with `Skip.If(!OperatingSystem.IsWindows(), ...)`.
  - Removed hardcoded `.exe` from `SettingsWindow.axaml` / `SettingsWindow.axaml.cs` labels and titles; executable picker filter uses `["*.exe", "*"]` on Windows and `["*"]` elsewhere.
  - `ShaderRipper.Cli/Program.cs` sets `Console.OutputEncoding` to UTF-8 inside `try/catch`.

## 2. `ToolLocator`, Exec Bits & macOS Quarantine

- Search order: **`tools/<rid>/<name>` -> `tools/<name>` -> Settings path -> `PATH`**.
- `.exe` suffix appended **only on Windows**.
- Supported native-tool RIDs: `win-x64`, `linux-x64`, `osx-arm64`, `osx-x64`. Unsupported RIDs (e.g., `win-arm64`, `linux-arm64`) report **`"No native tools available for <rid>"`** without crashing.
- On Linux/macOS startup (`App.axaml.cs`, `Program.cs`), `ToolLocator.EnsureBundledToolsExecutable` calls `File.SetUnixFileMode` to add execute bits on bundled tools and logs every file updated.
- On macOS, when launching an external tool fails, `ExternalProcessRunner.FormatLaunchError` appends: `macOS quarantine hint: run "xattr -d com.apple.quarantine \"<path>\"" in Terminal and retry.`

## 3. Cross-Platform Export File Names

- `ShaderPathSanitizer` now enforces all Windows-invalid characters (`<`, `>`, `:`, `"`, `/`, `\`, `|`, `?`, `*`, ASCII `< 0x20`, and `char.IsControl`), trims trailing spaces/dots, and checks reserved device names (`CON`, `PRN`, `AUX`, `NUL`, `COM1`–`COM9`, `LPT1`–`LPT9`) against the stem before the **first** `.` on every OS (`CON.txt`, `COM1.shader`, `LPT9.old` are all escaped).
- `ShaderExporter` tracks collisions case-insensitively (`StringComparer.OrdinalIgnoreCase`) **and** canonicalizes directory segment casing per export so case-sensitive Linux/macOS exports never emit `Custom/` and `custom/` side by side.

## 4. Publish Results (`scripts/publish.ps1 -Rid all -Configuration Release`)

Self-contained, no trimming, no NativeAOT (both `ShaderRipper.App` and `ShaderRipper.Cli` + `THIRD_PARTY_NOTICES.txt`):

| RID | Package Size | Native Tools Copied | Flat `.exe` Files | Avalonia Native Assets Included |
| --- | ---: | ---: | --- | --- |
| `win-x64` | **56.62 MB** (`59,369,707 B`) | **4** (`tools/win-x64/*.exe`) | App/CLI/createdump + 4 tools | `av_libglesv2.dll`, `libHarfBuzzSharp.dll`, `libSkiaSharp.dll` (+ managed `HarfBuzzSharp.dll`, `SkiaSharp.dll`) |
| `linux-x64` | **45.07 MB** (`47,262,616 B`) | **0** (warning emitted) | **None** | `libHarfBuzzSharp.so`, `libSkiaSharp.so` (+ managed `HarfBuzzSharp.dll`, `SkiaSharp.dll`) |
| `osx-arm64` | **45.49 MB** (`47,703,988 B`) | **0** (warning emitted) | **None** | `libAvaloniaNative.dylib`, `libHarfBuzzSharp.dylib`, `libSkiaSharp.dylib` (+ managed `HarfBuzzSharp.dll`, `SkiaSharp.dll`) |
| `osx-x64` | **47.76 MB** (`50,074,923 B`) | **0** (warning emitted) | **None** | `libAvaloniaNative.dylib`, `libHarfBuzzSharp.dylib`, `libSkiaSharp.dylib` (+ managed `HarfBuzzSharp.dll`, `SkiaSharp.dll`) |

## 5. Tests & Fresh-Clone Check

- Added `ShaderRipper.Tests/Stage6aTests.cs` (12 test cases covering `ToolLocator`, `.exe` suffix rules, 4-step fallback order, unsupported RIDs, macOS quarantine hint, reserved names w/ extensions, invalid/control chars, trailing dots/spaces, canonical directory casing, and special-folder helpers).
- Full test suite on Windows: **`122 passed, 1 skipped, 0 failed`** (`1` skipped = `Scan_ConfiguredBundles_UsesTypeTreePath`).
- Fresh-clone check: see final Stage 6a commit verification summary.

---

## 6. Not Verified (Requires Real Linux / macOS Desktop)

The following items cannot be verified on a Windows build host and should be tested manually on real Linux and macOS machines (and automated where possible in CI in the next stage):

1. **GUI startup & rendering (Linux X11/Wayland, macOS Cocoa/Metal):**
   - Unzip `ShaderRipper-linux-x64.zip` (or `osx-arm64` / `osx-x64`).
   - Run `chmod +x ./ShaderRipper.App ./ShaderRipper.Cli` (required for `.zip` packages produced on Windows).
   - Launch `./ShaderRipper.App` and verify the dark theme, drop zone, Inter font rendering, AvalonEdit syntax highlighting, tabs (`ShaderLab`, `Programs`, `Log`), Settings dialog, and About/Licenses dialog render without errors.
2. **Drag-and-drop & native file/folder dialogs:**
   - Drag a real Unity `.bundle` or build folder (including a path with spaces, parentheses, and an apostrophe) onto the window.
   - Test **Open**, **Export Selected**, **Export All**, and Settings **Browse...** buttons to verify `IStorageItem.TryGetLocalPath()` / `file://` URI decoding works on GTK/xdg-desktop-portal (Linux) and NSOpenPanel (macOS).
3. **Startup `File.SetUnixFileMode` & missing-tool degradation:**
   - Place a non-executable copy of a native binary under `tools/<rid>/` (`chmod -x tools/<rid>/spirv-cross`).
   - Launch `./ShaderRipper.App` and confirm the **Log** tab records `Set executable bit on bundled tool ...`.
   - Remove `tools/<rid>/` temporarily and confirm the warning banner explicitly names the missing tools and current RID (`linux-x64` / `osx-arm64` / `osx-x64`), and exporting degrades to disassembly stub / unsupported without crashing.
4. **Native Linux/macOS shader tools actually running:**
   - Supply Linux/macOS builds of `dxbc_compiler`, `spirv-cross`, `glslangValidator`, and optionally `spirv-val` under `tools/<rid>/` (or on `PATH`).
   - Load a Unity bundle and export shaders; confirm `export_report.txt` reports real conversions and cache files appear under `~/.local/share/ShaderRipper/cache` (Linux) or `~/Library/Application Support/ShaderRipper/cache` (macOS).
5. **macOS Gatekeeper quarantine & `xattr` hint:**
   - Download `ShaderRipper-osx-arm64.zip` via a browser so `com.apple.quarantine` is applied.
   - Trigger a tool launch before clearing quarantine and confirm the Log tab displays the `xattr -d com.apple.quarantine "<path>"` hint; run the command in Terminal and verify retry succeeds.
6. **Proper `.tar.gz` permissions & macOS `.app` bundle:**
   - To be built on Linux/macOS runners in CI (Stage 6b) rather than cross-packed as `.zip` from Windows.
