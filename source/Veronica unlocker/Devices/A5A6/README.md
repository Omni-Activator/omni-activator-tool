# A5/A6 activation workspace

This folder is isolated from the checkm8/SSH activation flow. It implements the media-download activation used by the working Bookra1n A5/A6 tool and is opened from the **More...** dialog in the main application.

## Supported devices

| Device | iOS versions |
| --- | --- |
| iPhone 4S (`iPhone4,1`) | 9.3.5, 9.3.6 |
| iPhone 5 (`iPhone5,1/2`) | 10.3.3, 10.3.4 |
| iPhone 5c (`iPhone5,3/4`) | 10.3.3, 10.3.4 |
| iPad 2 (`iPad2,1`-`iPad2,7`) | 8.4.1, 9.3.5, 9.3.6 (model-specific) |
| iPad 3 (`iPad3,1`-`iPad3,6`) | 8.4.1, 9.3.5, 9.3.6, 10.3.3, 10.3.4 (model-specific) |
| iPod touch 5 (`iPod5,1`) | 8.4.1, 9.3.5 |

The exact table is in `A5A6Support.cs`. A plist must exist at `Assets/plists/<ProductType>/<BuildVersion>/patched.plist`.

## Flow

1. Pair with the device and read a fresh firmware identity.
2. If `ActivationState` is already `Activated`, skip the cache write, optionally
   apply skip setup, and report that no MobileGestalt payload was written.
3. Start the local HTTP service on port 8080 (8081-8090 if busy).
4. Build `downloads.28.sqlitedb` from `Assets/payload.sql` using Windows SQLite.
5. Clear `/Downloads` over AFC and upload the database.
6. Restart the device, wait up to 160 seconds for reconnection, then wait
   15 + (attempt x 5) seconds for the media downloader.
7. Read `ShouldHactivate` from `idevicediagnostics mobilegestalt`. The response
   is an XML plist with the boolean nested under the `MobileGestalt` dictionary,
   not at the top level. Retry up to 5 times.
8. If skip setup is selected, write and verify the full PurpleBuddy completion
   state, including `SetupState=SetupCompleted`, over lockdown.
9. Restart once more and report the verified result.

The device and PC must be on the same Wi-Fi/router. No Internet server is used.
Windows Firewall must allow the app on Private networks.

## Skip setup on A5/A6

iOS 8/9/10 devices in this group do not provide SSH, so the SSH-based skip-setup
implementation cannot be used. `A5A6SkipSetupService` uses the lockdown service
in `lib/imobiledevice.dll` instead:

- Writes `SetupDone`, `SetupFinishedAllSteps`, `BuddySetupDone`, and
  `ForceNoBuddy` to `com.apple.purplebuddy`.
- Writes `SetupState=SetupCompleted`, the value Setup Assistant uses to leave
  its UI on iOS 9 and later.
- Writes the device's `buildVersion`/`hardwareModel`, `setupMigratorVersion`,
  language preferences, and setup-pane flags.
- Reads `com.apple.PurpleBuddy` back to confirm the values.
- Restarts the device and verifies `SetupState=SetupCompleted` persisted.

Writing only `SetupDone` and `SetupFinishedAllSteps` is not sufficient: both can
already be true while `SetupState` is still `SetupUsingAssistant`, which is the
state that kept the device in Setup Assistant. The service therefore uses
`SetupState` as the completion gate on iOS 9+. iOS 8 and older may not expose
`SetupState`; those builds keep the legacy two-flag check.

iOS mirrors the lower-case-domain write into the upper-case domain that Setup
Assistant reads, but `lockdownd_remove_value` does not remove these keys on the
tested iOS 9 build. The setting is therefore one-way: the UI warns the user
before applying it. A failed write or read-back is reported as a skip-setup
failure; it does not change the activation result.

## Files

- `A5A6ActivationRunner.cs` - orchestration, verification, retries, and skip setup.
- `A5A6AfcClient.cs` - AFC P/Invoke against `lib/imobiledevice.dll`.
- `A5A6BackendServer.cs` - temporary local HTTP server and LAN selection.
- `A5A6LockdownClient.cs` - minimal lockdown read/write client for setup preferences.
- `A5A6SkipSetupService.cs` - verified PurpleBuddy setup-completion writer.
- `A5A6PayloadBuilder.cs` - SQLite payload generation through `winsqlite3.dll`.
- `A5A6Support.cs` - device table and cache-path selection.
- `A5A6DiagnosticsParser.cs` - nested `ShouldHactivate` plist parser.
- `A5A6Log.cs` - writes `logs/a5-activation.log`.
- `Form1.A5A6.cs` - the More-dialog integration and activation flow.
- `../MoreToolsForm.cs` - the secondary **More** dialog that hosts these controls.
- `Assets/` - SQL template and patched plists.

## Optional URL override

If automatic LAN selection picks the wrong adapter, set this before launching:

```text
VERONICA_A5_BACKEND_URL=http://192.168.1.20:8080/server.php
```

The URL must use HTTP, must not contain a single quote, and its port must be
available.
