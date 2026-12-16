[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    # Optional MSI version override (1-4 numeric components, e.g. 2.1.0 or 2.1.0.0).
    # When omitted, the version is read from the project file or the published assembly.
    [string]$Version = '',

    [string]$RuntimeIdentifier = 'win-x64',

    # Staging folder for dotnet publish (not shipped; removed by clean.ps1).
    [string]$OutputDirectory = '',

    # Folder that receives the single final .msi.
    [string]$DistDirectory = '',

    [switch]$SkipIPhoneNotification
)

$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($root)) {
    $root = Split-Path -Parent $MyInvocation.MyCommand.Path
}
$root = (Resolve-Path -LiteralPath $root).ProviderPath

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { $OutputDirectory = Join-Path $root 'publish' }
if ([string]::IsNullOrWhiteSpace($DistDirectory)) { $DistDirectory = Join-Path $root 'dist' }

$OutputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$DistDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($DistDirectory)

$dotnet = Join-Path $root 'tools\dotnet\dotnet.exe'
$appProject = Join-Path $root 'source\Veronica unlocker\Veronica unlocker.csproj'
$wixProjectDir = Join-Path $root 'source\Installer'
$wixProject = Join-Path $wixProjectDir 'OmniActivator.Installer.wixproj'

function ConvertTo-MsiVersion {
    param([string]$Text)
    if ([string]::IsNullOrWhiteSpace($Text)) { return $null }
    $match = [regex]::Match($Text.Trim(), '^[vV]?(\d{1,5}(?:\.\d{1,5}){0,3})(?:[-+].*)?$')
    if (-not $match.Success) { return $null }
    $parts = @($match.Groups[1].Value.Split('.') | ForEach-Object { [int]$_ })
    if ($parts.Count -gt 4) { return $null }
    foreach ($part in $parts) {
        if ($part -lt 0 -or $part -gt 65535) { return $null }
    }
    while ($parts.Count -lt 3) { $parts += 0 }
    return (($parts | ForEach-Object { $_.ToString() }) -join '.')
}

function Remove-DirectoryIfExists {
    param([string]$Path, [string]$Label)
    if (-not (Test-Path -LiteralPath $Path)) { return }
    try {
        Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop
    }
    catch {
        throw "Could not remove $Label at '$Path'. Close any running OmniActivator instance and try again. $($_.Exception.Message)"
    }
}

function Invoke-DotNet {
    param([string[]]$Arguments, [string]$Step)
    Write-Host "==> $Step" -ForegroundColor Cyan
    Write-Host "    dotnet $($Arguments -join ' ')"
    & $dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Step failed with exit code $LASTEXITCODE."
    }
}

