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

## 2026-12-09 — Screen-mirroring Phase 0 audit

- Read the low-latency two-way mirroring specification and completed its Phase 0 architecture audit before changing mirror code.
- Added `docs/MIRROR_BENCHMARKS.md` with the existing plug-in/control/auth/threading/build architecture, reconciliation decisions, phased test plan, and baseline evidence.
- Windows Release solution build: passed with 0 warnings and 0 errors. Windows protocol tests: 23/23 passed.
- Android debug APK assembly passed. Android debug unit tests: 18/18 passed. Android SDK emitted a non-fatal SDK XML v4 compatibility warning.
- Current implementation audit: primary-display GDI capture at 1280x720 max, JPEG/TLS/TCP stream, configured PC frame cadence 8 FPS, Android ImageReader/JPEG path capped by a 90 ms interval, no timestamped performance telemetry. These are source-derived limits, not measured frame-rate or latency results.
- **Built/unit-tested:** baseline Windows and Android builds plus existing unit tests.
- **Verified on real hardware:** the 8 December Windows log records a real output change from `Speakers (Realtek(R) Audio)` to `Headphones (Ultima boom 181)`: Android sent the headphones' exact endpoint ID; `eConsole`, `eMultimedia`, and `eCommunications` all returned `0x00000000`; the read-back multimedia default matched the headphones ID. On 9 December, repeat requests targeted the Realtek endpoint that was already default. Current Plug and Play state reports the Realtek speakers active and the Ultima headphones endpoint unavailable, so a fresh alternate-device switch could not be repeated today. No screen-mirror performance measurement was made in this phase.
- **Not tested:** 1080p60 WGC capture/encode, H.264 decoder pipeline, end-to-end latency, 60 FPS, touch mapping for the new pipeline, resilience/soak, and mirror security rejection cases.

## 2026-12-09 — Screen-mirroring Phase 1 benchmark

- **Request:** begin the staged low-latency two-way mirroring task with PC-side capture/H.264 file output and measured telemetry. The supplied phase gate says not to start later phases before Phase 1 acceptance.
- **Changed:** added `WgcMirrorCapture` under `apps/windows/LinkDeck.PC/LinkDeck.Core/Helpers/Mirror/` and `MediaFoundationH264FileBenchmark`; added `tools/mirror-benchmark` with hardware and forced-software modes. WGC uses bounded frame buffers and sets `GraphicsCaptureSession.MinUpdateInterval` to zero when present. Microsoft documents the property from Windows build 26100: https://learn.microsoft.com/en-us/uwp/api/windows.graphics.capture.graphicscapturesession.minupdateinterval?view=winrt-28000.
- **Hardware verification:** on the AMD Radeon 780M host, a five-second animated 1920×1080 run submitted 301 H.264 frames at 60 FPS. The entire file decoded without reported frame errors. WGC reported 444 callbacks (88.7/s); capture copy mean/p95 was 1.58/1.70 ms; `WriteSample` mean/p95 was 0.12/0.03 ms. A hardware Media Foundation transform was identified by its hardware URL attribute. The run observed capture-to-encoder-output lag on 279 samples: mean 25.98 ms, p95 34.14 ms. A separate instrumented repeat recorded 6.95% CPU averaged over 16 logical processors and Video Codec 0 GPU usage of 6.85% mean / 9.86% max over four samples; counter polling increased measured pipeline overhead.
- **Fallback verification:** a forced software run produced and decoded 301 H.264 frames at 1920×1080 and 60 FPS. It reported 325 capture callbacks (64.9/s), capture copy mean/p95 1.67/1.90 ms, `WriteSample` mean/p95 0.02/0.03 ms, and capture-to-encoder-output lag of 16.23 ms mean / 27.50 ms p95.
- **Build/tests:** Windows Release solution build passed (0 warnings/errors); Windows protocol tests passed (23/23). The mirror benchmark project built with 0 warnings/errors. Android `assembleDebug testDebugUnitTest` succeeded; 18 unit tests passed, 0 failed/skipped (tasks were up-to-date). No Android source was added for mirroring in this phase.
- **Gate status:** Phase 1 remains partially validated. The native `IMFSinkWriter.GetStatistics` call works when its structure-size field is initialized; the generated Vortice convenience wrapper returned `E_INVALIDARG`. The measured hardware capture-to-encoder-output lag exceeds 8 ms, and isolated MFT execution time is still unknown. A GPU-native sink-writer surface path with a matching D3D manager also returned `E_INVALIDARG`; the measured path uses CPU staging readback. Phase 2 transport/Android decode and live two-way sharing have not started or been tested, per the supplied phase gate.
- Detailed results and a reproduction command are in `docs/MIRROR_BENCHMARKS.md`.

