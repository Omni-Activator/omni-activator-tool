param([string]$ToolsDirectory = (Join-Path $PSScriptRoot '..\..\..\..\tools'))
$ErrorActionPreference = 'Stop'
$zig = Join-Path $ToolsDirectory 'zig-x86_64-windows-0.17.0\zig.exe'
$ldid = Join-Path $ToolsDirectory 'ldid.exe'
if (-not (Test-Path -LiteralPath $zig)) { throw "Zig compiler is missing: $zig" }
if (-not (Test-Path -LiteralPath $ldid)) { throw "ldid signer is missing: $ldid" }
$outputDir = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Force -Path $outputDir | Out-Null
$common = @('cc','-target','aarch64-ios.15.0','-O2','-nostdlib','-fno-stack-protector','-fno-builtin','-fno-sanitize=all',
    '-Wall','-Wextra','-Werror','-fvisibility=hidden',
    (Join-Path $PSScriptRoot 'libSystem.tbd'))
$library = Join-Path $outputDir 'VeronicaCompletion.dylib'
& $zig @common '-shared' '-Wl,-install_name,@rpath/VeronicaCompletion.dylib' (Join-Path $PSScriptRoot 'VeronicaCompletion.c') '-o' $library
if ($LASTEXITCODE -ne 0) { throw 'iOS dylib build failed.' }
& $ldid '-S' '-Idev.veronicaunlocker.completion' $library
if ($LASTEXITCODE -ne 0) { throw 'iOS dylib signing failed.' }
$hostFile = Join-Path $outputDir 'VeronicaAlertHost'
& $zig @common (Join-Path $PSScriptRoot 'VeronicaAlertHost.c') '-o' $hostFile
if ($LASTEXITCODE -ne 0) { throw 'iOS notification host build failed.' }
& $ldid ('-S' + (Join-Path $PSScriptRoot 'Host.entitlements.plist')) '-Idev.veronicaunlocker.alerthost' $hostFile
if ($LASTEXITCODE -ne 0) { throw 'iOS notification host signing failed.' }
Write-Output 'Built and signed VeronicaCompletion.dylib and VeronicaAlertHost (arm64, iOS 15+).'
