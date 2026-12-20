# Stage 2 Shader Scan Report (`docs/Stage2Report.md`)

- **Scan Root**: `<testdata>\template`
- **Bundles Root (`testdata.json "bundles"`)**: (not configured)
- **ClassDatabase (`classdata.tpk`)**: `<repo>\tools\classdata.tpk` (3.4.0f1 .. 6000.7.0a3 (1420 entries))
- **Builds Scanned**: 55 (16 unsupported WebGL/WebPlayer container builds)
- **Total Shaders Found**: 4541
- **Parsed OK**: 3328
- **Parsed Partial**: 0
- **Skipped (empty object)**: 15
- **Unsupported (pre-release / version)**: 1198
- **Parsed Failed**: 0

## Summary by Unity Version

| Unity Version | Status | Parse Mode | ClassDB Status | Builds | Shaders | OK | Partial | Skipped | Unsupported | Failed | Reason |
|---|---|---|---|---:|---:|---:|---:|---:|---:|---:|---|
| `5.3.1f1` | **Supported** | ClassDatabase | Used | 4 | 68 | 68 | 0 | 0 | 0 | 0 | OK; 2 entries had no code; WebGL container unsupported; WebPlayer container unsupported |
| `5.4.6f3` | **Supported** | ClassDatabase | Used | 2 | 64 | 64 | 0 | 0 | 0 | 0 | OK; 2 entries had no code; WebGL container unsupported |
| `5.5.6f1` | **Supported** | ClassDatabase | Used | 2 | 66 | 66 | 0 | 0 | 0 | 0 | OK; WebGL container unsupported |
| `5.6.7f1` | **Supported** | ClassDatabase | Used | 2 | 72 | 72 | 0 | 0 | 0 | 0 | OK; WebGL container unsupported |
| `2018.4.36f1` | **Supported** | ClassDatabase, BinaryFallback | Partial fallback: TypeTree.Read @ -110452472/16148: Unable to read beyond t...; TypeTree.Read @ -110468624/17496: Unable to read beyond t...; Used | 3 | 278 | 263 | 0 | 15 | 0 | 0 | OK; 15 skipped (empty object); WebGL container unsupported |
| `2019.4.41f2` | **Supported** | ClassDatabase | Used | 5 | 438 | 438 | 0 | 0 | 0 | 0 | OK; WebGL container unsupported |
| `2020.3.49f1` | **Supported** | ClassDatabase | Used | 5 | 459 | 459 | 0 | 0 | 0 | 0 | OK; WebGL container unsupported |
| `2022.3.30f1` | **Supported** | ClassDatabase | Used | 5 | 459 | 459 | 0 | 0 | 0 | 0 | OK; WebGL container unsupported |
| `2022.3.62f3` | **Supported** | ClassDatabase | Used | 6 | 524 | 524 | 0 | 0 | 0 | 0 | OK; WebGL container unsupported |
| `6000.3.19f1` | **Supported** | ClassDatabase | Used | 2 | 213 | 213 | 0 | 0 | 0 | 0 | OK |
| `6000.3.29f1` | **Supported** | ClassDatabase | Used | 3 | 280 | 280 | 0 | 0 | 0 | 0 | OK; WebGL container unsupported |
| `6000.5.2f1` | **Supported** | ClassDatabase | Used | 1 | 142 | 142 | 0 | 0 | 0 | 0 | OK |
| `6000.5.11f1` | **Supported** | ClassDatabase | Used | 3 | 280 | 280 | 0 | 0 | 0 | 0 | OK; WebGL container unsupported |
| `6000.6.0b3` | **Unsupported** | BinaryFallback | Skipped (pre-release >= 6000.6) | 1 | 142 | 0 | 0 | 0 | 142 | 0 | Unsupported Unity version (pre-release): 6000.6.0b3 |
| `6000.6.12f1` | **Unsupported** | BinaryFallback | Skipped (pre-release >= 6000.6) | 3 | 280 | 0 | 0 | 0 | 280 | 0 | Unsupported Unity version (pre-release): 6000.6.12f1; WebGL container unsupported |
| `6000.7.0b7` | **Unsupported** | BinaryFallback | Skipped (pre-release >= 6000.6) | 1 | 12 | 0 | 0 | 0 | 12 | 0 | Unsupported Unity version (pre-release): 6000.7.0b7 |
| `6000.7.0f1` | **Unsupported** | BinaryFallback | Skipped (pre-release >= 6000.6) | 3 | 284 | 0 | 0 | 0 | 284 | 0 | Unsupported Unity version (pre-release): 6000.7.0f1; WebGL container unsupported |
| `7000.0.0a21` | **Unsupported** | BinaryFallback | Skipped (pre-release >= 6000.6) | 1 | 12 | 0 | 0 | 0 | 12 | 0 | Unsupported Unity version (pre-release): 7000.0.0a21 |
| `7000.0.0a23` | **Unsupported** | BinaryFallback | Skipped (pre-release >= 6000.6) | 3 | 468 | 0 | 0 | 0 | 468 | 0 | Unsupported Unity version (pre-release): 7000.0.0a23; WebGL container unsupported |

