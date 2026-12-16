# OmniActivator completion alert

This subproject builds a signed arm64 iOS 15+ dylib and a signed fallback host. Both binaries and the SpringBoard filter are embedded in the Windows application during its normal build.

The completion alert has the title **OmniActivator**, an **OK** button, and the message:

> The operation completed successfully.
> Please finish iPhone setup manually.

The notification explicitly opts into presentation during Setup, topmost modal presentation, and a visible lock-screen action button. It stays independent of the device's setup-completion and activation files. The fallback host carries the `com.apple.springboard.CFUserNotification` entitlement. The display options were verified against the connected device's SpringBoardServices exports and tested on its Setup screen.

When an existing writable Substrate/ElleKit tweak directory is available, the tool installs the dylib with a filter targeting only `com.apple.springboard`. Without that loader, a one-shot signed host loads the same dylib and requests the system alert. The fallback does not inject into SpringBoard or set global DYLD environment variables.

The computer arms completion notifications only after the operation completes, a new SpringBoard process identity is observed, and the device reports Activated. Each event has a unique token and exclusive claim to prevent duplicate alerts. Service acceptance creates a `.submitted` marker; only a matching `.ack` marker after pressing OK confirms visibility. Cancellation and missing acknowledgement are reported separately.

`build.ps1` uses Zig 0.17.0 and ldid from the workspace `tools` folder. The small `libSystem.tbd` describes only the imported C ABI symbols; it is not a redistributed Apple SDK. `verify_payload.py` checks the actual Mach-O architecture, iOS deployment target, exports and signed pages.

The alert-only test displays a clearly labelled English test message and does not run activation, cache processing, or a userspace restart. The visible OK button and its acknowledgement were confirmed on the connected iPhone during Setup.

Keep the iPhone connected until the Windows tool finishes verification after the userspace restart.
