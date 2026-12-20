<#
.SYNOPSIS
  Downloads tools/classdata.tpk from AssetRipper/Tpk and verifies its SHA-256
  against tools/classdata.sha256.
.DESCRIPTION
  AssetRipper/Tpk tooling is MIT-licensed, but AssetRipper/TypeTreeDumps (the
  bundled data) has no explicit license file, so classdata.tpk is not committed
  to this repository. Run this script once locally if you need ClassDatabase
  parsing for stripped player builds without embedded TypeTrees.
#>
[CmdletBinding()]
param(
    [string]$Url = "https://nightly.link/AssetRipper/Tpk/workflows/type_tree_tpk/master/lz4_file.zip",
    [switch]$AllowUpdatedHash
)

$ErrorActionPreference = "Stop"

$toolsDir = $PSScriptRoot
$destTpk = Join-Path $toolsDir "classdata.tpk"
$hashFile = Join-Path $toolsDir "classdata.sha256"

if (-not (Test-Path $hashFile)) {
    throw "Expected hash file not found: '$hashFile'."
}

$expectedHash = (Get-Content $hashFile -Raw).Trim().ToUpperInvariant()

$tmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ("sr_fetch_tpk_" + [System.Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null

try {
    $zipPath = Join-Path $tmpDir "lz4_file.zip"
    Write-Host "Downloading $Url ..."
    Invoke-WebRequest -Uri $Url -OutFile $zipPath -UseBasicParsing

    $extractDir = Join-Path $tmpDir "extracted"
    Expand-Archive -Path $zipPath -DestinationPath $extractDir -Force

    $tpkCandidate = Get-ChildItem -Path $extractDir -Recurse -Filter "*.tpk" | Select-Object -First 1
    if (-not $tpkCandidate) {
        throw "No .tpk file found inside downloaded archive."
    }

    $actualHash = (Get-FileHash -Path $tpkCandidate.FullName -Algorithm SHA256).Hash.ToUpperInvariant()
    Write-Host "Expected SHA-256: $expectedHash"
    Write-Host "Actual   SHA-256: $actualHash"

    if ($actualHash -ne $expectedHash) {
        if ($AllowUpdatedHash) {
            Write-Warning "SHA-256 mismatch (upstream nightly may have rolled). Installing anyway due to -AllowUpdatedHash."
        } else {
            throw "SHA-256 mismatch! Refusing to install unverified file. Inspect the upstream update or re-run with -AllowUpdatedHash."
        }
    }

    Copy-Item -Path $tpkCandidate.FullName -Destination $destTpk -Force
    Write-Host "Installed '$destTpk' ($((Get-Item $destTpk).Length) bytes)."
} finally {
    if (Test-Path $tmpDir) {
        Remove-Item -Path $tmpDir -Recurse -Force
    }
}
