[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($root)) {
    $root = Split-Path -Parent $MyInvocation.MyCommand.Path
}
$root = (Resolve-Path -LiteralPath $root).ProviderPath

# Only build/publish/packaging byproducts are listed here. Source files, project files
# (.csproj/.wixproj/.sln), the WiX source (.wxs), README, tools, and the NuGet cache are
# never touched.
$candidates = New-Object System.Collections.Generic.List[string]
$candidates.Add((Join-Path $root 'publish'))
$candidates.Add((Join-Path $root 'dist'))
$candidates.Add((Join-Path $root 'artifacts'))
$candidates.Add((Join-Path $root 'bin'))
$candidates.Add((Join-Path $root 'obj'))

$sourceRoot = Join-Path $root 'source'
if (Test-Path -LiteralPath $sourceRoot) {
    # Every project's bin/ and obj/ folder, including the WiX project under source\Installer
    # and the native iOS alert build output under ios\VeronicaAlert\bin.
    $binObjDirs = Get-ChildItem -LiteralPath $sourceRoot -Recurse -Directory -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -ieq 'bin' -or $_.Name -ieq 'obj' }
    foreach ($dir in $binObjDirs) { $candidates.Add($dir.FullName) }
}

$targets = @()
$seen = @{}
foreach ($candidate in $candidates) {
    $full = [System.IO.Path]::GetFullPath($candidate)
    if (-not (Test-Path -LiteralPath $full)) { continue }
    if (-not $seen.ContainsKey($full)) {
        $seen[$full] = $true
        $targets += $full
    }
}
$targets = @($targets | Sort-Object)
# Drop any target nested inside another selected target so each path is removed once.
$effective = New-Object System.Collections.Generic.List[string]
foreach ($candidate in $targets) {
    $nested = $false
    foreach ($parent in $effective) {
        $prefix = $parent.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
        if ($candidate.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            $nested = $true
            break
        }
    }
    if (-not $nested) { $effective.Add($candidate) }
}
$targets = @($effective)

function Get-RelativePath([string]$FullPath) {
    if ($FullPath.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)) {
        $relative = $FullPath.Substring($root.Length)
        if ($relative.StartsWith('\') -or $relative.StartsWith('/')) {
            $relative = $relative.Substring(1)
        }
        return $relative
    }
    return $FullPath
}

Write-Host ''
Write-Host 'Build/publish/packaging artifacts to remove:' -ForegroundColor Yellow
if ($targets.Count -eq 0) {
    Write-Host '  (none found; workspace is already clean.)'
    Write-Host ''
    Write-Host 'Clean complete. Nothing to remove.' -ForegroundColor Green
    exit 0
}

foreach ($target in $targets) {
    $relative = Get-RelativePath $target
    $fileCount = @(Get-ChildItem -LiteralPath $target -Recurse -File -Force -ErrorAction SilentlyContinue).Count
    Write-Host ("  - {0}  ({1} files)" -f $relative, $fileCount)
}
Write-Host ''

foreach ($target in $targets) {
    $relative = Get-RelativePath $target
    Write-Host "Removing $relative ..."
    try {
        Remove-Item -LiteralPath $target -Recurse -Force -ErrorAction Stop
    }
    catch {
        throw "Failed to remove '$relative'. Close OmniActivator if it is running from publish\ and re-run clean.ps1. $($_.Exception.Message)"
    }
}

Write-Host ''
Write-Host 'Clean complete. All build, publish, and packaging artifacts were removed.' -ForegroundColor Green