## Per-Build Results (Grouped by Unity Version)

| Unity Version | Build | Target Platform | Status | Parse Mode | ClassDB Status | Shaders | OK | Partial | Skipped | Unsupported | Failed | Origins | Blobs (Unique/Total) | Variants by Backend | Reason |
|---|---|---|---|---|---|---:|---:|---:|---:|---:|---:|---|---|---|
| `5.3.1f1` | `531f1/android` | Android | Supported | ClassDatabase | Used | 68 | 68 | 0 | 0 | 0 | 0 | BuiltInRP:68 | 394/1380 | Gles:1640 | 2 w/ no code in entry |
| `5.3.1f1` | `531f1/webgl` | webgl | Unsupported | - | - | 0 | 0 | 0 | 0 | 0 | 0 | - | - | - | Unsupported container: WebGL UnityWebData / compressed data archive is not supported. |
| `5.3.1f1` | `531f1/webplayer` | webplayer | Unsupported | - | - | 0 | 0 | 0 | 0 | 0 | 0 | - | - | - | Unsupported container: legacy UnityWeb (WebPlayer) bundle is not supported. |
| `5.3.1f1` | `531f1/webplayerOther` | webplayerOther | Unsupported | - | - | 0 | 0 | 0 | 0 | 0 | 0 | - | - | - | Unsupported container: legacy UnityWeb (WebPlayer) bundle is not supported. |
| `5.4.6f3` | `546f3/android` | Android | Supported | ClassDatabase | Used | 64 | 64 | 0 | 0 | 0 | 0 | BuiltInRP:64 | 419/1354 | Gles:1588 | 2 w/ no code in entry |
| `5.4.6f3` | `546f3/webgl` | webgl | Unsupported | - | - | 0 | 0 | 0 | 0 | 0 | 0 | - | - | - | Unsupported container: WebGL UnityWebData / compressed data archive is not supported. |
| `5.5.6f1` | `556f1/android` | Android | Supported | ClassDatabase | Used | 66 | 66 | 0 | 0 | 0 | 0 | BuiltInRP:66 | 429/2132 | Gles:2252 | OK |
| `5.5.6f1` | `556f1/webgl` | webgl | Unsupported | - | - | 0 | 0 | 0 | 0 | 0 | 0 | - | - | - | Unsupported container: WebGL UnityWebData / compressed data archive is not supported. |
| `5.6.7f1` | `567f1/android` | Android | Supported | ClassDatabase | Used | 72 | 72 | 0 | 0 | 0 | 0 | BuiltInRP:72 | 695/3154 | Spirv:1230, Gles:2164 | OK |
| `5.6.7f1` | `567f1/webgl` | webgl | Unsupported | - | - | 0 | 0 | 0 | 0 | 0 | 0 | - | - | - | Unsupported container: WebGL UnityWebData / compressed data archive is not supported. |
| `2018.4.36f1` | `2018436f1/android` | Android | Supported | ClassDatabase, BinaryFallback | Partial fallback: TypeTree.Read @ -110452472/16148: Unable to read beyond t...; TypeTree.Read @ -110468624/17496: Unable to read beyond t... | 168 | 153 | 0 | 15 | 0 | 0 | BuiltInRP:81, Unknown:72 | 570/4092 | Spirv:282, Gles:3810 | 15 skipped (empty object) |
| `2018.4.36f1` | `2018436f1/webgl` | webgl | Unsupported | - | - | 0 | 0 | 0 | 0 | 0 | 0 | - | - | - | Unsupported container: WebGL UnityWebData / compressed data archive is not supported. |
| `2018.4.36f1` | `2018436f1/windows` | Win32, Win64 | Supported | ClassDatabase | Used | 110 | 110 | 0 | 0 | 0 | 0 | BuiltInRP:64, Unknown:46 | 482/2376 | Dxbc:1528, Spirv:188, Glsl:188, Gles:284, Metal:188 | OK |
| `2019.4.41f2` | `2019441f2/android` | Android | Supported | ClassDatabase | Used | 126 | 126 | 0 | 0 | 0 | 0 | BuiltInRP:70, Unknown:56 | 756/3604 | Spirv:188, Gles:3418 | OK |
| `2019.4.41f2` | `2019441f2/Chrome OS` | Android | Supported | ClassDatabase | Used | 126 | 126 | 0 | 0 | 0 | 0 | BuiltInRP:70, Unknown:56 | 756/3604 | Spirv:188, Gles:3418 | OK |
| `2019.4.41f2` | `2019441f2/linux` | Linux64, Win32 | Supported | ClassDatabase | Used | 62 | 62 | 0 | 0 | 0 | 0 | BuiltInRP:35, Unknown:27 | 716/1976 | Dxbc:94, Spirv:823, Glsl:825, Gles:142, Metal:94 | OK |
| `2019.4.41f2` | `2019441f2/webgl` | webgl | Unsupported | - | - | 0 | 0 | 0 | 0 | 0 | 0 | - | - | - | Unsupported container: WebGL UnityWebData / compressed data archive is not supported. |
| `2019.4.41f2` | `2019441f2/windows` | Win32, Win64 | Supported | ClassDatabase | Used | 124 | 124 | 0 | 0 | 0 | 0 | BuiltInRP:70, Unknown:54 | 509/2458 | Dxbc:1610, Spirv:188, Glsl:188, Gles:284, Metal:188 | OK |
| `2020.3.49f1` | `2020349f1/android` | Android | Supported | ClassDatabase | Used | 132 | 132 | 0 | 0 | 0 | 0 | BuiltInRP:74, Unknown:58 | 764/3592 | Spirv:204, Gles:3388 | OK |
| `2020.3.49f1` | `2020349f1/Chrome OS` | Android | Supported | ClassDatabase | Used | 132 | 132 | 0 | 0 | 0 | 0 | BuiltInRP:74, Unknown:58 | 764/3592 | Spirv:204, Gles:3388 | OK |
| `2020.3.49f1` | `2020349f1/linux` | Linux64, Win32 | Supported | ClassDatabase | Used | 65 | 65 | 0 | 0 | 0 | 0 | BuiltInRP:37, Unknown:28 | 731/2012 | Dxbc:102, Spirv:826, Glsl:828, Gles:154, Metal:102 | OK |
| `2020.3.49f1` | `2020349f1/webgl` | webgl | Unsupported | - | - | 0 | 0 | 0 | 0 | 0 | 0 | - | - | - | Unsupported container: WebGL UnityWebData / compressed data archive is not supported. |
| `2020.3.49f1` | `2020349f1/windows` | Win32, Win64 | Supported | ClassDatabase | Used | 130 | 130 | 0 | 0 | 0 | 0 | BuiltInRP:74, Unknown:56 | 525/2538 | Dxbc:1618, Spirv:204, Glsl:204, Gles:308, Metal:204 | OK |
| `2022.3.30f1` | `2022330f1/android` | Android | Supported | ClassDatabase | Used | 132 | 132 | 0 | 0 | 0 | 0 | BuiltInRP:74, Unknown:58 | 742/3536 | Spirv:260, Gles:3276 | OK |
| `2022.3.30f1` | `2022330f1/Chrome OS` | Android | Supported | ClassDatabase | Used | 132 | 132 | 0 | 0 | 0 | 0 | BuiltInRP:74, Unknown:58 | 742/3536 | Spirv:260, Gles:3276 | OK |
| `2022.3.30f1` | `2022330f1/linux` | Linux64, Win32 | Supported | ClassDatabase | Used | 65 | 65 | 0 | 0 | 0 | 0 | BuiltInRP:37, Unknown:28 | 736/2018 | Dxbc:122, Spirv:780, Glsl:782, Gles:212, Metal:122 | OK |
| `2022.3.30f1` | `2022330f1/webgl` | webgl | Unsupported | - | - | 0 | 0 | 0 | 0 | 0 | 0 | - | - | - | Unsupported container: WebGL UnityWebData / compressed data archive is not supported. |
| `2022.3.30f1` | `2022330f1/windows` | Win32, Win64 | Supported | ClassDatabase | Used | 130 | 130 | 0 | 0 | 0 | 0 | BuiltInRP:74, Unknown:56 | 557/2698 | Dxbc:1510, Spirv:260, Glsl:260, Gles:424, Metal:244 | OK |
| `2022.3.62f3` | `2022362f3/android` | Android | Supported | ClassDatabase | Used | 132 | 132 | 0 | 0 | 0 | 0 | BuiltInRP:74, Unknown:58 | 742/3536 | Spirv:260, Gles:3276 | OK |
| `2022.3.62f3` | `2022362f3/Chrome OS` | Android | Supported | ClassDatabase | Used | 132 | 132 | 0 | 0 | 0 | 0 | BuiltInRP:74, Unknown:58 | 742/3536 | Spirv:260, Gles:3276 | OK |
| `2022.3.62f3` | `2022362f3/linux` | Linux64, Win32 | Supported | ClassDatabase | Used | 65 | 65 | 0 | 0 | 0 | 0 | BuiltInRP:37, Unknown:28 | 736/2018 | Dxbc:122, Spirv:780, Glsl:782, Gles:212, Metal:122 | OK |
| `2022.3.62f3` | `2022362f3/UWP` | WSA/UWP | Supported | ClassDatabase | Used | 65 | 65 | 0 | 0 | 0 | 0 | BuiltInRP:37, Unknown:28 | 494/872 | Dxbc:872 | FileErr: Unable to read beyond the end of the stream. |
| `2022.3.62f3` | `2022362f3/webgl` | webgl | Unsupported | - | - | 0 | 0 | 0 | 0 | 0 | 0 | - | - | - | Unsupported container: WebGL UnityWebData / compressed data archive is not supported. |
| `2022.3.62f3` | `2022362f3/windows` | Win32, Win64 | Supported | ClassDatabase | Used | 130 | 130 | 0 | 0 | 0 | 0 | BuiltInRP:74, Unknown:56 | 557/2698 | Dxbc:1510, Spirv:260, Glsl:260, Gles:424, Metal:244 | OK |
| `6000.3.19f1` | `6000329f1/android` | Android | Supported | ClassDatabase | Used | 142 | 142 | 0 | 0 | 0 | 0 | BuiltInRP:72, Unknown:70 | 439/2152 | Spirv:264, Gles:1888 | OK |
| `6000.3.19f1` | `6000329f1/Chrome OS` | Android | Supported | ClassDatabase | Used | 71 | 71 | 0 | 0 | 0 | 0 | BuiltInRP:36, Unknown:35 | 439/1076 | Spirv:132, Gles:944 | OK |
| `6000.3.29f1` | `6000329f1/linux` | Linux64, Win32 | Supported | ClassDatabase | Used | 70 | 70 | 0 | 0 | 0 | 0 | BuiltInRP:36, Unknown:34 | 812/2189 | Dxbc:124, Spirv:872, Glsl:874, Gles:132, Metal:124, Unknown:63 | OK |
| `6000.3.29f1` | `6000329f1/webgl` | webgl | Unsupported | - | - | 0 | 0 | 0 | 0 | 0 | 0 | - | - | - | Unsupported container: WebGL UnityWebData / compressed data archive is not supported. |
| `6000.3.29f1` | `6000329f1/windows` | Win32, Win64 | Supported | ClassDatabase | Used | 210 | 210 | 0 | 0 | 0 | 0 | BuiltInRP:108, Unknown:102 | 627/4290 | Dxbc:2541, Spirv:396, Glsl:396, Gles:396, Metal:372, Unknown:189 | OK |
| `6000.5.2f1` | `6000511f1/android` | Android | Supported | ClassDatabase | Used | 142 | 142 | 0 | 0 | 0 | 0 | BuiltInRP:72, Unknown:70 | 441/2192 | Spirv:276, Gles:1916 | OK |
| `6000.5.11f1` | `6000511f1/linux` | Linux64, Win32 | Supported | ClassDatabase | Used | 70 | 70 | 0 | 0 | 0 | 0 | BuiltInRP:36, Unknown:34 | 810/2223 | Dxbc:127, Spirv:886, Glsl:888, Gles:138, Metal:127, Unknown:57 | OK |
| `6000.5.11f1` | `6000511f1/webgl` | webgl | Unsupported | - | - | 0 | 0 | 0 | 0 | 0 | 0 | - | - | - | Unsupported container: WebGL UnityWebData / compressed data archive is not supported. |
| `6000.5.11f1` | `6000511f1/windows` | Win32, Win64 | Supported | ClassDatabase | Used | 210 | 210 | 0 | 0 | 0 | 0 | BuiltInRP:108, Unknown:102 | 656/4368 | Dxbc:2574, Spirv:414, Glsl:414, Gles:414, Metal:381, Unknown:171 | OK |
| `6000.6.0b3` | `6000612f1/android` | Android | Unsupported | BinaryFallback | Skipped (pre-release >= 6000.6) | 142 | 0 | 0 | 0 | 142 | 0 | - | - | - | 130x Unsupported Unity version (pre-release): 6000.6.12f1; 12x Unsupported Unity version (pre-release): 6000.6.0b3 |
| `6000.6.12f1` | `6000612f1/linux` | Linux64, Win32 | Unsupported | BinaryFallback | Skipped (pre-release >= 6000.6) | 70 | 0 | 0 | 0 | 70 | 0 | - | - | - | 64x Unsupported Unity version (pre-release): 6000.6.12f1; 6x Unsupported Unity version (pre-release): 6000.6.0b3 |
| `6000.6.12f1` | `6000612f1/webgl` | webgl | Unsupported | - | - | 0 | 0 | 0 | 0 | 0 | 0 | - | - | - | Unsupported container: WebGL UnityWebData / compressed data archive is not supported. |
| `6000.6.12f1` | `6000612f1/windows` | Win32, Win64 | Unsupported | BinaryFallback | Skipped (pre-release >= 6000.6) | 210 | 0 | 0 | 0 | 210 | 0 | - | - | - | 192x Unsupported Unity version (pre-release): 6000.6.12f1; 18x Unsupported Unity version (pre-release): 6000.6.0b3 |
| `6000.7.0b7` | `6000700f1/android` | Android | Unsupported | BinaryFallback | Skipped (pre-release >= 6000.6) | 12 | 0 | 0 | 0 | 12 | 0 | - | - | - | 12x Unsupported Unity version (pre-release): 6000.7.0b7; FileErr: Unable to read beyond the end of the stream. |
| `6000.7.0f1` | `6000700f1/linux` | Linux64, Win32 | Unsupported | BinaryFallback | Skipped (pre-release >= 6000.6) | 71 | 0 | 0 | 0 | 71 | 0 | - | - | - | 65x Unsupported Unity version (pre-release): 6000.7.0f1; 6x Unsupported Unity version (pre-release): 6000.7.0b7 |
| `6000.7.0f1` | `6000700f1/webgl` | webgl | Unsupported | - | - | 0 | 0 | 0 | 0 | 0 | 0 | - | - | - | Unsupported container: WebGL UnityWebData / compressed data archive is not supported. |
| `6000.7.0f1` | `6000700f1/windows` | Win32, Win64 | Unsupported | BinaryFallback | Skipped (pre-release >= 6000.6) | 213 | 0 | 0 | 0 | 213 | 0 | - | - | - | 195x Unsupported Unity version (pre-release): 6000.7.0f1; 18x Unsupported Unity version (pre-release): 6000.7.0b7 |
| `7000.0.0a21` | `700000a23/android` | Android | Unsupported | BinaryFallback | Skipped (pre-release >= 6000.6) | 12 | 0 | 0 | 0 | 12 | 0 | - | - | - | 12x Unsupported Unity version (pre-release): 7000.0.0a21; FileErr: Unable to read beyond the end of the stream. |
| `7000.0.0a23` | `700000a23/linux` | Linux64, Win32 | Unsupported | BinaryFallback | Skipped (pre-release >= 6000.6) | 117 | 0 | 0 | 0 | 117 | 0 | - | - | - | 111x Unsupported Unity version (pre-release): 7000.0.0a23; 6x Unsupported Unity version (pre-release): 7000.0.0a21 |
| `7000.0.0a23` | `700000a23/webgl` | webgl | Unsupported | - | - | 0 | 0 | 0 | 0 | 0 | 0 | - | - | - | Unsupported container: WebGL UnityWebData / compressed data archive is not supported. |
| `7000.0.0a23` | `700000a23/windows` | Win32, Win64 | Unsupported | BinaryFallback | Skipped (pre-release >= 6000.6) | 351 | 0 | 0 | 0 | 351 | 0 | - | - | - | 333x Unsupported Unity version (pre-release): 7000.0.0a23; 18x Unsupported Unity version (pre-release): 7000.0.0a21 |