### 2026-12-09 — Screen-mirroring Phase 1 repeat measurement

- Re-ran the hardware-selected and forced-software WGC/Media Foundation file benchmarks on the AMD Radeon 780M host before changing the Phase 1 pipeline.
- Hardware-selected run: 1920×1080 H.264, 301 frames at 60 FPS; capture-to-encoder-output mean/p95 29.28/41.44 ms; `WriteSample` submission mean/p95 0.14/0.06 ms. The transform was identified as a hardware MFT, but its CLSID and friendly name were unavailable. The earlier report called `f79eac7d-e545-4387-bdee-d647d7bde42a` the CLSID; that GUID is the video-encoder category.
- Forced software run: 1920×1080 H.264, 301 frames at 60 FPS; capture-to-encoder-output mean/p95 17.35/30.02 ms; `WriteSample` submission mean/p95 0.03/0.05 ms.
- ffprobe counted 301 frames in each file; ffmpeg decoded both without errors. These are file-validity results, not mobile display or end-to-end latency results.
- **Gate:** Phase 1 remains open. Capture-to-output is not isolated encoder time, so the under-8-ms per-frame encoder criterion is unverified; do not start Phase 2 until a valid measurement and acceptance are available.
- **Built/unit-tested:** no source changed during this repeat; preceding Windows Release build and protocol tests passed (0 warnings/errors; 23/23), and Android `assembleDebug testDebugUnitTest` passed (18/18; up-to-date).
- **Verified on real hardware:** WGC capture and both H.264 file outputs on this PC.
- **Not tested:** Android H.264 display, streaming, mirror touch, secure token rejection, reconnect cycles, and soak.

### 2026-12-09 — Screen-mirroring Phase 1 encoder-stage profile

- Added benchmark telemetry for CPU sample preparation/upload, sink-writer submission, sink-writer statistics polling, total per-frame CPU processing, WriteSample-entry-to-encoded-output completion, and capture-to-encoded-output lag. The benchmark now sets `MF_LOW_LATENCY=1` on the sink-writer transforms before submitting frames.
- Hardware-selected AMD Media Foundation MFT run: 1920×1080 H.264, 301 frames at 60 FPS; WGC 1,089 callbacks; capture-copy mean/p95 2.12/3.32 ms; sample preparation 1.54/2.73 ms; CPU benchmark processing 1.60/2.80 ms; encoded-output completion 22.71/34.86 ms mean/p95; capture-to-output 23.69/38.17 ms mean/p95. Hardware MFT CLSID unavailable; `f79eac7d-e545-4387-bdee-d647d7bde42a` is the video-encoder category. Both enumerated transforms reported `MF_LOW_LATENCY=1`.
- Forced-software fallback run: 1920×1080 H.264, 301 frames at 60 FPS; encoded-output completion 16.85/21.56 ms mean/p95 and capture-to-output 23.58/32.46 ms mean/p95.
- ffprobe counted 301 frames in both files; ffmpeg decoded both without errors. Windows Release solution build passed with 0 warnings/errors; Windows protocol tests passed 23/23; mirror benchmark build passed with 0 warnings/errors; Android debug build/tests passed 18/18 (up-to-date).
- **Gate:** Phase 1 remains open. The measured sink-writer input/output completion exceeds the required 8 ms for hardware and software paths. Phase 2 remains unstarted; no live mirror stream or Android decoder was tested.
- **Built/unit-tested:** instrumented capture/encode benchmark; Windows and Android builds/tests as listed above.
- **Verified on real hardware:** PC WGC capture and H.264 file generation/decoding.
- **Not tested:** mobile viewing, stream security, remote input, resilience, or long soak.

### 2026-12-09 — Screen-mirroring GPU input experiment

- Added a GPU DXGI-surface input option to the Phase 1 file benchmark. It creates a Media Foundation DXGI device manager, resets it with the capture D3D11 device using the native reset token, and passes GPU-backed BGRA textures through `MFCreateDXGISurfaceBuffer` to the sink writer. The benchmark sets `MF_LOW_LATENCY` and the hardware encoder's `CODECAPI_AVLowLatencyMode` before frames are submitted.
- The first GPU sample returned `E_INVALIDARG` because its DXGI media buffer had current length zero. Setting `IMFMediaBuffer.CurrentLength` from `IMF2DBuffer.ContiguousLength` fixed the sample; the resulting file decoded successfully.
- Hardware GPU-input run: 1920×1080 H.264, 301 frames at 60 FPS; 795 WGC callbacks; GPU copy mean/p95 0.05/0.08 ms; sample preparation 0.04/0.07 ms; `WriteSample` 0.03/0.05 ms; encoded-output completion 17.95/33.68 ms mean/p95; capture-to-output 14.60/31.38 ms mean/p95. Hardware MFT CLSID unavailable; `f79eac7d-e545-4387-bdee-d647d7bde42a` is its category GUID. `CODECAPI_AVLowLatencyMode=TRUE` returned `0x00000000`.
- ffprobe counted 301 frames; ffmpeg decoded without errors. Windows Release build passed with 0 warnings/errors; protocol tests passed 23/23; benchmark project build passed with 0 warnings/errors. Android debug build/tests passed 18/18 (up-to-date).
- **Gate:** Phase 1 remains open. GPU input removed CPU readback but encoder-stage completion remains above 8 ms. Phase 2 is still not started; do not package or publish this as an end-to-end mirroring feature.
- **Built/unit-tested:** benchmark GPU-surface path and telemetry.
- **Verified on real hardware:** WGC capture, hardware MFT H.264 output, and successful decode on the PC.
- **Not tested:** Android surface rendering, live transport, consent/token rejection, input, reconnect, and soak.

