<#
.SYNOPSIS
    Publishes ShaderRipper.App and ShaderRipper.Cli (self-contained, no trimming, no NativeAOT)
    for one or more Runtime Identifiers (RIDs) and packages each into a .zip archive.

.DESCRIPTION
    Compatible with PowerShell 7+ (Windows, Linux, macOS) and Windows PowerShell 5.1.

    IMPORTANT LIMITATIONS:
    - Archives produced as .zip do NOT preserve POSIX executable permission bits cleanly on
      Linux/macOS. ShaderRipper sets executable bits on bundled tools at startup via
      File.SetUnixFileMode as a safety net.
    - Proper .tar.gz archives with Unix permission bits and the macOS .app bundle can only
      be produced reliably on Linux/macOS (planned for CI in the next stage).

.EXAMPLE
    pwsh ./scripts/publish.ps1 -Rid all -Configuration Release
    pwsh ./scripts/publish.ps1 -Rid linux-x64
#>
param(
    [ValidateSet('win-x64', 'linux-x64', 'osx-arm64', 'osx-x64', 'all')]
    [string]$Rid = 'all',

    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = Split-Path -Parent $ScriptDir
$ArtifactsRoot = Join-Path $RepoRoot 'artifacts'
$AppProject = Join-Path $RepoRoot 'ShaderRipper.App/ShaderRipper.App.csproj'
$CliProject = Join-Path $RepoRoot 'ShaderRipper.Cli/ShaderRipper.Cli.csproj'
$NoticesFile = Join-Path $RepoRoot 'THIRD_PARTY_NOTICES.txt'

if ($Rid -eq 'all') {
    $TargetRids = @('win-x64', 'linux-x64', 'osx-arm64', 'osx-x64')
} else {
    $TargetRids = @($Rid)
}

# Ensure System.IO.Compression.FileSystem is loaded for ZipFile on Windows PowerShell 5.1.
Add-Type -AssemblyName System.IO.Compression.FileSystem

New-Item -ItemType Directory -Path $ArtifactsRoot -Force | Out-Null

Write-Host "Publishing ShaderRipper ($Configuration) for: $($TargetRids -join ', ')"
Write-Host "Note: .tar.gz archives with Unix permission bits and macOS .app bundles can only be produced accurately on Linux/macOS (CI)."
Write-Host "      On Linux/macOS, ShaderRipper sets executable bits on bundled tools at startup as a safety net."
Write-Host ""

$SummaryRows = @()

foreach ($TargetRid in $TargetRids) {
    Write-Host "=== [$TargetRid] ==="
    $OutDir = Join-Path $ArtifactsRoot $TargetRid
    $ZipPath = Join-Path $ArtifactsRoot "ShaderRipper-$TargetRid.zip"

    if (Test-Path -LiteralPath $OutDir) {
        Remove-Item -LiteralPath $OutDir -Recurse -Force
    }
    if (Test-Path -LiteralPath $ZipPath) {
        Remove-Item -LiteralPath $ZipPath -Force
    }
    New-Item -ItemType Directory -Path $OutDir -Force | Out-Null

    Write-Host "  Publishing App..."
    & dotnet publish $AppProject `
        -c $Configuration `
        -r $TargetRid `
        --self-contained true `
        -p:PublishTrimmed=false `
        -p:PublishAot=false `
        -o $OutDir `
        -v quiet
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed for ShaderRipper.App ($TargetRid) with exit code $LASTEXITCODE"
    }

    Write-Host "  Publishing CLI..."
    & dotnet publish $CliProject `
        -c $Configuration `
        -r $TargetRid `
        --self-contained true `
        -p:PublishTrimmed=false `
        -p:PublishAot=false `
        -o $OutDir `
        -v quiet
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed for ShaderRipper.Cli ($TargetRid) with exit code $LASTEXITCODE"
    }

    if (Test-Path -LiteralPath $NoticesFile) {
        Copy-Item -LiteralPath $NoticesFile -Destination (Join-Path $OutDir 'THIRD_PARTY_NOTICES.txt') -Force
    }

    # Copy native tools under tools/<rid>/ when available.
    $RidToolsSrc = Join-Path (Join-Path $RepoRoot 'tools') $TargetRid
    $DestRidTools = Join-Path (Join-Path $OutDir 'tools') $TargetRid
    $ToolFilesCopied = 0

    if ((Test-Path -LiteralPath $RidToolsSrc) -and ((Get-ChildItem -LiteralPath $RidToolsSrc -File -ErrorAction SilentlyContinue).Count -gt 0)) {
        New-Item -ItemType Directory -Path $DestRidTools -Force | Out-Null
        $SrcFiles = Get-ChildItem -LiteralPath $RidToolsSrc -File
        foreach ($F in $SrcFiles) {
            Copy-Item -LiteralPath $F.FullName -Destination (Join-Path $DestRidTools $F.Name) -Force
            $ToolFilesCopied++
        }
        Write-Host "  Copied $ToolFilesCopied native tool file(s) from tools/$TargetRid/."
    } elseif ($TargetRid -eq 'win-x64') {
        $FlatWinExes = Get-ChildItem -LiteralPath (Join-Path $RepoRoot 'tools') -Filter '*.exe' -File -ErrorAction SilentlyContinue
        if ($FlatWinExes.Count -gt 0) {
            New-Item -ItemType Directory -Path $DestRidTools -Force | Out-Null
            foreach ($F in $FlatWinExes) {
                Copy-Item -LiteralPath $F.FullName -Destination (Join-Path $DestRidTools $F.Name) -Force
                $ToolFilesCopied++
            }
            Write-Host "  Copied $ToolFilesCopied Windows native tool(s) from tools/*.exe into tools/win-x64/."
        }
    }

    # Remove stale flat Windows .exe files if accidentally copied for non-Windows RIDs.
    if (-not $TargetRid.StartsWith('win-')) {
        $FlatOutTools = Join-Path $OutDir 'tools'
        if (Test-Path -LiteralPath $FlatOutTools) {
            $StaleExes = Get-ChildItem -LiteralPath $FlatOutTools -Filter '*.exe' -File -ErrorAction SilentlyContinue
            foreach ($E in $StaleExes) {
                Remove-Item -LiteralPath $E.FullName -Force
            }
        }
    }

    if ($ToolFilesCopied -eq 0) {
        Write-Warning "Native tools for '$TargetRid' were NOT found under tools/$TargetRid/. The package will still run, but DXBC conversion will fall back to disassembly stubs and SPIR-V/GLSL conversions will report missing tools until the user places native binaries in tools/$TargetRid/, configures them in Settings, or installs them on PATH."
    }

    # Inspect Avalonia native assets included in the published directory.
    $NativePatterns = @('*SkiaSharp*', '*HarfBuzzSharp*', '*AvaloniaNative*', '*av_libglesv2*')
    $NativeAssets = Get-ChildItem -LiteralPath $OutDir -Recurse -File | Where-Object {
        $Name = $_.Name
        $IsNativeExt = $Name -match '\.(dll|so|dylib)$' -or $Name -match '\.so\.\d'
        if (-not $IsNativeExt) { return $false }
        foreach ($Pat in $NativePatterns) {
            if ($Name -like $Pat) { return $true }
        }
        return $false
    } | Select-Object -ExpandProperty Name | Sort-Object -Unique

    Write-Host "  Packaging $ZipPath..."
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $OutDir,
        $ZipPath,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $false)

    $ZipInfo = Get-Item -LiteralPath $ZipPath
    $SizeMb = [Math]::Round($ZipInfo.Length / 1MB, 2)
    $AssetsText = if ($NativeAssets.Count -gt 0) { $NativeAssets -join ', ' } else { 'NONE' }

    Write-Host "  Done: $SizeMb MB | Native tools: $ToolFilesCopied | Avalonia native: $($NativeAssets.Count)"
    Write-Host ""

    $SummaryRows += [PSCustomObject]@{
        Rid            = $TargetRid
        ZipSizeMB      = $SizeMb
        ZipBytes       = $ZipInfo.Length
        NativeTools    = $ToolFilesCopied
        AvaloniaNative = $AssetsText
    }
}

Write-Host "=== Publish Summary ==="
$SummaryRows | Format-Table -Property Rid, ZipSizeMB, NativeTools, AvaloniaNative -AutoSize
