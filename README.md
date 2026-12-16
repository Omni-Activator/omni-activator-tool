# OmniActivator

OmniActivator is a Windows desktop application for activating supported Apple devices, optionally skipping Setup Assistant, sending an iPhone completion alert, and controlling local iOS OTA updates. It is built with WinUI 3 / Windows App SDK on .NET 10 (x64) and ships both as a self-contained publish folder and as a single Windows Installer (`.msi`) package built with WiX.

This workspace contains the Windows application source, the native iPhone notification source, the isolated A5/A6 activation path, branding assets, build and cleanup scripts, and the installer project.

> **Naming note:** The product, window title, executable, MSI, and iPhone completion alert are named **OmniActivator**. Existing source folder names (`source/Veronica unlocker`), namespaces (`VeronicaUnlocker`), and on-device storage paths are preserved for compatibility with existing payloads and prior installations. The optional setup-completion step is referred to as **Skip setup** throughout this document.

## Contents

- [Features](#features)
- [Requirements](#requirements)
- [Installation](#installation)
- [Using OmniActivator](#using-omniactivator)
- [Activation paths](#activation-paths)
- [Skip setup](#skip-setup)
- [iPhone completion alert](#iphone-completion-alert)
- [Device identification and SSH password](#device-identification-and-ssh-password)
- [Software Updates and OTA controls](#software-updates-and-ota-controls)
- [Diagnostics, logs, and preferences](#diagnostics-logs-and-preferences)
- [Network audit](#network-audit)
- [Security and licensing plan](#security-and-licensing-plan)
- [Building and packaging](#building-and-packaging)
- [Cleanup and repository hygiene](#cleanup-and-repository-hygiene)
- [Workspace layout](#workspace-layout)
- [Configuration reference](#configuration-reference)
- [Troubleshooting](#troubleshooting)
- [Branding and assets](#branding-and-assets)
- [Third-party and bundled components](#third-party-and-bundled-components)
- [Related documentation](#related-documentation)

## Features

- **Two independent activation paths**
  - **checkm8 / SSH** for supported iPhone, iPad, and iPod touch models on a jailbroken SSH session.
  - **A5/A6 Wi-Fi** media-download activation for older 30-pin and Lightning devices (iPhone 4S/5/5c, iPad 2/3, iPod touch 5).
- **Device dashboard** with live USB detection, device model artwork, model name, product type, iOS version and build, serial number, UDID, IMEI, and a **Live screenshot** button when available.
- **Optional Skip setup** after verified activation on both paths, off by default.
- **iPhone completion alert** for the checkm8/SSH path, embedded and signed for arm64 iOS 15+.
- **Software Updates page** showing supervision and MDM enrollment status, evaluating local OTA-block compatibility, and applying/restoring a local OTA block on supported rootful checkm8/SSH devices.
- **Diagnostics tools:** copy device details and recent logs to the clipboard, open the logs folder, and reset the cached SSH session password.
- **Appearance options:** system, light, or dark theme (saved locally).
- **Single MSI installer:** per-machine install to `Program Files\OmniActivator`, Start Menu shortcut, Add/Remove Programs icon, and major-upgrade handling.
- **No telemetry or licensing server:** the application does not call an external API, check for updates, or require a license server.

## Requirements

### Running the application

- 64-bit Windows 10 version 1809 (build 17763) or later (x64). The project targets `net10.0-windows10.0.19041.0` with minimum platform version `10.0.17763.0`.
- No separate .NET or Windows App SDK runtime install is required: published builds are self-contained and include the .NET runtime and Windows App SDK.
- A USB connection for device detection and the checkm8/SSH flow.
- For the **checkm8 / SSH** path: a jailbroken device with a working SSH session. The app starts the bundled `iproxy.exe` over USB and connects to the device through `127.0.0.1:2222`.
- For the **A5/A6** path:
  - A model and firmware listed in the [A5/A6 support table](#a5a6-path-more--a5a6-page).
  - PC and device on the same Wi-Fi/router.
  - Windows Firewall permission for the app on **Private** networks.
  - USB cable connected through every device restart; device unlocked and **Trust** accepted.
- Administrator rights to install or uninstall the per-machine MSI.

### Building from source

The build is driven by the bundled .NET SDK and NuGet packages; Visual Studio is not required.

- Windows PowerShell 5.1 or later.
- .NET SDK **10.0.403** at `tools\dotnet` (`source\global.json` pins `10.0.403` with `rollForward: disable`).
- Zig **0.17.0** at `tools\zig-x86_64-windows-0.17.0\zig.exe` and the `ldid` signer at `tools\ldid.exe`, used by `source\Veronica unlocker\ios\VeronicaAlert\build.ps1` to build and sign the embedded iPhone alert payload (unless skipped with prebuilt payload files; see [`build.ps1` parameters](#buildps1-parameters)).
- First-time NuGet restore access to `https://api.nuget.org/v3/index.json` (configured in `source\NuGet.Config`); packages are cached in `cache\nuget-packages`. The WiX 5.0.2 SDK packages are also restored from NuGet on the first installer build.
- Python 3 with `dnfile`, `dncil`, and `pefile` only for the optional verification scripts under `source\Veronica unlocker\ios\VeronicaAlert`.
- NuGet packages used by the app project: `Microsoft.WindowsAppSDK.WinUI`, `Microsoft.Windows.SDK.BuildTools`, and `SSH.NET`.

## Installation

### Installer (MSI)

After building, the installer is written to:

```text
dist\OmniActivator-<version>.msi
```

With the current app version this is `dist\OmniActivator-1.0.0.0.msi`.

The MSI:

- Installs per-machine into `C:\Program Files\OmniActivator`.
- Creates a Start Menu shortcut named **OmniActivator**.
- Registers an Add/Remove Programs entry with the `Assets\app.ico` icon.
- Sets `Manufacturer` and `ProductName` to `OmniActivator` (no placeholder publisher data).
- Uses a fixed `UpgradeCode` (`{C1219818-2D1D-4327-AE99-4D0DEE844D39}`) and major-upgrade handling, so a newer MSI replaces an older installed version.
- Embeds all required runtime files, assets, native helpers, and A5/A6 payload data in a single `.msi` (debug symbols are not included).

Install, silent install, and uninstall examples:

```powershell
msiexec /i .\dist\OmniActivator-1.0.0.0.msi
msiexec /i .\dist\OmniActivator-1.0.0.0.msi /qn
msiexec /x .\dist\OmniActivator-1.0.0.0.msi /qn
```

You can also uninstall from **Settings → Apps → Installed apps** (or **Programs and Features**).

### Portable publish folder

`build.ps1` also leaves the staged self-contained publish output in `publish\`. Run `publish\OmniActivator.exe` directly from that folder. Keep the whole folder together (including `Assets\`, `Devices\`, `lib\`, and runtime files); moving only the `.exe` will not work.

`publish\` and `dist\` are build outputs, not source folders. Both are recreated by `build.ps1` and removed by `clean.ps1`.

## Using OmniActivator

The main window has a custom title bar showing the OmniActivator logo, name, and in-app version badge (currently `v2.0.0`), and a left navigation pane with three pages: **Dashboard**, **Software Updates**, and **More**.

### Dashboard

- Header with a **Refresh** button to re-read the connected device over USB.
- **Device card:** device visualizer artwork, **Live screenshot** button when available, and connection status.
- **Device details:** model name, product type, iOS version, build, serial number, UDID, and IMEI.
- **Activation card:**
  - Activation-support badge and hint text for the connected model.
  - Checkbox **Skip Setup Assistant after verified activation** (off by default).
  - **Activate device** button for the checkm8/SSH path.
  - **Open A5/A6 activation** button shown when a supported A5/A6 device is connected.
  - Progress bar, status text, and a result bar with a **Details** action.

### Software Updates page

Opened from the navigation pane or from **More → Block iOS OTA updates**. It shows the connected device, firmware, supervision and MDM status, local mechanism state, and buttons to **Block OTA updates** or **Restore updates**. See [Software Updates and OTA controls](#software-updates-and-ota-controls).

### More page

- **Device management**
  - **A5/A6 activation** — opens the separate A5/A6 activation page.
  - **Refresh device information** — re-reads the connected device over USB.
- **System management**
  - **Block iOS OTA updates** — opens the Software Updates page.
  - **Managed-device status** — supervision and MDM enrollment pills reported by the device.
- **Advanced tools**
  - **Copy diagnostics** — copies device details and recent log entries to the clipboard.
  - **Open logs folder** — opens the application `logs` folder.
  - **Reset SSH session** — forgets the cached SSH password for the current session.
- **Additional options**
  - **Appearance** — System, Light, or Dark theme.
  - **About OmniActivator** — product information, banner, and version.

### A5/A6 activation page

Opened from **More → A5/A6 activation** or the dashboard button when supported. It shows device identity, readiness, a **Skip setup after activation (one-way preference change)** checkbox, **Start A5/A6 activation**, progress/status/result bars, requirements, and the supported device family. This page never runs the checkm8/SSH sequence.

## Activation paths

### checkm8 / SSH path

The main **Activate device** button uses the existing pairing, SSH authentication, cache processing, and userspace-restart sequence. A successful run is verified from the device's `ActivationState` after the restart.

Device compatibility is determined by `DeviceModelCatalog.GetSupport`: after the A5/A6 check, the checkm8/SSH path covers product types in these `ProductType` major ranges:

- iPhone: major 6 through 10
- iPad: major 4 through 7
- iPod: major 7 through 9

The device must be jailbroken and expose an SSH session; the app forwards `127.0.0.1:2222` to the device over USB using the bundled `iproxy.exe`.

### A5/A6 path (More → A5/A6 activation)

This path is isolated from the checkm8/SSH flow and implements media-download activation. It does not use SSH or the checkm8 cache-processing helpers. Detailed notes live in [`source/Veronica unlocker/Devices/A5A6/README.md`](source/Veronica%20unlocker/Devices/A5A6/README.md).

Supported devices (exact per-`ProductType` table in `Devices/A5A6/A5A6Support.cs`):

| Device | Product types | iOS versions |
| --- | --- | --- |
| iPhone 4S | `iPhone4,1` | 9.3.5, 9.3.6 |
| iPhone 5 | `iPhone5,1`, `iPhone5,2` | 10.3.3, 10.3.4 |
| iPhone 5c | `iPhone5,3`, `iPhone5,4` | 10.3.3, 10.3.4 |
| iPad 2 | `iPad2,1`–`iPad2,7` | 8.4.1, 9.3.5, 9.3.6 (model-specific) |
| iPad 3 | `iPad3,1`–`iPad3,3`, `iPad3,4`–`iPad3,6` | 8.4.1, 9.3.5, 9.3.6; 10.3.3/10.3.4 for `iPad3,4`–`iPad3,6` |
| iPod touch 5 | `iPod5,1` | 8.4.1, 9.3.5 |

A patched plist must exist at `Devices/A5A6/Assets/plists/<ProductType>/<BuildVersion>/patched.plist`. The exact support table is in `Devices/A5A6/A5A6Support.cs`.

The flow:

1. Pairs with the device and reads a fresh firmware identity.
2. If the device is already activated (`ActivationState` is `Activated`), skips the cache write and reports that no MobileGestalt payload was written.
3. Starts a local HTTP service on port `8080` (falling back to `8081`–`8090` if busy).
4. Builds `downloads.28.sqlitedb` from `Assets/payload.sql` using Windows SQLite (`winsqlite3.dll`).
5. Clears `/Downloads` over AFC and uploads the generated database.
6. Restarts the device, waits up to 160 seconds for reconnection, then waits `15 + (attempt × 5)` seconds for the media download service.
7. Reads `ShouldHactivate` from the nested `MobileGestalt` dictionary returned by `idevicediagnostics`, retrying up to five times.
8. If **Skip setup** is selected, writes and verifies the setup-completion state over lockdown (see below).
9. Restarts the device again and reports the verified result.

The device and PC must be on the same Wi-Fi/router. No Internet server is used by this path. Windows Firewall must allow the app on **Private** networks, and the URL can be overridden with `VERONICA_A5_BACKEND_URL` if automatic adapter selection is wrong.

## Skip setup

**Skip setup** is off by default. It is a separate, opt-in step that runs only after activation has been verified. It never changes the activation result; failures are reported and activation success is preserved.

- **checkm8 / SSH path:** uses the existing authenticated SSH implementation. It backs up existing setup preference files under `work/skipsetup`, preserves ownership and permissions, writes the setup-completion preferences, requests a userspace restart, and verifies a new SpringBoard process, continued activation, and completed setup flags. Files are rolled back if the commit fails before the restart.
- **A5/A6 path:** uses the device's lockdown service through `lib/imobiledevice.dll` because iOS 8/9/10 on these devices has no SSH. It writes `SetupDone`, `SetupFinishedAllSteps`, `BuddySetupDone`, `ForceNoBuddy`, and `SetupState=SetupCompleted` in the `com.apple.purplebuddy` domain, together with the visible language, build identity, migration version, and setup-pane flags. It verifies them by reading the `com.apple.PurpleBuddy` domain back, restarts the device, and verifies again. On iOS 9+, `SetupState=SetupCompleted` is the value that actually dismisses Setup Assistant; the two legacy completion booleans can both be true while `SetupState` is still `SetupUsingAssistant`. iOS mirrors the lower-case write into the upper-case domain but does not support removing these keys, so this is explicitly a one-way preference change (the UI warns before applying it, and the checkbox label says so).

The A5/A6 path writes only the setup-completion domain. It does not modify activation records, MobileGestalt, or the setup files used by the SSH path.

## iPhone completion alert

The active notification implementation is embedded from `source/Veronica unlocker/ios/VeronicaAlert`. Its payload is a signed arm64 iOS 15+ dylib and a signed fallback host; both binaries and the SpringBoard filter plist are embedded into the Windows application during the normal build. The alert title is **OmniActivator**, with an **OK** button and the message:

> The operation completed successfully.
> Please finish iPhone setup manually.

On the checkm8/SSH path, the PC uploads and signs the alert payload, prepares a completion ticket, and arms the alert only after a new SpringBoard process and `Activated` state are observed. Service acceptance creates a `.submitted` marker; only a matching `.ack` marker after pressing **OK** confirms visibility. Cancellation and missing acknowledgement are reported separately.

Alert preparation and delivery are optional. If the payload cannot be installed or the alert cannot be submitted, the sequence continues, the activation result is still verified separately, and the UI reports the alert failure without hiding activation success. The application also includes a test-alert action for a connected checkm8/SSH device that sends a clearly labelled test notification without running activation, cache processing, or a userspace restart.

The A5/A6 path cannot install this SSH-based alert because those devices do not have SSH. It reports the activation result in the Windows UI and does not pretend that an iPhone alert was delivered.

The legacy `source/VeronicaNotice` source remains for reference. It is not embedded by the current project; the generated legacy `lib/veronica` payload is not required at runtime.

## Device identification and SSH password

### Automatic firmware identification

The application reads `ProductType`, `ProductVersion`, and `BuildVersion` together from a fresh `ideviceinfo` response for the selected UDID, and checks the device identity and serial number before opening a device operation session. Missing or inconsistent information stops the operation instead of guessing an iOS version from cache bytes, filenames, or a build-number lookup table.

New iOS patch versions and build numbers are identified directly without adding rows to a version map. Identification does not establish patch/helper compatibility with a new system format. Existing cache-processing methods, offset profiles, hardware restrictions, SSH password handling, and the optional skip-setup step retain their separate roles.

### SSH password prompt

If the device rejects the default SSH password, the application asks for the current root SSH password in a masked dialog and retries the connection. An incorrect password can be entered again; **Cancel** stops before the device sequence starts. Connection or service failures show their own error instead of requesting a password.

A successfully verified password is reused by all SSH and SCP connections, including completion notifications, for the current device session. It is not saved to disk or logged, and it is reset when the selected device changes, disconnects, or the window is disposed. **More → Reset SSH session** also clears the cached password.

## Software Updates and OTA controls

The **Software Updates** page is separate from activation. It reads the connected device, firmware, supervision state, and MDM enrollment state, then checks compatibility with the local OTA-block mechanism.

- The local mechanism is a reversible block applied over SSH on a **rootful jailbroken** checkm8/SSH device with writable update daemon plists under `/System/Library/LaunchDaemons`. Existing daemon plists are backed up before changes and can be restored with **Restore updates**.
- The page reports the local state and only enables **Block OTA updates** / **Restore updates** when the connected device passes the compatibility checks.
- Apple's supported automatic download, automatic install, and deferral controls require supervision plus an MDM/DDM service. **This application does not provide Apple MDM/DDM controls.**
- The A5/A6 path is not supported by the local OTA-block mechanism.

## Diagnostics, logs, and preferences

- **Logs:** written to `logs\` next to `OmniActivator.exe` (in the publish or install directory). Current log files:
  - `application.log` — unhandled application exceptions.
  - `device-detection.log` — USB detection, device probing, and preview/detection details.
  - `sequence.log` — checkm8/SSH sequence stages and failures.
  - `a5-activation.log` — A5/A6 activation run log.
- Logging failures are swallowed so they never interrupt device operations.
- **Copy diagnostics** copies device details plus the most recent log entries to the clipboard. **Open logs folder** opens the logs directory in Explorer.
- **Preferences:** the selected theme (`System`, `Light`, or `Dark`) is saved in `%LOCALAPPDATA%\OmniActivator\settings.json`. No SSH password is stored there or anywhere else on disk.

## Network audit

### Local-only dependencies

- `lib/imobiledevice.dll`, `lib/plist.dll`, the `idevice*` tools, `iproxy.exe`, and `usbmuxd` communicate with the connected iPhone over USB on the local machine.
- The checkm8/SSH path connects to `127.0.0.1:2222`, forwarded by `iproxy.exe` to the device.
- The A5/A6 path opens a temporary TCP listener on all IPv4 interfaces, normally `8080` (falling back to `8081`–`8090`). The iPhone must reach the PC over the local LAN. The URL can be overridden with `VERONICA_A5_BACKEND_URL`, but it must be an HTTP URL; it is intended for local addresses.
- No HTTP client in the application calls an external server. There is no telemetry, analytics, update check, license check, or remote API.

### Build-time external dependency

- `dotnet restore` uses `https://api.nuget.org/v3/index.json` (see `source\NuGet.Config`) to fetch build-time packages, including `SSH.NET`, the Windows App SDK / WinUI packages, Windows SDK build tools, and the WiX SDK used to build the MSI. Packages are cached under `cache\nuget-packages`. This happens only when building from source; the published application does not need NuGet at runtime.

### Device-side and optional references

- `Devices/A5A6/Assets/payload.sql` is a synthetic media-download database. It contains Apple CDN URLs in rows copied from a real database. The activation row points at the PC's local server (`BACKEND_URL` / `TARGET_PATH`). The PC application never opens those Apple URLs. iOS media services may contact Apple independently during normal device operation; that traffic is not initiated or required by the app's local plist request.
- Documentation contains links to Apple plist DTDs, NuGet, GitHub, and the referenced Nugget project. These are documentation references, not runtime calls.
- Native helpers under `lib` are third-party binaries. The application invokes them locally; their own network behavior is outside this source tree.

## Security and licensing plan

The proposed server/licensing architecture, source-review findings, priorities, and primary references were documented separately in the Arabic security and migration plan (file name `SECURITY-AND-SERVER-PLAN.ar.md` when present in the workspace). Those controls are a plan, not features implemented by this rename. The application does not contact a licensing server.

## Building and packaging

### Quick build

From the workspace root:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

This command:

1. Publishes the self-contained x64 application into `publish\`.
2. Builds the WiX installer project into a single `.msi`.
3. Copies the final MSI to `dist\OmniActivator-<version>.msi`.

With defaults, the result is `dist\OmniActivator-1.0.0.0.msi`.

### `build.ps1` parameters

| Parameter | Default | Description |
| --- | --- | --- |
| `-Configuration` | `Release` | `Debug` or `Release`. Passed to both `dotnet publish` and the WiX build. |
| `-Version` | *(empty)* | Optional MSI version override. Accepts 1–4 numeric components between `0` and `65535`, with optional leading `v`; normalized to at least three components (for example `2.1` → `2.1.0`). Invalid values stop the build with an error. |
| `-RuntimeIdentifier` | `win-x64` | Runtime identifier passed to `dotnet publish`. Keep the default for the x64 WinUI build. |
| `-OutputDirectory` | `<root>\publish` | Publish staging directory. **Deleted and recreated at the start of every build.** Do not point it at a source folder. |
| `-DistDirectory` | `<root>\dist` | Final MSI destination. **Deleted and recreated at the start of every build.** |
| `-SkipIPhoneNotification` | off | Passes `-p:SkipIPhoneNotification=true` to the application build, skipping the Zig/ldid iOS alert build. The embedded payload files in `source\Veronica unlocker\ios\VeronicaAlert\bin` must already exist (run a normal build once first). |

`build.ps1` refuses to use the repository root itself as an output or distribution directory, checks that required projects and the bundled `.NET` SDK exist, and checks for Zig and ldid unless `-SkipIPhoneNotification` is used.

### What `build.ps1` runs

`build.ps1` sets these process environment variables before building:

```text
DOTNET_ROOT=<root>\tools\dotnet
DOTNET_CLI_TELEMETRY_OPTOUT=1
DOTNET_NOLOGO=1
NUGET_PACKAGES=<root>\cache\nuget-packages
ZIG_GLOBAL_CACHE_DIR=<root>\cache\zig
ZIG_LOCAL_CACHE_DIR=<root>\cache\zig-local
```

It resolves paths relative to the script root, not the current working directory.

1. **Clean staging output** — deletes the existing `<OutputDirectory>` (`publish\`) and `<DistDirectory>` (`dist\`) so stale files never enter the MSI.
2. **Publish the application** — runs:

   ```text
   tools\dotnet\dotnet.exe publish "<root>\source\Veronica unlocker\Veronica unlocker.csproj" -c <Configuration> -p:Platform=x64 -r <RuntimeIdentifier> --self-contained true -o "<OutputDirectory>" --nologo
   ```

   Add `-p:SkipIPhoneNotification=true` when `-SkipIPhoneNotification` is passed. The project's normal build target also runs `source\Veronica unlocker\ios\VeronicaAlert\build.ps1 -ToolsDirectory "<root>\tools"` to build and sign the arm64 iOS 15+ payload (`VeronicaCompletion.dylib` and `VeronicaAlertHost`) into `ios\VeronicaAlert\bin`.

3. **Resolve the MSI version** (see below) and confirm `OmniActivator.exe` was produced.
4. **Build the installer** — deletes `source\Installer\bin` and `source\Installer\obj`, then runs:

   ```text
   tools\dotnet\dotnet.exe build "<root>\source\Installer\OmniActivator.Installer.wixproj" -c <Configuration> -p:Platform=x64 -p:AppVersion=<resolvedVersion> -p:AppPublishDir="<OutputDirectory>" --nologo
   ```

   Deleting the WiX `bin`/`obj` folders each time forces a clean harvest and full ICE validation.

5. **Copy and verify** — copies `source\Installer\bin\x64\<Configuration>\OmniActivator-<version>.msi` to `<DistDirectory>\OmniActivator-<version>.msi`, then verifies the folder contains exactly one file and that it is an `.msi`.

Every stage checks `$LASTEXITCODE`; any failure throws, prints `BUILD FAILED: <reason>`, and exits non-zero.

### Version resolution

Unless `-Version` is supplied, `build.ps1` resolves the version in this order:

1. `Version`, `VersionPrefix`, `AssemblyVersion`, or `FileVersion` from `source\Veronica unlocker\Veronica unlocker.csproj` (the project currently has no `<Version>` property).
2. The published `OmniActivator.dll` (or `OmniActivator.exe`) `FileVersion`, then `ProductVersion`, via `FileVersionInfo`.

The current workspace resolves to `1.0.0.0`. The in-app version badge (`ProductBrand.Version = "2.0.0"`) is a separate product constant and does not control the MSI `ProductVersion`; pass `-Version` if you want a specific package version.

### Installer project details

The installer lives in `source\Installer\`:

- `OmniActivator.Installer.wixproj` — WiX SDK-style project using `WixToolset.Sdk/5.0.2`, `OutputType=Package`, x64, output name `OmniActivator-$(AppVersion)`.
- `OmniActivator.wxs` — WiX v4 schema package definition:
  - `Name` and `Manufacturer` = `OmniActivator`, `Version` = `$(var.AppVersion)`, `Language` = `1033`, `Scope` = `perMachine`.
  - Fixed `UpgradeCode` `{C1219818-2D1D-4327-AE99-4D0DEE844D39}` and `<MajorUpgrade>` with downgrade error message.
  - `<MediaTemplate EmbedCab="yes" />` for a single embedded cabinet.
  - `ProgramFiles64Folder\INSTALLFOLDER` named `OmniActivator`; `ProgramMenuFolder` for the shortcut.
  - Harvests the entire publish folder with `<Files Include="$(var.AppPublishDir)\**">`, excluding `OmniActivator.exe` and `*.pdb`.
  - Adds `OmniActivator.exe` as an explicit component (`AppExeComponent`, fixed GUID `{026B58EF-532A-4BB4-97E8-BFACD1FB8417}`) with an advertised Start Menu shortcut `OmniActivator`, icon `app.ico`, working directory `INSTALLFOLDER`.
  - `ARPPRODUCTICON` = `app.ico` (`SourceFile="$(var.AppPublishDir)\Assets\app.ico"`).
- **ICE03 suppression:** `<SuppressIces>ICE03</SuppressIces>` is set in the `.wixproj` with an explanatory comment. Windows SDK ICE03 (shipped with WiX 5.0.2) rejects valid newer LANGIDs in the WinUI satellite resources under `gd-gb`, `mi-NZ`, and `ug-CN`, and flags the multi-language metadata on `Microsoft.ui.xaml.dll` / `Microsoft.UI.Xaml.Phone.dll`. WiX reads language/version metadata directly from versioned PE files and provides no override, so ICE03 is skipped while all other ICE validation remains enabled. All published files remain included in the MSI.

### `build_all.ps1` and tests

`build_all.ps1` is the existing wrapper around `build.ps1`:

- Accepts `-Configuration`, `-OutputDirectory`, and `-SkipIPhoneNotification` and forwards them to `build.ps1`.
- After the build, if `source\ConnectionTests\ConnectionTests.csproj` exists, builds and runs it with `dotnet test ... -c <Configuration> -p:Platform=x64 --nologo`; otherwise it prints a message that tests were skipped.
- `test_test.ps1` is an auxiliary runner that runs the same `ConnectionTests` project with `--no-build`.

### Manual publish/installer commands

`build.ps1` is the recommended entry point because it handles version resolution, staging cleanup, and validation. The equivalent manual steps are:

```powershell
# From the workspace root, with tools\dotnet on PATH or called directly
.\tools\dotnet\dotnet.exe publish ".\source\Veronica unlocker\Veronica unlocker.csproj" -c Release -p:Platform=x64 -r win-x64 --self-contained true -o .\publish --nologo

.\tools\dotnet\dotnet.exe build ".\source\Installer\OmniActivator.Installer.wixproj" -c Release -p:Platform=x64 -p:AppVersion=1.0.0.0 -p:AppPublishDir=(Resolve-Path .\publish).Path --nologo
```

## Cleanup and repository hygiene

### `clean.ps1`

Run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\clean.ps1
```

`clean.ps1` first prints every folder it will delete together with its file count, then removes:

- Root `publish\` (publish staging directory).
- Root `dist\` (final MSI output).
- Root `artifacts\` and root `bin\` / `obj\` if present.
- Every `bin\` and `obj\` folder anywhere under `source\`, including:
  - `source\Installer\bin` and `source\Installer\obj` (WiX output and intermediates).
  - `source\Veronica unlocker\bin` and `source\Veronica unlocker\obj`.
  - `source\Veronica unlocker\ios\VeronicaAlert\bin` (generated iOS alert payloads).

Nested targets are de-duplicated so each folder is removed once. It never touches source files, `.csproj`/`.wixproj`/`.wxs` files, README or other docs, scripts, `.gitignore`, `tools\`, `cache\`, or `downloads\`. If a file is locked (for example, the app is still running from `publish\`), it fails with a clear message. Running it when already clean prints “none found; workspace is already clean” and exits successfully, so it is safe to re-run and safe to run before a build.

### `.gitignore`

The root `.gitignore` excludes generated outputs while keeping source and scripts tracked:

```text
bin/
obj/
/publish/
/dist/
/artifacts/
*.wixpdb
```

## Workspace layout

```text
.
├─ build.ps1                     # publish app + build WiX MSI + copy to dist\
├─ build_all.ps1                 # wrapper: build.ps1 + optional ConnectionTests
├─ clean.ps1                     # list and remove build/publish/packaging artifacts
├─ test_test.ps1                 # optional ConnectionTests runner
├─ README.md
├─ .gitignore
├─ publish/                      # generated publish staging (deleted by build/clean)
├─ dist/                         # generated final MSI (deleted by build/clean)
├─ cache/                        # NuGet and Zig package caches
├─ downloads/                    # tool/download archives
├─ tools/                        # bundled .NET SDK 10.0.403, Zig 0.17.0, ldid.exe
└─ source/
   ├─ global.json                # pins .NET SDK 10.0.403
   ├─ NuGet.Config               # nuget.org source; packages cached in ..\cache\nuget-packages
   ├─ Installer/
   │  ├─ OmniActivator.Installer.wixproj
   │  └─ OmniActivator.wxs
   ├─ Veronica unlocker/         # main WinUI 3 app (namespace VeronicaUnlocker, assembly OmniActivator)
   │  ├─ Veronica unlocker.csproj
   │  ├─ App.xaml(.cs), MainWindow.xaml(.cs)
   │  ├─ DashboardPage.xaml(.cs), OtaPage.xaml(.cs), MorePage.xaml(.cs), A5A6Page.xaml(.cs)
   │  ├─ Activation/device/logging/OTA/skip-setup services (*.cs)
   │  ├─ app.manifest
   │  ├─ Assets/                 # app.ico, banner.jpg, logo.jpg, DeviceModels.json
   │  ├─ assests/                # original logo, device cutouts, Update-BrandAssets.ps1, make-device-cutouts.py
   │  ├─ Controls/               # DeviceVisualizer
   │  ├─ Devices/A5A6/           # isolated A5/A6 runner, AFC/lockdown clients, backend server, plists, payload.sql, README
   │  ├─ ios/VeronicaAlert/      # iOS completion alert C sources, plist, build.ps1, verify_payload.py, README
   │  └─ lib/                    # bundled third-party native tools/libraries (required at runtime)
   └─ VeronicaNotice/            # legacy notification source; reference only, not embedded
```

## Configuration reference

| Setting | Location | Notes |
| --- | --- | --- |
| A5/A6 backend URL override | `VERONICA_A5_BACKEND_URL` environment variable | Optional; for example `http://192.168.1.20:8080/server.php`. Must be an HTTP URL, must not contain a single quote, and the port must be available. Intended for local addresses. |
| Theme preference | `%LOCALAPPDATA%\OmniActivator\settings.json` | Stores `Theme` as `System`, `Light`, or `Dark`. |
| Logs | `logs\` next to `OmniActivator.exe` | `application.log`, `device-detection.log`, `sequence.log`, `a5-activation.log`. |
| SSH password | Memory only | Never written to disk or logs; cleared on device change/disconnect/window close or via **Reset SSH session**. |
| A5/A6 support data | `source\Veronica unlocker\Devices\A5A6\Assets\plists\<ProductType>\<BuildVersion>\patched.plist` and `Assets\payload.sql` | Copied into the publish output under `Devices\A5A6\Assets\`. |
| App settings/logs in publish/install folder | next to `OmniActivator.exe` | Keep the publish folder together; do not move only the executable. |
| Build-time package cache | `cache\nuget-packages` | Set by `source\NuGet.Config` and `build.ps1` via `NUGET_PACKAGES`. |

## Troubleshooting

- **`build.ps1` or `clean.ps1` reports it cannot remove `publish\` or a file:** an OmniActivator instance is running from `publish\`. Close the app and re-run the script.
- **NuGet restore fails on the first build:** the build needs network access to `https://api.nuget.org/v3/index.json` to populate `cache\nuget-packages`. Subsequent builds use the local cache.
- **Build fails because Zig or ldid is missing:** install Zig 0.17.0 under `tools\zig-x86_64-windows-0.17.0` and `ldid.exe` under `tools\`, or run `build.ps1 -SkipIPhoneNotification` after at least one full build has produced `source\Veronica unlocker\ios\VeronicaAlert\bin\VeronicaCompletion.dylib` and `VeronicaAlertHost`. A clean tree has no `bin` payloads, so a normal build is required once.
- **WiX validation errors:** only `ICE03` is suppressed (see [Installer project details](#installer-project-details)); any other ICE error should be fixed in the WiX source rather than suppressed. Do not rely on incremental WiX output; `build.ps1` clears the WiX `bin`/`obj` folders on every run.
- **App does not start from a copied executable:** copy or install the whole publish output, not only `OmniActivator.exe`; the app needs `Assets\`, `Devices\`, `lib\`, and runtime files.
- **A5/A6 activation cannot reach the device or stalls:** confirm PC and device are on the same Wi-Fi/router, Windows Firewall allows the app on Private networks, the USB cable stays connected through restarts, the device is unlocked with **Trust** accepted, and the model/firmware pair is listed in the support table with a matching `patched.plist`. Ports `8080`–`8090` must be usable, or set `VERONICA_A5_BACKEND_URL` to a free local HTTP URL.
- **A5/A6 picks the wrong network adapter:** set `VERONICA_A5_BACKEND_URL` before launching, for example `http://192.168.1.20:8080/server.php`, pointing at the PC's LAN address on the same network as the device.
- **Device is not detected:** check the USB cable/connection and review `logs\device-detection.log` from **More → Open logs folder**.
- **SSH password prompt keeps appearing after changing devices:** this is expected; the verified password is cached per device session only. Use **More → Reset SSH session** to clear it manually.
- **Need a specific installer version:** run `build.ps1 -Version 2.1.0` (normalized to `2.1.0` or `2.1.0.0` as supplied) rather than relying on the app's separate in-app `v2.0.0` badge.
- **Need a fresh build from a clean tree:**
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File .\clean.ps1
  powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
  ```

## Branding and assets

The original logo is `source/Veronica unlocker/assests/logo.png`. The build uses embedded assets for the app; loose logo files are not needed at runtime.

- `source/Veronica unlocker/assests/Update-BrandAssets.ps1` crops the original logo to derive `logo-header.png` and builds a multi-resolution PNG-backed `logo.ico` (16–256 px). Run it directly in PowerShell after replacing the original image if you need to regenerate those assets.
- `source/Veronica unlocker/assests/make-device-cutouts.py` is the helper for the transparent-background device cutouts (`iphone4s`, `iphone7`, `iphone8`, `iphonex`) that the project links into the publish output under `Assets\`.
- `source/Veronica unlocker/Assets/` contains the application icon (`app.ico`), banner, logo, and `DeviceModels.json`. `Assets\**\*` is copied to build and publish output; `Assets\app.ico` is also used by the MSI for Add/Remove Programs and the Start Menu shortcut.
- Dialogs use the product name and belong to the branded main window.

## Third-party and bundled components

- `source/Veronica unlocker/lib/` contains the original third-party native binaries and libraries required at runtime (for example libimobiledevice/`imobiledevice.dll`, libplist/`plist.dll`, `usbmuxd`, `iproxy.exe`, the `idevice*` command-line tools, and `irecovery`). Their sources are not included in this workspace, so they are preserved as-is rather than treated as generated builds. Images/icons inside `lib\` are excluded from publish output by the project file.
- NuGet packages referenced by the app project: `Microsoft.WindowsAppSDK.WinUI` (`1.8.260803003`), `Microsoft.Windows.SDK.BuildTools` (`10.0.26100.7705`), and `SSH.NET` (`2026.0.0`).
- Build-time installer tooling: WiX Toolset SDK `5.0.2`.
- `source/Veronica unlocker/ios/VeronicaAlert/libSystem.tbd` is a minimal import stub describing only the symbols the alert payload uses; it is not a redistributed Apple SDK.
- `source/Veronica unlocker/Devices/A5A6/Assets/` contains the synthetic media-download SQL template and patched MobileGestalt plists used by the A5/A6 path.

## Related documentation

- [A5/A6 activation workspace notes](source/Veronica%20unlocker/Devices/A5A6/README.md)
- [iPhone completion alert notes](source/Veronica%20unlocker/ios/VeronicaAlert/README.md)
- Arabic security and migration plan: `SECURITY-AND-SERVER-PLAN.ar.md` (when present in the workspace)
- Script comments in `build.ps1`, `build_all.ps1`, and `clean.ps1`
