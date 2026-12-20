<#
.SYNOPSIS
  Builds ShaderRipper's vendored dxbc_compiler.exe (and dxbc_disasm.exe) from
  third_party/dxbc-spirv with the static CRT (/MT) and copies dxbc_compiler.exe
  to tools/. Uses relative paths only.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"

$toolsDir = $PSScriptRoot
$repoRoot = Split-Path -Parent $toolsDir
$srcDir = Join-Path $repoRoot "third_party\dxbc-spirv"
$buildDir = Join-Path $srcDir "build-native"

if (-not (Test-Path (Join-Path $srcDir "tools\dxbc_compiler.cpp"))) {
    throw "Vendored dxbc-spirv sources not found at '$srcDir'."
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path $vswhere)) {
    throw "vswhere.exe not found at '$vswhere'. Install Visual Studio or Visual Studio Build Tools with the C++ desktop workload."
}

$vsPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if ([string]::IsNullOrWhiteSpace($vsPath)) {
    throw "No Visual Studio installation with VC.Tools.x86.x64 found. Install 'Desktop development with C++'."
}

$vcvars = Join-Path $vsPath "VC\Auxiliary\Build\vcvars64.bat"
if (-not (Test-Path $vcvars)) {
    throw "vcvars64.bat not found at '$vcvars'."
}

Write-Host "Using Visual Studio: $vsPath"

New-Item -ItemType Directory -Force -Path $buildDir | Out-Null

# Collect library sources matching meson.build
$libSources = @()
foreach ($sub in @("sm3", "dxbc", "spirv", "ir", "util")) {
    $subPath = Join-Path $srcDir $sub
    $libSources += Get-ChildItem -Path $subPath -Recurse -Filter "*.cpp" | Sort-Object FullName | ForEach-Object { $_.FullName }
}

$compilerMain = Join-Path $srcDir "tools\dxbc_compiler.cpp"
$disasmMain = Join-Path $srcDir "tools\dxbc_disasm.cpp"

# Prefer Ninja bundled with Visual Studio if available
$ninjaExe = Join-Path $vsPath "Common7\IDE\CommonExtensions\Microsoft\CMake\Ninja\ninja.exe"
$useNinja = Test-Path $ninjaExe

$cflags = "/nologo /std:c++17 /O2 /W2 /EHsc /GR- /MT /DDXBC_SPV_ENABLE_SM3 /DDXBC_SPV_ENABLE_SM5 /DDXBC_SPV_ENABLE_SPIRV /I`"$srcDir`""

if ($useNinja) {
    Write-Host "Using Ninja: $ninjaExe"
    $escapeNinja = { param($p) $p -replace "\\", "/" -replace ":", '$:' }

    $ninjaLines = @(
        "rule cxx",
        "  command = cl $cflags /c `$in /Fo`$out",
        "  description = CXX `$in",
        "rule link",
        "  command = link /nologo /OUT:`$out `$in",
        "  description = LINK `$out",
        ""
    )

    $libObjs = @()
    foreach ($src in $libSources) {
        $rel = $src.Substring($srcDir.Length + 1)
        $objName = ($rel -replace "[\\/]", "_") + ".obj"
        $libObjs += $objName
        $ninjaLines += "build ${objName}: cxx $(& $escapeNinja $src)"
    }

    $ninjaLines += "build tools_dxbc_compiler.cpp.obj: cxx $(& $escapeNinja $compilerMain)"
    $ninjaLines += "build tools_dxbc_disasm.cpp.obj: cxx $(& $escapeNinja $disasmMain)"
    $joinedObjs = ($libObjs -join " ")
    $ninjaLines += "build dxbc_compiler.exe: link tools_dxbc_compiler.cpp.obj $joinedObjs"
    $ninjaLines += "build dxbc_disasm.exe: link tools_dxbc_disasm.cpp.obj $joinedObjs"
    $ninjaLines += "default dxbc_compiler.exe dxbc_disasm.exe"

    $ninjaFile = Join-Path $buildDir "build.ninja"
    [System.IO.File]::WriteAllLines($ninjaFile, $ninjaLines, (New-Object System.Text.UTF8Encoding($false)))

    $batLines = @(
        "@echo off",
        "call `"$vcvars`" >nul || exit /b 1",
        "cd /d `"$buildDir`" || exit /b 1",
        "`"$ninjaExe`" || exit /b 1"
    )
    $batFile = Join-Path $buildDir "run_build.bat"
    [System.IO.File]::WriteAllLines($batFile, $batLines, (New-Object System.Text.ASCIIEncoding))
} else {
    Write-Host "Ninja not found; falling back to direct cl.exe/link.exe build."
    $objList = @()
    $batLines = @(
        "@echo off",
        "call `"$vcvars`" >nul || exit /b 1",
        "cd /d `"$buildDir`" || exit /b 1"
    )
    foreach ($src in $libSources) {
        $rel = $src.Substring($srcDir.Length + 1)
        $objName = ($rel -replace "[\\/]", "_") + ".obj"
        $objList += $objName
        $batLines += "cl $cflags /c `"$src`" /Fo`"$objName`" || exit /b 1"
    }
    $batLines += "cl $cflags /c `"$compilerMain`" /Fo`"tools_dxbc_compiler.cpp.obj`" || exit /b 1"
    $batLines += "cl $cflags /c `"$disasmMain`" /Fo`"tools_dxbc_disasm.cpp.obj`" || exit /b 1"
    $joinedObjs = ($objList | ForEach-Object { "`"$_`"" }) -join " "
    $batLines += "link /nologo /OUT:`"dxbc_compiler.exe`" `"tools_dxbc_compiler.cpp.obj`" $joinedObjs || exit /b 1"
    $batLines += "link /nologo /OUT:`"dxbc_disasm.exe`" `"tools_dxbc_disasm.cpp.obj`" $joinedObjs || exit /b 1"

    $batFile = Join-Path $buildDir "run_build.bat"
    [System.IO.File]::WriteAllLines($batFile, $batLines, (New-Object System.Text.ASCIIEncoding))
}

& cmd.exe /c "`"$batFile`""
if ($LASTEXITCODE -ne 0) {
    throw "Native build failed with exit code $LASTEXITCODE."
}

$builtCompiler = Join-Path $buildDir "dxbc_compiler.exe"
$destCompiler = Join-Path $toolsDir "dxbc_compiler.exe"
Copy-Item -Path $builtCompiler -Destination $destCompiler -Force

$size = (Get-Item $destCompiler).Length
Write-Host "Built and copied dxbc_compiler.exe ($size bytes) to '$destCompiler'."
