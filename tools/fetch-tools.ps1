<#
.SYNOPSIS
    Cross-platform fetcher (PowerShell 7+ on Windows/Linux/macOS, Windows PowerShell 5.1 on Windows).
    By default downloads tools/classdata.tpk and verifies SHA-256 against tools/classdata.sha256.
    With -NativeSources, downloads and verifies the pinned Khronos source archives listed in
    tools/tool-sources.json into tools/build-cache/sources/.
#>
[CmdletBinding()]
param(
    [string]$Url = 'https://nightly.link/AssetRipper/Tpk/workflows/type_tree_tpk/master/lz4_file.zip',
    [switch]$AllowUpdatedHash,
    [switch]$NativeSources
)

$ErrorActionPreference = 'Stop'

$ToolsDir = $PSScriptRoot

if ($NativeSources) {
    $ManifestPath = Join-Path $ToolsDir 'tool-sources.json'
    if (-not (Test-Path -LiteralPath $ManifestPath)) {
        throw "Sources manifest not found: '$ManifestPath'."
    }
    $Manifest = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
    $CacheDir = Join-Path (Join-Path $ToolsDir 'build-cache') 'sources'
    New-Item -ItemType Directory -Force -Path $CacheDir | Out-Null

    foreach ($Key in @('spirv-headers', 'spirv-cross', 'spirv-tools', 'glslang')) {
        $Entry = $Manifest.sources.$Key
        $Dest = Join-Path $CacheDir "$Key-$($Manifest.tag).tar.gz"
        Write-Host "Fetching $Key ($($Manifest.tag))..."
        Invoke-WebRequest -Uri $Entry.url -OutFile $Dest -UseBasicParsing
        $Actual = (Get-FileHash -Path $Dest -Algorithm SHA256).Hash.ToLowerInvariant()
        $Expected = $Entry.sha256.ToLowerInvariant()
        if ($Actual -ne $Expected) {
            Remove-Item -LiteralPath $Dest -Force -ErrorAction SilentlyContinue
            throw "SHA-256 mismatch for $Key! Expected $Expected, got $Actual."
        }
        Write-Host "  OK ($((Get-Item -LiteralPath $Dest).Length) B, SHA-256 verified)"
    }
    return
}

$DestTpk = Join-Path $ToolsDir 'classdata.tpk'
$HashFile = Join-Path $ToolsDir 'classdata.sha256'

if (-not (Test-Path -LiteralPath $HashFile)) {
    throw "Expected hash file not found: '$HashFile'."
}

$ExpectedHash = (Get-Content -LiteralPath $HashFile -Raw).Trim().ToUpperInvariant()

$TmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ('sr_fetch_tpk_' + [System.Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $TmpDir | Out-Null

try {
    $ZipPath = Join-Path $TmpDir 'lz4_file.zip'
    Write-Host "Downloading $Url ..."
    Invoke-WebRequest -Uri $Url -OutFile $ZipPath -UseBasicParsing

    $ExtractDir = Join-Path $TmpDir 'extracted'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::ExtractToDirectory($ZipPath, $ExtractDir)

    $TpkCandidate = Get-ChildItem -LiteralPath $ExtractDir -Recurse -Filter '*.tpk' | Select-Object -First 1
    if (-not $TpkCandidate) {
        throw 'No .tpk file found inside downloaded archive.'
    }

    $ActualHash = (Get-FileHash -Path $TpkCandidate.FullName -Algorithm SHA256).Hash.ToUpperInvariant()
    Write-Host "Expected SHA-256: $ExpectedHash"
    Write-Host "Actual   SHA-256: $ActualHash"

    if ($ActualHash -ne $ExpectedHash) {
        if ($AllowUpdatedHash) {
            Write-Warning 'SHA-256 mismatch (upstream nightly may have rolled). Installing anyway due to -AllowUpdatedHash.'
        } else {
            throw 'SHA-256 mismatch! Refusing to install unverified file. Inspect the upstream update or re-run with -AllowUpdatedHash.'
        }
    }

    Copy-Item -LiteralPath $TpkCandidate.FullName -Destination $DestTpk -Force
    Write-Host "Installed '$DestTpk' ($((Get-Item -LiteralPath $DestTpk).Length) bytes)."
} finally {
    if (Test-Path -LiteralPath $TmpDir) {
        Remove-Item -LiteralPath $TmpDir -Recurse -Force
    }
}
