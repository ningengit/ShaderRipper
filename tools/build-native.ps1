<#
.SYNOPSIS
    Cross-platform native shader toolchain builder (PowerShell 7+ on Windows/Linux/macOS,
    and Windows PowerShell 5.1 on Windows).

.DESCRIPTION
    - Target 'dxbc': builds dxbc_compiler and dxbc_disasm from third_party/dxbc-spirv using
      our own tools/dxbc-spirv/CMakeLists.txt (static CRT /MT on MSVC, static libstdc++ on Linux GCC).
    - Target 'khronos': downloads (with strict SHA-256 check) and builds spirv-cross,
      glslangValidator, and spirv-val from pinned tag vulkan-sdk-1.4.363.0 (tools/tool-sources.json).
    - Target 'all': builds both 'dxbc' and 'khronos'.

    Default Windows behavior (-Target dxbc, no -Rid, no -OutputDir) copies dxbc_compiler.exe
    directly to tools/dxbc_compiler.exe. When -Rid or -OutputDir is passed (or on Linux/macOS),
    outputs are copied to tools/<rid>/ (or -OutputDir).
#>
[CmdletBinding()]
param(
    [ValidateSet('dxbc', 'khronos', 'all')]
    [string]$Target = 'dxbc',

    [string]$Rid = '',

    [string]$OutputDir = '',

    [string]$Configuration = 'Release',

    [switch]$SkipDxbcOnError
)

$ErrorActionPreference = 'Stop'

$ToolsDir = $PSScriptRoot
$RepoRoot = Split-Path -Parent $ToolsDir
$BuildRoot = Join-Path $ToolsDir 'build'
$SourceCacheDir = Join-Path (Join-Path $ToolsDir 'build-cache') 'sources'
$DxbcCmakeDir = Join-Path $ToolsDir 'dxbc-spirv'
$SourcesManifest = Join-Path $ToolsDir 'tool-sources.json'

function Test-IsWindowsPlatform {
    if ($null -ne $IsWindows) { return [bool]$IsWindows }
    return [System.Environment]::OSVersion.Platform -eq [System.PlatformID]::Win32NT
}

function Test-IsMacOSPlatform {
    if ($null -ne $IsMacOS) { return [bool]$IsMacOS }
    return $false
}

function Get-HostRid {
    $Arch = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture
    $ArchPart = switch ($Arch) {
        'X64'   { 'x64' }
        'Arm64' { 'arm64' }
        default { $Arch.ToString().ToLowerInvariant() }
    }
    if (Test-IsWindowsPlatform) { return "win-$ArchPart" }
    if (Test-IsMacOSPlatform) { return "osx-$ArchPart" }
    return "linux-$ArchPart"
}

$OnWindows = Test-IsWindowsPlatform
$OnMacOS = Test-IsMacOSPlatform
$EffectiveRid = if ([string]::IsNullOrWhiteSpace($Rid)) { Get-HostRid } else { $Rid }
$ExeExt = if ($EffectiveRid.StartsWith('win-')) { '.exe' } else { '' }

# Preserve existing Windows default: -Target dxbc with no -Rid and no -OutputDir copies to tools/dxbc_compiler.exe.
$UseFlatWinOutput = $OnWindows -and $Target -eq 'dxbc' -and [string]::IsNullOrWhiteSpace($Rid) -and [string]::IsNullOrWhiteSpace($OutputDir)
$DestDir = if (-not [string]::IsNullOrWhiteSpace($OutputDir)) {
    if ([System.IO.Path]::IsPathRooted($OutputDir)) { $OutputDir } else { Join-Path $RepoRoot $OutputDir }
} elseif ($UseFlatWinOutput) {
    $ToolsDir
} else {
    Join-Path $ToolsDir $EffectiveRid
}

New-Item -ItemType Directory -Force -Path $DestDir | Out-Null
New-Item -ItemType Directory -Force -Path $BuildRoot | Out-Null

# Locate Visual Studio toolchain on Windows when needed.
$VsPath = $null
$VcVars = $null
$CmakeExe = (Get-Command cmake -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source)
$NinjaExe = (Get-Command ninja -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source)