## Unknown Backend Breakdown

| Unity Version | Build | Graphics Platform | Raw GPU Program Type | Variants |
|---|---|---|---|---:|
| `6000.3.29f1` | `6000329f1/linux` | `WebGPU` (`26`) | `WebGPU` (`33`) | 63 |
| `6000.3.29f1` | `6000329f1/windows` | `WebGPU` (`26`) | `WebGPU` (`33`) | 189 |
| `6000.5.11f1` | `6000511f1/linux` | `WebGPU` (`26`) | `WebGPU` (`33`) | 57 |
| `6000.5.11f1` | `6000511f1/windows` | `WebGPU` (`26`) | `WebGPU` (`33`) | 171 |

## Configured Game Paths (`testdata.json` `"gamePaths"`)

| Game | Unity Version | Target Platform | Status | Parse Mode | ClassDB Status | Shaders | OK | Partial | Skipped | Unsupported | Failed | Origins | Blobs (Unique/Total) | Variants by Backend | Reason |
|---|---|---|---|---|---|---:|---:|---:|---:|---:|---:|---|---|---|
| `Baldi's Basics Plus` | `2020.3.49f1` | Win64, Win32 | Supported | ClassDatabase | Used | 102 | 102 | 0 | 0 | 0 | 0 | BuiltInRP:35, Unknown:34, SrpHandwritten:20, ShaderGraph:13 | 1223/3568 | Dxbc:3108, Spirv:102, Glsl:102, Gles:154, Metal:102 | OK |

