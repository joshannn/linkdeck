# LinkDeck session work log — 7 December 2026

This note records the fixes and checks performed in the recent LinkDeck session. It distinguishes code/build checks from live device checks; it is not a claim that every app feature has been validated.

## User-reported issues addressed

- Automatic clipboard synchronization was not reliably working in both directions.
- PC power actions failed except lock and sign out.
- Media volume control felt delayed and was constrained; double-tap seek did not behave as a relative seek.
- Browse PC crashed when opening a folder.
- The user asked for access to files in shared folders.
- The Android media session initialization previously crashed because it was not initialized on the main thread.

## Implementation changes

### Android clipboard and lifecycle

- Enabled automatic clipboard sync by default for upgraded installations through a one-time preference migration.
- Read clipboard contents directly from the clipboard-change callback before dispatching work, avoiding delayed reads that Android may reject.
- Added one-shot suppression for remote clipboard echoes and handling/logging for background clipboard read restrictions.
- On activity resume/window focus and service reconnection, send the current clipboard when auto-sync is enabled. This provides catch-up after the user reopens LinkDeck.
- Media session initialization is dispatched to the Android main dispatcher, as required by the platform API.

### Windows clipboard

- Reduced polling interval from 1.5 seconds to 400 milliseconds.
- Marked remotely received clipboard text as already sent, preventing immediate echo loops.
- Added retrying STA-thread clipboard writes and warning logs when Windows rejects an update.

### Media controls and volume

- Updated the Android gesture view to use current event callbacks and view width during gestures, avoiding stale pointer-input state.
- Added a relative `seekby` protocol operation. Windows reads the current media timeline position and clamps the requested offset to the track range.
- Android media controls use relative ten-second seek actions and optimistic volume state while a slider is being dragged.
- Windows volume state snapshots are coalesced to reduce expensive mixer enumeration while slider updates arrive rapidly.

### Windows power commands

- Sleep and hibernate now enable the shutdown privilege before calling the Windows API.
- Shutdown/restart/sign-out command execution checks the process exit result and returns a useful failure instead of treating process creation as success.

### PC file browsing

- File browse response properties now serialize with the field names expected by Android. The mismatch previously produced duplicate empty Compose list keys and crashed the browser.
- Shared-root indexes are preserved; relative path segments are validated; reparse points and inaccessible folders are handled safely.
- Browse failures are surfaced in the Android file-browser UI and stale entries are cleared when starting a new request.
- Browsing and transfers cover the contents of configured shared roots. This does not expose the entire PC filesystem automatically.

## KDE Connect source review

The supplied KDE Connect source was consulted as a behavioral reference, not copied wholesale. In particular, its MPRIS control uses relative seek offsets, and its Windows system-volume plugin maps normalized volume levels to the Windows scalar range. LinkDeck's changes were implemented in LinkDeck's own protocol and plugin architecture.

## Build and install results

- Android debug APK build completed successfully using the Gradle wrapper.
- Windows Release build completed successfully with 0 warnings and 0 errors.
- Latest debug APK was installed on the connected Android device (`com.linkdeck.debug`, version `1.0.0`).
- Latest Windows executable was running on the PC host.
- Android showed the paired Windows host as connected. PC TCP port `17160` was listening, with an established connection from the Android device on the same LAN.

## Live checks performed

| Area | Result | Evidence / limits |
| --- | --- | --- |
| Connection | Pass | Android home showed paired PC connected; PC listener and TCP connection were present. |
| Clipboard PC → Android | Pass | Sent a synthetic marker and observed it on the phone. |
| Clipboard Android → PC | Pass | Sent a synthetic marker and observed it on the PC. A phone clipboard copied while the app was backgrounded synced after reopening the app. |
| Android background clipboard | Platform-limited | Android 15 can restrict background clipboard reads. Reopening the app triggered catch-up; continuous background two-way clipboard behavior is not guaranteed by this check. |
| Relative media seek | Pass | Double-tap left moved the shown position from 2:06 to 1:56; double-tap right returned 1:56 to 2:06. |
| Volume | Pass for tested range | A gesture changed PC master volume from 6% to 14%; mixer volume could be raised to 90%. This disproved the earlier 40% cap in this live check. PC master volume was restored to 6% and unmuted afterward. |
| Browse PC | Pass | Browser opened and listed a configured shared root and nested files. |
| File transfer | Pass | Downloaded a HEIC file from a configured shared folder. The phone and PC SHA-256 values matched; the test file name and checksum are omitted from this note. |
| Browse crash | No recurrence during check | Historical pre-fix crash remained visible in Android crash history; no new crash appeared during the post-fix browse/download check. |
| Power actions | Not live-tested | Build/code paths were updated, but shutdown/restart/sleep/hibernate were not invoked because they disrupt or power off the test host. Lock/sign out were previously reported by the user as working. |

Clipboard checks used synthetic strings. The prior clipboard content was not recorded, so the last synthetic test marker may remain in clipboard history/current clipboard.

## Artifacts

- Android APK (session-era artifact): `apps/android/LinkDeck.Android/app/build/outputs/apk/debug/LinkDeck-Android-v1.0.0.apk`.
- Windows setup installer (session-era artifact): `distribution/releases/LinkDeck-Setup-1.0.0.exe` (52,515,734 bytes).
- Installer definition: `packaging/windows/LinkDeck.iss`; repeatable publish/package script: `packaging/windows/build-installer.ps1`.
- Current packaged version: `distribution/releases/LinkDeck-Android-1.1.0.apk` and `distribution/releases/LinkDeck-Setup-1.1.0.exe`.
- The installer is an x64, self-contained, per-user setup with Start Menu shortcut, optional desktop shortcut, and uninstaller registration. It does not automatically change Windows Firewall rules.
- Installer compilation succeeded with Inno Setup 7.1.1. The setup was not installed as part of this packaging step.

## Remaining validation

- Exercise each power action on a safe/available host and confirm both the Windows result and mobile acknowledgement.
- Verify always-on two-way clipboard behavior under Android's background restrictions, across screen-off and process-recreation cases. Current live result confirms foreground/reopen catch-up, not unrestricted background reads.
- Continue full feature regression on the actual host/player combinations in use. This session did not validate every LinkDeck module or every third-party media player.
- Install and smoke-check the setup on a clean Windows account/device; the packaging output itself has been generated but not exercised through installation/uninstallation.

## Add the remaining Antigravity history

Append earlier work below this section or add dated entries. For each change, note the source request, affected files, build/test result, and whether it was verified on hardware. Keep reported results separate from planned or unverified actions.
