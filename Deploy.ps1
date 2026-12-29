<#
.SYNOPSIS
    Builds the Category Parameter Export plugin and (re)deploys it to Navisworks Manage 2027.

.DESCRIPTION
    1. Builds src\CategoryParameterExport (Release, .NET Framework 4.8, x64) with the dotnet SDK
       against the Navisworks 2027 API DLLs.
    2. Waits until Navisworks (Roamer.exe) is closed - a running Navisworks locks the plugin DLL.
    3. Backs up the currently deployed bundle to .\_deploy_backups\<timestamp>\ (last 5 kept).
    4. Overwrites the bundle in %APPDATA%\Autodesk\ApplicationPlugins\CategoryParameterExport.bundle
       with the new build, then verifies every copied file by SHA-256.
    5. Appends one row per file to .\deploy_log.csv.

    Per-user location: no administrator rights needed.

.PARAMETER DryRun
    Build and show what would be copied, without touching the deployed bundle.

.PARAMETER SkipBuild
    Deploy the existing build output without rebuilding.

.PARAMETER Uninstall
    Move the deployed bundle into .\_deploy_backups\ (nothing is deleted permanently).

.PARAMETER NavisworksDir
    Navisworks Manage 2027 install folder (API DLLs are referenced from here at build time).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\Deploy.ps1
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\Deploy.ps1 -DryRun
#>
[CmdletBinding()]
param(
    [switch]$DryRun,
    [switch]$SkipBuild,
    [switch]$Uninstall,
    [string]$NavisworksDir = 'C:\Program Files\Autodesk\Navisworks Manage 2027'
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$Root       = $PSScriptRoot
$ProjectDir = Join-Path $Root 'src\CategoryParameterExport'
$Project    = Join-Path $ProjectDir 'CategoryParameterExport.csproj'
$BuildOut   = Join-Path $ProjectDir 'bin\Release'
$Template   = Join-Path $Root 'bundle\PackageContents.xml'
$BundleName = 'CategoryParameterExport.bundle'
$BundleDir  = Join-Path $env:APPDATA "Autodesk\ApplicationPlugins\$BundleName"
$ContentDir = Join-Path $BundleDir 'Contents\CategoryParameterExport'
$BackupRoot = Join-Path $Root '_deploy_backups'
$LogCsv     = Join-Path $Root 'deploy_log.csv'
$Stamp      = Get-Date -Format 'yyyyMMdd-HHmmss'

function Write-Step([string]$Text) { Write-Host ''; Write-Host "==> $Text" -ForegroundColor Cyan }
function Write-Ok([string]$Text)   { Write-Host "    $Text" -ForegroundColor Green }
function Write-Warn2([string]$Text){ Write-Host "    $Text" -ForegroundColor Yellow }

function Add-LogRow([string]$Version, [string]$File, [string]$Source, [string]$Destination, [string]$Hash, [string]$Action, [string]$Result) {
    $row = [pscustomobject]@{
        Timestamp   = (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')
        Version     = $Version
        File        = $File
        Source      = $Source
        Destination = $Destination
        SHA256      = $Hash
        Action      = $Action
        Result      = $Result
    }
    $row | Export-Csv -Path $LogCsv -Append -NoTypeInformation -Encoding UTF8
}

# SHA-256 through .NET, not Get-FileHash: Windows PowerShell 5.1 started from a PowerShell 7 window can lose
# Get-FileHash (a script function of its Utility module) and stop the deploy after the first file is copied.
function Get-Sha256([string]$Path) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $stream = [System.IO.File]::OpenRead($Path)
        try { return ([System.BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-', '') }
        finally { $stream.Dispose() }
    }
    finally { $sha.Dispose() }
}

function Get-ProjectVersion {
    [xml]$x = Get-Content -LiteralPath $Project -Raw
    $v = $x.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1
    if (-not $v) { throw "No <Version> in $Project" }
    return [string]$v
}

function Wait-NavisworksClosed {
    while ($true) {
        $procs = @(Get-Process -Name 'Roamer' -ErrorAction SilentlyContinue)
        if ($procs.Count -eq 0) { return }
        Write-Warn2 "Navisworks is running (Roamer.exe, $($procs.Count) instance(s)). It locks the plugin DLL."
        $answer = Read-Host '    Save your work, close Navisworks, then press Enter to continue (Q = quit)'
        if ($answer -match '^[Qq]') { throw 'Deployment canceled: Navisworks still running.' }
    }
}

function Backup-Bundle([string]$Reason) {
    if (-not (Test-Path -LiteralPath $BundleDir)) { return $null }
    $dest = Join-Path $BackupRoot "$Stamp-$Reason"
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    Copy-Item -LiteralPath $BundleDir -Destination $dest -Recurse -Force
    # Keep the 5 most recent backups.
    Get-ChildItem -LiteralPath $BackupRoot -Directory | Sort-Object Name -Descending |
        Select-Object -Skip 5 | ForEach-Object { Remove-Item -LiteralPath $_.FullName -Recurse -Force }
    return $dest
}

$version = $null
try {
    $version = Get-ProjectVersion
    Write-Host "Category Parameter Export - deploy v$version" -ForegroundColor White
    Write-Host "Target: $BundleDir"

    # ------------------------------------------------------------------ uninstall
    if ($Uninstall) {
        Write-Step 'Uninstall'
        if (-not (Test-Path -LiteralPath $BundleDir)) { Write-Ok 'Nothing deployed.'; exit 0 }
        Wait-NavisworksClosed
        $b = Backup-Bundle 'uninstall'
        Remove-Item -LiteralPath $BundleDir -Recurse -Force
        Add-LogRow $version $BundleName $BundleDir $b '' 'uninstall' 'OK'
        Write-Ok "Bundle removed. Copy kept in: $b"
        exit 0
    }

    # ------------------------------------------------------------------ build
    if (-not $SkipBuild) {
        Write-Step 'Build'
        if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'dotnet SDK not found. Install the .NET 10 SDK: winget install --id Microsoft.DotNet.SDK.10 -e (or https://dotnet.microsoft.com/download), then open a new window.' }
        $api = Join-Path $NavisworksDir 'Autodesk.Navisworks.Api.dll'
        if (-not (Test-Path -LiteralPath $api)) { throw "Navisworks API not found: $api (use -NavisworksDir)." }
        & dotnet build $Project -c Release -nologo -v minimal "-p:NavisworksDir=$NavisworksDir"
        if ($LASTEXITCODE -ne 0) { throw "Build failed (exit code $LASTEXITCODE). Nothing was deployed." }
        Write-Ok 'Build succeeded.'
    }

    $dll = Join-Path $BuildOut 'CategoryParameterExport.dll'
    if (-not (Test-Path -LiteralPath $dll)) { throw "Build output missing: $dll" }

    # Plan: every file that will be written.
    $plan = New-Object System.Collections.Generic.List[object]
    foreach ($name in @('CategoryParameterExport.dll', 'CategoryParameterExport.pdb')) {
        $src = Join-Path $BuildOut $name
        if (Test-Path -LiteralPath $src) {
            $plan.Add([pscustomobject]@{ Name = $name; Source = $src; Dest = (Join-Path $ContentDir $name) })
        }
    }
    # Ribbon layout and icons (AVA Tools tab): bundle\Contents\* next to the DLL and again in en-US\
    # (Navisworks reads the ribbon XAML from the plugin folder or its UI-language sub-folder).
    $contentSrc = Join-Path $Root 'bundle\Contents'
    if (Test-Path -LiteralPath $contentSrc) {
        foreach ($f in @(Get-ChildItem -LiteralPath $contentSrc -Recurse -File)) {
            $rel = $f.FullName.Substring($contentSrc.Length).TrimStart('\')
            foreach ($sub in @('', 'en-US')) {
                $destDir = if ($sub) { Join-Path $ContentDir $sub } else { $ContentDir }
                $label = if ($sub) { "$sub\$rel" } else { $rel }
                $plan.Add([pscustomobject]@{ Name = $label; Source = $f.FullName; Dest = (Join-Path $destDir $rel) })
            }
        }
    }
    $pkgTemp = Join-Path $env:TEMP "PackageContents-$Stamp.xml"
    (Get-Content -LiteralPath $Template -Raw).Replace('__VERSION__', $version) |
        Set-Content -LiteralPath $pkgTemp -Encoding UTF8
    $plan.Add([pscustomobject]@{ Name = 'PackageContents.xml'; Source = $pkgTemp; Dest = (Join-Path $BundleDir 'PackageContents.xml') })

    Write-Step ($(if ($DryRun) { 'Dry run - files that would be written' } else { 'Files to deploy' }))
    foreach ($p in $plan) {
        $state = if (Test-Path -LiteralPath $p.Dest) { 'overwrite' } else { 'new' }
        Write-Host ("    [{0,-9}] {1}" -f $state, $p.Dest)
    }
    if ($DryRun) {
        foreach ($p in $plan) { Add-LogRow $version $p.Name $p.Source $p.Dest '' 'dry-run' 'not copied' }
        Write-Ok "Dry run only. Log: $LogCsv"
        exit 0
    }

    # ------------------------------------------------------------------ deploy
    Write-Step 'Deploy'
    Wait-NavisworksClosed
    $backup = Backup-Bundle ("before-v$version")
    if ($backup) { Write-Ok "Previous bundle backed up to: $backup" }

    New-Item -ItemType Directory -Force -Path $ContentDir | Out-Null
    $failed = 0
    foreach ($p in $plan) {
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $p.Dest) | Out-Null
        Copy-Item -LiteralPath $p.Source -Destination $p.Dest -Force
        $h1 = Get-Sha256 $p.Source
        $h2 = Get-Sha256 $p.Dest
        $ok = $h1 -eq $h2
        if (-not $ok) { $failed++ }
        Add-LogRow $version $p.Name $p.Source $p.Dest $h2 'copy' $(if ($ok) { 'OK' } else { 'HASH MISMATCH' })
        if ($ok) { Write-Ok "OK  $($p.Name)" } else { Write-Host "    FAIL $($p.Name) - hash mismatch" -ForegroundColor Red }
    }
    Remove-Item -LiteralPath $pkgTemp -Force -ErrorAction SilentlyContinue
    if ($failed -gt 0) { throw "$failed file(s) failed verification. See $LogCsv" }

    Write-Step 'Done'
    Write-Ok "v$version deployed and verified (SHA-256)."
    Write-Ok 'Start Navisworks Manage 2027 > AVA Tools tab > Data Export.'
    Write-Ok "Log: $LogCsv"
    exit 0
}
catch {
    Write-Host ''
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    try { Add-LogRow $(if ($version) { $version } else { '?' }) '' '' '' '' 'error' $_.Exception.Message } catch { }
    exit 1
}