## Shader Classification Histogram (Template Builds)

| ShaderOrigin | Shaders | High | Medium | Low |
|---|---:|---:|---:|---:|
| `BuiltInRP` | 1942 | 476 | 1466 | 0 |
| `Unknown` | 1386 | 0 | 0 | 1386 |
| **Total** | **3328** | **476** | **1466** | **1386** |

## Program Blob Deduplication â€” SHA-256 (Template Builds)

| Backend | Total Blobs | Unique Blobs (SHA-256) | Duplicate Savings |
|---|---:|---:|---:|
| `Dxbc` | 14454 | 1192 | 91,8% |
| `Spirv` | 10764 | 1392 | 87,1% |
| `Glsl` | 6888 | 568 | 91,8% |
| `Gles` | 45704 | 3698 | 91,9% |
| `Metal` | 2512 | 146 | 94,2% |
| `Unknown` | 480 | 21 | 95,6% |
| **Total** | **80802** | **7017** | **91,3%** |

## Shader Classification Histogram (Baldi's Basics Plus)

| ShaderOrigin | Shaders | High | Medium | Low |
|---|---:|---:|---:|---:|
| `ShaderGraph` | 13 | 13 | 0 | 0 |
| `SrpHandwritten` | 20 | 17 | 3 | 0 |
| `BuiltInRP` | 35 | 5 | 30 | 0 |
| `Unknown` | 34 | 0 | 0 | 34 |
| **Total** | **102** | **35** | **33** | **34** |