### 2026-12-09 — Screen-mirroring adapter and instrumentation correction

- The D3D11 capture device reported AMD Radeon 780M for the default path and adapter index 0, and NVIDIA GeForce RTX 5050 Laptop GPU for DXGI adapter index 1.
- AMD GPU-surface run: H.264 1920×1080, 301 frames at 60 FPS; write-entry-to-output 16.73/27.23 ms mean/p95; capture-to-output 13.55/24.13 ms. ffprobe counted 301 frames and ffmpeg decoded the file.
- NVIDIA CPU-staging run: H.264 1920×1080, 301 frames at 60 FPS; write-entry-to-output 16.81/21.90 ms; capture-to-output 19.14/24.52 ms. ffprobe and ffmpeg checks passed.
- NVIDIA GPU-surface run failed at `WriteSample` with `E_INVALIDARG`; no valid output file was produced.
- The benchmark's former `GetTransformForStream` instrumentation mislabeled the returned category GUID as the encoder CLSID. It now logs the category separately and reads `MFT_TRANSFORM_CLSID_Attribute`; the instantiated transform did not expose a CLSID. The correct MFT class ID is therefore unknown in these measurements.
- **Gate:** Neither validated hardware path meets the 8 ms encode-stage completion threshold. Phase 2 remains gated; the Android viewer/transport and input features have not been started.

### 2026-12-09 — Windows output-switching evidence review

- The prior output-switching fix is not a complete failure on available evidence: on 8 December, the phone selected `Headphones (Ultima boom 181)` from a Realtek default, and Windows logged all three role HRESULTs as `0x00000000` plus a matching multimedia default after the call.
- On 9 December, the four observed phone requests all named the Realtek endpoint, which was already the default. The exact request JSON reached Windows (`target=output`, exact `deviceId`); Windows returned `0x00000000` for each role and verified the same default. This is a successful no-op, not a second-device test.
- Current device inventory shows Realtek speakers as the only active render output; the previously selected Ultima endpoint is unavailable now. The next live test requires that a second output be connected and active. No output-routing code was changed during this review.

### 2026-12-09 — Chromium browser media integration

- Added an unpacked Chromium Manifest V3 extension with per-tab HTML audio/video and Media Session metadata polling, play/pause/stop/seek controls, common site skip selectors, an options page, and a small status popup.
- Added a Windows loopback WebSocket bridge on `127.0.0.1:17162`. It pins the extension ID, requires a random token stored under `%LOCALAPPDATA%\LinkDeck`, bounds JSON/state inputs, and merges browser tabs into the existing Android player list and selection/command path.
- Added a Windows tray setup form and copied extension assets into app build/publish output; the existing installer copies publish content recursively.
- Added a WebSocket integration test that submits tab metadata and verifies `seekby` command delivery. Invalid token rejection is covered in the same test.
- **Validation:** Windows Release build passed (0 warnings/errors); Windows tests passed 24/24; Chromium extension JavaScript syntax checks passed; manifest extension ID was recomputed from its public key and matches the host pin. A real Chrome/Edge session has not yet been connected in this log.
- **Limits:** Browser artwork is not relayed; next/previous depend on site controls. Screen-mirroring Phase 2 remains blocked by the independent 8 ms encoder gate.

### 2026-12-09 — Live validation follow-up