if ($OnWindows) {
    $VsWhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $VsWhere) {
        $VsPath = & $VsWhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if (-not [string]::IsNullOrWhiteSpace($VsPath)) {
            $CandidateVcVars = Join-Path $VsPath 'VC\Auxiliary\Build\vcvars64.bat'
            if (Test-Path -LiteralPath $CandidateVcVars) { $VcVars = $CandidateVcVars }
            $VsCmake = Join-Path $VsPath 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe'
            $VsNinja = Join-Path $VsPath 'Common7\IDE\CommonExtensions\Microsoft\CMake\Ninja\ninja.exe'
            if (-not $CmakeExe -and (Test-Path -LiteralPath $VsCmake)) { $CmakeExe = $VsCmake }
            if (-not $NinjaExe -and (Test-Path -LiteralPath $VsNinja)) { $NinjaExe = $VsNinja }
        }
    }
}

if (-not $CmakeExe) {
    throw 'cmake was not found on PATH (or inside Visual Studio Build Tools on Windows).'
}

function Invoke-CMakeBuild {
    param(
        [string]$SourceDir,
        [string]$BuildDir,
        [string[]]$ConfigureArgs,
        [string[]]$BuildArgs
    )

    New-Item -ItemType Directory -Force -Path $BuildDir | Out-Null
    $GenArgs = @()
    if ($NinjaExe) {
        $GenArgs = @('-G', 'Ninja')
        if ($OnWindows) {
            $GenArgs += "-DCMAKE_MAKE_PROGRAM=$NinjaExe"
        }
    }

    if ($OnWindows -and $VcVars) {
        $BatPath = Join-Path $BuildDir '_sr_cmake_build.bat'
        $QuotedGenArgs = ($GenArgs | ForEach-Object { if ($_ -match '\s') { "`"$_`"" } else { $_ } }) -join ' '
        $QuotedCfgArgs = ($ConfigureArgs | ForEach-Object { if ($_ -match '\s') { "`"$_`"" } else { $_ } }) -join ' '
        $QuotedBldArgs = ($BuildArgs | ForEach-Object { if ($_ -match '\s') { "`"$_`"" } else { $_ } }) -join ' '
        $ConfigLine = "`"$CmakeExe`" -S `"$SourceDir`" -B `"$BuildDir`" $QuotedGenArgs $QuotedCfgArgs"
        $BuildLine = "`"$CmakeExe`" --build `"$BuildDir`" --config $Configuration $QuotedBldArgs"
        $BatContent = @(
            '@echo off',
            "call `"$VcVars`" >nul || exit /b 1",
            "$ConfigLine || exit /b 1",
            "$BuildLine || exit /b 1"
        )
        [System.IO.File]::WriteAllLines($BatPath, $BatContent, (New-Object System.Text.ASCIIEncoding))
        & cmd.exe /c "`"$BatPath`""
        if ($LASTEXITCODE -ne 0) {
            throw "CMake build failed in '$BuildDir' (exit code $LASTEXITCODE)."
        }
    } else {
        & $CmakeExe -S $SourceDir -B $BuildDir @GenArgs @ConfigureArgs
        if ($LASTEXITCODE -ne 0) {
            throw "CMake configure failed in '$BuildDir' (exit code $LASTEXITCODE)."
        }
        & $CmakeExe --build $BuildDir --config $Configuration @BuildArgs
        if ($LASTEXITCODE -ne 0) {
            throw "CMake build failed in '$BuildDir' (exit code $LASTEXITCODE)."
        }
    }
}

function Get-VerifiedTarball {
    param(
        [string]$Name,
        [string]$Url,
        [string]$ExpectedSha256
    )

    New-Item -ItemType Directory -Force -Path $SourceCacheDir | Out-Null
    $TarPath = Join-Path $SourceCacheDir "$Name.tar.gz"
    $NeedDownload = $true

    if (Test-Path -LiteralPath $TarPath) {
        $ExistingHash = (Get-FileHash -Path $TarPath -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($ExistingHash -eq $ExpectedSha256.ToLowerInvariant()) {
            $NeedDownload = $false
        } else {
            Remove-Item -LiteralPath $TarPath -Force
        }
    }

    if ($NeedDownload) {
        Write-Host "Downloading $Name from $Url ..."
        Invoke-WebRequest -Uri $Url -OutFile $TarPath -UseBasicParsing
    }

    $ActualHash = (Get-FileHash -Path $TarPath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($ActualHash -ne $ExpectedSha256.ToLowerInvariant()) {
        Remove-Item -LiteralPath $TarPath -Force -ErrorAction SilentlyContinue
        throw "SHA-256 mismatch for $Name! Expected $ExpectedSha256, got $ActualHash."
    }

    return $TarPath
}

function Expand-Tarball {
    param(
        [string]$TarPath,
        [string]$ExtractParent
    )

    if (Test-Path -LiteralPath $ExtractParent) {
        Remove-Item -LiteralPath $ExtractParent -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path $ExtractParent | Out-Null
    & tar -xzf $TarPath -C $ExtractParent
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to extract '$TarPath' (exit code $LASTEXITCODE)."
    }
    $FirstDir = Get-ChildItem -LiteralPath $ExtractParent -Directory | Select-Object -First 1
    if (-not $FirstDir) {
        throw "No top-level directory found inside '$TarPath'."
    }
    return $FirstDir.FullName
}

function Find-BuiltBinary {
    param(
        [string]$SearchRoot,
        [string[]]$CandidateNames
    )

    foreach ($N in $CandidateNames) {
        $Match = Get-ChildItem -LiteralPath $SearchRoot -Recurse -File -Filter $N -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($Match) { return $Match.FullName }
    }
    return $null
}

# 1. Build dxbc-spirv (dxbc_compiler + dxbc_disasm)
if ($Target -eq 'dxbc' -or $Target -eq 'all') {
    Write-Host "=== Building dxbc-spirv ($EffectiveRid) ==="
    $DxbcBuildDir = Join-Path $BuildRoot "dxbc-spirv-$EffectiveRid"
    try {
        Invoke-CMakeBuild -SourceDir $DxbcCmakeDir -BuildDir $DxbcBuildDir `
            -ConfigureArgs @("-DCMAKE_BUILD_TYPE=$Configuration") `
            -BuildArgs @()

        $BuiltCompiler = Find-BuiltBinary -SearchRoot $DxbcBuildDir -CandidateNames @("dxbc_compiler$ExeExt")
        if (-not $BuiltCompiler) {
            throw "dxbc_compiler$ExeExt was not produced in '$DxbcBuildDir'."
        }
        $DestCompiler = Join-Path $DestDir "dxbc_compiler$ExeExt"
        Copy-Item -LiteralPath $BuiltCompiler -Destination $DestCompiler -Force
        Write-Host "Built and copied dxbc_compiler$ExeExt ($((Get-Item -LiteralPath $DestCompiler).Length) bytes) to '$DestCompiler'."

        if (-not $UseFlatWinOutput) {
            $BuiltDisasm = Find-BuiltBinary -SearchRoot $DxbcBuildDir -CandidateNames @("dxbc_disasm$ExeExt")
            if ($BuiltDisasm) {
                $DestDisasm = Join-Path $DestDir "dxbc_disasm$ExeExt"
                Copy-Item -LiteralPath $BuiltDisasm -Destination $DestDisasm -Force
            }
        }
    } catch {
        if ($SkipDxbcOnError) {
            Write-Warning "dxbc-spirv build failed on $EffectiveRid (continuing due to -SkipDxbcOnError): $($_.Exception.Message)"
        } else {
            throw
        }
    }
}

# 2. Build Khronos tools from pinned source release tag (tools/tool-sources.json)
if ($Target -eq 'khronos' -or $Target -eq 'all') {
    if (-not (Test-Path -LiteralPath $SourcesManifest)) {
        throw "Sources manifest not found: '$SourcesManifest'."
    }
    $Manifest = Get-Content -LiteralPath $SourcesManifest -Raw | ConvertFrom-Json
    $SourcesRoot = Join-Path $BuildRoot 'khronos-src'
    $KhronosBuildRoot = Join-Path $BuildRoot "khronos-$EffectiveRid"
    New-Item -ItemType Directory -Force -Path $SourcesRoot | Out-Null

    $ExtraCmakeFlags = @("-DCMAKE_BUILD_TYPE=$Configuration")
    if ($OnWindows) {
        $ExtraCmakeFlags += '-DCMAKE_POLICY_DEFAULT_CMP0091=NEW'
        $ExtraCmakeFlags += '-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded'
    } elseif (-not $OnMacOS) {
        $ExtraCmakeFlags += '-DCMAKE_EXE_LINKER_FLAGS=-static-libstdc++ -static-libgcc'
    }

    # Fetch & verify all 4 tarballs
    $SrcDirs = @{}
    foreach ($Key in @('spirv-headers', 'spirv-cross', 'spirv-tools', 'glslang')) {
        $Entry = $Manifest.sources.$Key
        $Tar = Get-VerifiedTarball -Name "$Key-$($Manifest.tag)" -Url $Entry.url -ExpectedSha256 $Entry.sha256
        $SrcDirs[$Key] = Expand-Tarball -TarPath $Tar -ExtractParent (Join-Path $SourcesRoot $Key)
    }

    # 2a. SPIRV-Cross
    Write-Host "=== Building SPIRV-Cross ($($Manifest.tag), $EffectiveRid) ==="
    $ScBuild = Join-Path $KhronosBuildRoot 'spirv-cross'
    Invoke-CMakeBuild -SourceDir $SrcDirs['spirv-cross'] -BuildDir $ScBuild `
        -ConfigureArgs ($ExtraCmakeFlags + @('-DSPIRV_CROSS_CLI=ON', '-DSPIRV_CROSS_ENABLE_TESTS=OFF', '-DSPIRV_CROSS_SHARED=OFF', '-DSPIRV_CROSS_STATIC=ON', '-DSPIRV_CROSS_ENABLE_C_API=OFF')) `
        -BuildArgs @('--target', 'spirv-cross')
    $ScBin = Find-BuiltBinary -SearchRoot $ScBuild -CandidateNames @("spirv-cross$ExeExt")
    if (-not $ScBin) { throw "spirv-cross$ExeExt not found in '$ScBuild'." }
    Copy-Item -LiteralPath $ScBin -Destination (Join-Path $DestDir "spirv-cross$ExeExt") -Force
    Write-Host "Installed spirv-cross$ExeExt to '$DestDir'."

    # 2b. SPIRV-Tools (spirv-val)
    Write-Host "=== Building SPIRV-Tools spirv-val ($($Manifest.tag), $EffectiveRid) ==="
    $StBuild = Join-Path $KhronosBuildRoot 'spirv-tools'
    Invoke-CMakeBuild -SourceDir $SrcDirs['spirv-tools'] -BuildDir $StBuild `
        -ConfigureArgs ($ExtraCmakeFlags + @("-DSPIRV-Headers_SOURCE_DIR=$($SrcDirs['spirv-headers'])", '-DSPIRV_SKIP_TESTS=ON', '-DSPIRV_SKIP_EXECUTABLES=OFF', '-DSPIRV_TOOLS_BUILD_STATIC=ON', '-DSPIRV_WERROR=OFF')) `
        -BuildArgs @('--target', 'spirv-val')
    $SvBin = Find-BuiltBinary -SearchRoot $StBuild -CandidateNames @("spirv-val$ExeExt")
    if (-not $SvBin) { throw "spirv-val$ExeExt not found in '$StBuild'." }
    Copy-Item -LiteralPath $SvBin -Destination (Join-Path $DestDir "spirv-val$ExeExt") -Force
    Write-Host "Installed spirv-val$ExeExt to '$DestDir'."

    # 2c. glslang (glslangValidator)
    Write-Host "=== Building glslang ($($Manifest.tag), $EffectiveRid) ==="
    $GlBuild = Join-Path $KhronosBuildRoot 'glslang'
    Invoke-CMakeBuild -SourceDir $SrcDirs['glslang'] -BuildDir $GlBuild `
        -ConfigureArgs ($ExtraCmakeFlags + @('-DENABLE_OPT=OFF', '-DENABLE_HLSL=OFF', '-DBUILD_TESTING=OFF', '-DALLOW_EXTERNAL_SPIRV_TOOLS=OFF')) `
        -BuildArgs @('--target', 'glslang-standalone')
    $GlBin = Find-BuiltBinary -SearchRoot $GlBuild -CandidateNames @("glslangValidator$ExeExt", "glslang$ExeExt")
    if (-not $GlBin) { throw "glslangValidator$ExeExt / glslang$ExeExt not found in '$GlBuild'." }
    Copy-Item -LiteralPath $GlBin -Destination (Join-Path $DestDir "glslangValidator$ExeExt") -Force
    Write-Host "Installed glslangValidator$ExeExt to '$DestDir'."
}