## Program Blob Deduplication â€” SHA-256 (Baldi's Basics Plus)

| Backend | Total Blobs | Unique Blobs (SHA-256) | Duplicate Savings |
|---|---:|---:|---:|
| `Dxbc` | 3108 | 1126 | 63,8% |
| `Spirv` | 102 | 23 | 77,5% |
| `Glsl` | 102 | 23 | 77,5% |
| `Gles` | 154 | 35 | 77,3% |
| `Metal` | 102 | 16 | 84,3% |
| **Total** | **3568** | **1223** | **65,7%** |

## Bundle Scans (`testdata.json` `"bundles"`)

No `"bundles"` path is configured in `testdata.json`. Add a directory of `.bundle` files to verify embedded TypeTree (LZ4/LZMA) loading.

## Details for Partial / Failed / Unsupported Unity Versions

### `6000.6.0b3` â€” **Unsupported** (0/142 OK, 0 partial, 0 skipped, 142 unsupported, 0 failed)
- Unsupported Unity version (pre-release): 6000.6.0b3

### `6000.6.12f1` â€” **Unsupported** (0/280 OK, 0 partial, 0 skipped, 280 unsupported, 0 failed)
- Unsupported Unity version (pre-release): 6000.6.12f1

### `6000.7.0b7` â€” **Unsupported** (0/12 OK, 0 partial, 0 skipped, 12 unsupported, 0 failed)
- Unsupported Unity version (pre-release): 6000.7.0b7

### `6000.7.0f1` â€” **Unsupported** (0/284 OK, 0 partial, 0 skipped, 284 unsupported, 0 failed)
- Unsupported Unity version (pre-release): 6000.7.0f1

### `7000.0.0a21` â€” **Unsupported** (0/12 OK, 0 partial, 0 skipped, 12 unsupported, 0 failed)
- Unsupported Unity version (pre-release): 7000.0.0a21

### `7000.0.0a23` â€” **Unsupported** (0/468 OK, 0 partial, 0 skipped, 468 unsupported, 0 failed)
- Unsupported Unity version (pre-release): 7000.0.0a23