- The physical Android phone (Android 15, device `Android test device`) launched `com.linkdeck.debug` and showed paired host `Windows host` at `the host LAN address` as **Connected**. The Media Control screen rendered normally but showed **No media playing**, so transport controls and metadata could not be exercised against a live player. The device crash list contains no LinkDeck crash report.
- Android `assembleDebug testDebugUnitTest` succeeded (41 Gradle tasks up-to-date). Chromium extension JavaScript syntax checks passed. The Windows Release test suite now passes 24/24, including pinned-origin rejection, invalid-token rejection, browser-tab state intake, and command delivery.
- Fixed test isolation after discovering the integration test attempted to claim the live host's port 17162. Production still defaults to 17162; the test now allocates an ephemeral loopback port. Windows app Release build completed with 0 warnings/errors into a temporary validation output. The already-running host held its Core DLL, so the normal output directory was left untouched and the working host stayed online.
- The Windows host log confirms the browser bridge listens on `127.0.0.1:17162`; a direct TCP probe to that loopback port succeeded, and the paired phone maintains heartbeat traffic. A live Chrome extension session was not tested: the computer-use accessibility capture failed twice, so the extension was not installed in any browser profile.
- Current Windows PnP state reports `Speakers (Realtek(R) Audio)` active; `Headphones (Ultima boom 181)` and the other alternate endpoints are unavailable. Historical switch logs still prove the Dec 8 Realtek-to-Ultima transition succeeded with `0x00000000` HRESULTs and a matching multimedia-default readback; a fresh switch could not be repeated with the current endpoint inventory.
- No release APK, installer, or GitHub publication was produced. The screen-sharing implementation remains gated: Phase 1 GPU input measured 16.73 ms mean / 27.23 ms p95 write-to-output and 13.55 ms mean / 24.13 ms p95 capture-to-output, above the supplied 8 ms requirement. Phase 2 transport, mobile viewer, and remote input have not started.

### 2026-12-09 — Android fullscreen and phone/Windows data bridge

- Incremented Android package `com.linkdeck.debug` from version code 5 to 6 (version 1.1.4). The previous GitHub APK was rejected as a downgrade on the test phone because it was code 3; the new APK keeps the existing signer and installs in place.
- Added an immersive Android PC-screen viewer: once frames arrive, the remote display fills the screen, system bars hide with swipe-to-reveal, the display stays awake, and Back stops sharing. Setup and phone-to-PC sharing controls remain available before a PC frame arrives.
- Expanded the phone plugin to return the latest 100 SMS items across inbox/outbox and latest 100 call-log entries. Added a Windows tray window to view call history and SMS conversations and send SMS. The Windows view requests phone data only when opened or refreshed. Runtime read/send permission denials are surfaced in the window.
- Added a Windows notification listener source using `UserNotificationListener`, and Android rendering for Windows alerts. A signed sparse package manifest declares `userNotificationListener`; the installer registers it and a tray action invokes Windows' explicit permission request. Android-originated notifications keep using the existing phone listener path.
- Validation: Android debug APK installed on Android phone (`Android test device`), package reports version 1.1.4/code 6, app launched, host `Windows host` remained Connected, notification-listener/SMS/call-log permissions were present. Android `assembleDebug testDebugUnitTest` passed. Windows app Release build passed with zero warnings/errors and Windows tests passed 24/24. Installer 1.1.4 and signed sparse MSIX were built.
- Live limits: Windows notification permission has not been requested/accepted, so actual Windows-to-Android OS notifications are not verified. Phone contents were not read during validation. No screen-share frame was received because the PC must explicitly approve the incoming share; full-screen behavior is source/build validated but still needs a frame on-device. No new GitHub release was uploaded in this step.

### 2026-12-09 — 1.1.5 live installation and integration checks

- Built and installed Android `com.linkdeck.debug` version 1.1.5/code 7 on Android phone (`Android test device`), and installed Windows LinkDeck 1.1.5 with its sparse identity package. Artifacts are `distribution/releases/LinkDeck-Android-1.1.5.apk` and `distribution/releases/LinkDeck-Setup-1.1.5.exe`.
- The Android app launched to its main interface without the earlier startup crash. It authenticated to `Windows host` at `the host LAN address:17160`; Windows was listening on TCP 17160 and an established session was present at the end of the check.
- Live screen sharing was approved on Windows by the user. Android received and decoded PC desktop frames, displayed the remote image full-screen without in-app controls or system bars, and stopped the share when Back was pressed.
- Windows-to-Android notification mirroring was exercised with a synthetic Windows toast. Android logged receipt and display of the Windows notification. Android-to-Windows mirroring was exercised with a synthetic phone notification; the Android listener logged a send to one connected PC and the Windows host logged receipt and toast display. Windows listener startup was also confirmed. These tests used synthetic content only; no personal notification content was inspected.
- The LinkDeck Settings plugin list showed both `notification` and `phone` enabled. The phone call-history/messages form is implemented and the Android runtime permissions are present, but opening that tray-only Windows form and fetching live call/SMS data were not verified in this session. No call or message contents were read.
- Cleared the synthetic Android test notifications after the test. The 1.1.5 Windows test suite (24/24) and Android unit/build checks passed earlier in this release session; this continuation focused on real-device integration rather than rerunning unit tests. No GitHub publication was performed here.