try {
    if ($OutputDirectory -eq $root -or $DistDirectory -eq $root) {
        throw 'Output and distribution directories must not be the repository root.'
    }
    if (-not (Test-Path -LiteralPath $dotnet)) {
        throw "The .NET SDK is missing: $dotnet. Install .NET SDK 10.0.403 into tools\dotnet first."
    }
    if (-not (Test-Path -LiteralPath $appProject)) {
        throw "The application project is missing: $appProject"
    }
    if (-not (Test-Path -LiteralPath $wixProject)) {
        throw "The WiX installer project is missing: $wixProject"
    }

    if (-not $SkipIPhoneNotification) {
        $zig = Join-Path $root 'tools\zig-x86_64-windows-0.17.0\zig.exe'
        $ldid = Join-Path $root 'tools\ldid.exe'
        if (-not (Test-Path -LiteralPath $zig)) {
            throw "The Zig compiler is missing: $zig. Install Zig 0.17.0 under tools first, or pass -SkipIPhoneNotification."
        }
        if (-not (Test-Path -LiteralPath $ldid)) {
            throw "The ldid signer is missing: $ldid. Install ldid under tools first, or pass -SkipIPhoneNotification."
        }
    }

    $env:DOTNET_ROOT = Split-Path -Parent $dotnet
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    $env:NUGET_PACKAGES = Join-Path $root 'cache\nuget-packages'
    $env:ZIG_GLOBAL_CACHE_DIR = Join-Path $root 'cache\zig'
    $env:ZIG_LOCAL_CACHE_DIR = Join-Path $root 'cache\zig-local'

    Write-Host '=== OmniActivator: build and MSI package ===' -ForegroundColor Cyan

    # Start from a clean slate so stale files never end up in the MSI.
    Remove-DirectoryIfExists $OutputDirectory 'publish staging directory'
    Remove-DirectoryIfExists $DistDirectory 'distribution directory'

    # Step 1: publish self-contained application into the staging directory.
    $publishArgs = @(
        'publish', $appProject,
        '-c', $Configuration,
        '-p:Platform=x64',
        '-r', $RuntimeIdentifier,
        '--self-contained', 'true',
        '-o', $OutputDirectory,
        '--nologo'
    )
    if ($SkipIPhoneNotification) { $publishArgs += '-p:SkipIPhoneNotification=true' }
    Invoke-DotNet $publishArgs 'Publish OmniActivator (self-contained)'

    $appExe = Join-Path $OutputDirectory 'OmniActivator.exe'
    if (-not (Test-Path -LiteralPath $appExe)) {
        throw "Publish completed without producing '$appExe'."
    }

    # Resolve the MSI version: explicit parameter, project file, then assembly metadata.
    $resolvedVersion = $null
    if (-not [string]::IsNullOrWhiteSpace($Version)) {
        $resolvedVersion = ConvertTo-MsiVersion $Version
        if (-not $resolvedVersion) {
            throw "Invalid -Version '$Version'. Use 1-4 numeric components between 0 and 65535 (for example 2.1.0 or 2.1.0.0)."
        }
    }
    else {
        [xml]$projectXml = Get-Content -LiteralPath $appProject -Raw
        foreach ($propertyName in @('Version', 'VersionPrefix', 'AssemblyVersion', 'FileVersion')) {
            $node = $projectXml.SelectSingleNode("/Project/PropertyGroup/$propertyName")
            if ($node -and -not [string]::IsNullOrWhiteSpace($node.InnerText)) {
                $candidate = ConvertTo-MsiVersion $node.InnerText
                if ($candidate) { $resolvedVersion = $candidate; break }
            }
        }
        if (-not $resolvedVersion) {
            $appDll = Join-Path $OutputDirectory 'OmniActivator.dll'
            $versionSource = if (Test-Path -LiteralPath $appDll) { $appDll } else { $appExe }
            $versionInfo = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($versionSource)
            foreach ($candidateText in @($versionInfo.FileVersion, $versionInfo.ProductVersion)) {
                $candidate = ConvertTo-MsiVersion $candidateText
                if ($candidate) { $resolvedVersion = $candidate; break }
            }
        }
        if (-not $resolvedVersion) {
            throw 'Could not determine a numeric MSI version from the project file or published assembly. Pass -Version explicitly.'
        }
    }
    Write-Host "    MSI version: $resolvedVersion"

    # Step 2: build the WiX installer project into a single .msi.
    Remove-DirectoryIfExists (Join-Path $wixProjectDir 'bin') 'WiX output directory'
    Remove-DirectoryIfExists (Join-Path $wixProjectDir 'obj') 'WiX intermediate directory'

    $wixArgs = @(
        'build', $wixProject,
        '-c', $Configuration,
        '-p:Platform=x64',
        "-p:AppVersion=$resolvedVersion",
        "-p:AppPublishDir=$OutputDirectory",
        '--nologo'
    )
    Invoke-DotNet $wixArgs 'Build WiX installer (MSI)'

    $builtMsi = Join-Path $wixProjectDir "bin\x64\$Configuration\OmniActivator-$resolvedVersion.msi"
    if (-not (Test-Path -LiteralPath $builtMsi)) {
        throw "The WiX build did not produce the expected MSI: $builtMsi"
    }

    # Step 3: copy the single .msi into the top-level dist folder.
    New-Item -ItemType Directory -Path $DistDirectory -Force | Out-Null
    $distMsi = Join-Path $DistDirectory (Split-Path -Leaf $builtMsi)
    Copy-Item -LiteralPath $builtMsi -Destination $distMsi -Force

    $distFiles = @(Get-ChildItem -LiteralPath $DistDirectory -File -Force)
    if ($distFiles.Count -ne 1 -or $distFiles[0].Extension -ne '.msi') {
        throw "Expected exactly one .msi in '$DistDirectory', found: $($distFiles.Name -join ', ')"
    }

    Write-Host ''
    Write-Host 'Build and MSI packaging complete.' -ForegroundColor Green
    Write-Host "  Configuration: $Configuration"
    Write-Host "  Version:       $resolvedVersion"
    Write-Host "  Publish stage: $OutputDirectory"
    Write-Host "  MSI:           $distMsi"
}
catch {
    Write-Host ''
    Write-Host "BUILD FAILED: $($_.Exception.Message)" -ForegroundColor Red
    throw
}
