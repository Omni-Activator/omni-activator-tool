$ErrorActionPreference = 'Stop'
$buildRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$zig = Join-Path $buildRoot 'tools\zig-x86_64-windows-0.17.0\zig.exe'
$signer = Join-Path $buildRoot 'tools\ldid.exe'
$nativeOutput = Join-Path $buildRoot 'source\Veronica unlocker\lib\veronica'
$env:ZIG_GLOBAL_CACHE_DIR = Join-Path $buildRoot 'cache\zig'
$env:ZIG_LOCAL_CACHE_DIR = Join-Path $buildRoot 'cache\zig-local'
New-Item -ItemType Directory -Force -Path $nativeOutput | Out-Null
$common = @('cc', '-target', 'aarch64-ios', '-mios-version-min=15.0', '-nostdlib', '-fno-stack-protector', '-O2')
Push-Location $PSScriptRoot
try {
    & $zig @common '-shared' '-fvisibility=hidden' '-Wl,-install_name,@rpath/VeronicaNotice.dylib' 'VeronicaNotice.c' 'libSystem.tbd' '-o' (Join-Path $nativeOutput 'VeronicaNotice.dylib')
    if ($LASTEXITCODE -ne 0) { throw 'Notice dylib build failed.' }
    & $zig @common 'VeronicaNoticeHost.c' 'libSystem.tbd' '-o' (Join-Path $nativeOutput 'VeronicaNoticeHost')
    if ($LASTEXITCODE -ne 0) { throw 'Notice host build failed.' }
    & $signer '-S' (Join-Path $nativeOutput 'VeronicaNotice.dylib')
    if ($LASTEXITCODE -ne 0) { throw 'Notice dylib signing failed.' }
    & $signer '-Shost-entitlements.plist' (Join-Path $nativeOutput 'VeronicaNoticeHost')
    if ($LASTEXITCODE -ne 0) { throw 'Notice host signing failed.' }
}
finally { Pop-Location }
Write-Output "Built signed arm64 iOS notification files: $nativeOutput"
