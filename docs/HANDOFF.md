# LinkDeck session handoff

Read [the roadmap](ROADMAP.md) and run `git status --short --branch` and `git diff HEAD --stat` before editing. Preserve existing work. Keep credentials, signing material, local settings, logs and build outputs out of Git.

## Starting point

- Release 1.2.0 includes phases 1A–D and the Android foreground text sending part of 2A. The original baseline was 1.1.6 at `dccf347`.
- Android text sends use the standard foreground clipboard path. Keep the existing picker, focus and session checks. Local clipboard changes and remaining checks are described below.
- Android entry points are `MainActivity` and `LinkDeckService`. Windows starts in `apps/windows/LinkDeck.PC/LinkDeck.App/TrayApplicationContext.cs`. Each platform has its own protocol and plugin code. Control uses newline-delimited JSON over TLS on TCP 17160. Transfers and JPEG screen frames use separate TLS streams. Android initiates the current pairing flow and Windows displays the approval dialog.
- Check for overlapping scheduled work before making changes. Keep future development local unless separately authorized.

## Release checkpoint · 1.3.0

See [release notes](RELEASE_NOTES_1.3.0.md) for the build and upgrade details. The next slice is 2D. Check for overlapping scheduled edits and preserve the current working tree.

- **2C** · Windows `ConnectionAlerts` compares the active device IDs on the tray thread. A socket replacement or less than 20 seconds offline keeps the same alert state. Each phone has its own state. Both `ConnectionManager` implementations hold outbound reservations through identity, arbitrate simultaneous authenticated sessions with `ConnectionPriority` and schedule a single retry loop per known paired peer with a 1–30 second backoff. Phone-initiated sessions win, then the newest dialer identity timestamp, then the higher client port for ties. Both privacy screens show ping, last packet age and retry state. Windows starts its reader after wiring callbacks and queuing identity. Confirm with two devices, Wi-Fi changes, wake and shutdown. Check stale sockets, delayed callbacks and a genuine long absence. Full shutdown draining remains open.
- **2A** · Both `ClipboardPlugin` implementations keep the last 30 text items per device ID and pinned certificate for one hour in memory. Clear on either device, forget or exit. Windows tray → Clipboard History. Android → Clipboard. Windows listens for clipboard changes with a sequence-number fallback. Android auto-send still requires foreground focus. Explicit Windows sends and requests select a phone if several are connected. Remote writes carry a local echo marker. A text sender includes an optional 32-character lowercase hex `receiptId`. After applying text, an authorized receiver returns `linkdeck.clipboard.received` with that ID only. Only the originating session can confirm a queued entry. Older peers or blocked replies leave it unconfirmed. See [both packet shapes](fixtures/clipboard.ndjson). Auto-sync is text only. Android can pick a PNG for PC paste and receive a PNG via FileProvider. Windows can send a clipboard image. Limit 1 MiB and 4096 pixels per edge. Image receipts and image history are outside this slice.
- **2B** · `VerifiedPayload` checks declared length, SHA-256, cancellation and continued access on both sides. Missing checksums are rejected, including from older senders. Windows adds a numeric suffix on collisions and checks shared path components for reparse points. Android uses unique app-private staging, counts bytes while hashing source URIs and checks the shared tree through the document provider. With fileResume 1 on both peers, a file receiver sends an 8-byte big-endian offset over the payload TLS socket. With a nonzero offset the sender first writes the 32-byte SHA-256 of the prefix and then the remaining bytes. The receiver checks the prefix and final file. An unchanged resend can reuse one of four partials, each up to 512 MiB and less than 24 hours old. The cache key includes the device, pin, name, size and digest. Older peers use the original stream. Path checks alone do not address concurrent folder replacement.
- **2D** · Android controls → Find PC. Windows tray → Find My Phone, Stop Phone Ring or Stop PC Ring. Existing findphone ring/stop packets use a target of `phone` or `pc`. Android still accepts legacy untargeted ring requests. A dismissal cannot stop a PC ring. Only the session that started a ring can stop it remotely. Local dismissal, permission loss, disconnect and the 30-second limit end the ring. The phone uses its configured alarm volume. Verify DND, vibration, torch release and both stop directions with consent.

**Verification** · From `apps/android/LinkDeck.Android` run `.\gradlew.bat --offline --console=plain '-Pandroid.builder.sdkDownload=false' :app:testDebugUnitTest :app:assembleDebug`. From `apps/windows/LinkDeck.PC` use the local .NET SDK with `dotnet test LinkDeck.Tests/LinkDeck.Tests.csproj -c Release --no-restore --filter 'FullyQualifiedName!~BrowserMediaBridgeTests' -p:NuGetAudit=false` then `dotnet build LinkDeck.App/LinkDeck.App.csproj -c Release --no-restore`. Keep the repository fixture when running either suite. Browser bridge tests use local token handling and were excluded.

The final 1.3.0 build passed 77 Android tests and 68 Windows tests. Android code 10 retains the 1.2.0 signer and package ID. The first device run caught an uninitialized plugin manager in the Android notification listener. The corrected service publishes its instance only when ready and resolves listener actions at dispatch. It passed an in-place install, cold launch and later warm start, with the existing pairing, 15 ms ping, Disconnect and Resume confirmed against the Windows build. A synthetic 32 MiB Android-to-Windows file arrived with matching SHA-256. The user confirmed both directions and asked to stop transfer tests. Interrupted resume is covered in unit tests. No live alarm, personal messages, Windows install or permission changes. Live alert counts, mixed-version transfers, multiple phones, PNG and clipboard acknowledgements are unverified.

## Earlier checkpoints

**1A · Windows responder implemented locally, device checks open.** Under `apps/windows/LinkDeck.PC/`, see `LinkDeck.Core/Protocol/{PairingManager,ConnectionManager,DeviceConnection}.cs` and `LinkDeck.App/{TrayApplicationContext,Forms/PairingForm}.cs`. Windows ignores inbound `PairAccept`. A single-use local dialog decision must match the live connection, device ID and certificate fingerprint within 60 seconds. Only one prompt can be active. Overlapping requests require a retry. Normal packets and remote unpair require the active connection. An older disconnect cannot remove its replacement. Wire format and existing trust records are unchanged.

From the repository root in PowerShell, using the installed SDK and existing restore outputs, the following passed.

```powershell
& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" test apps/windows/LinkDeck.PC/LinkDeck.Tests/LinkDeck.Tests.csproj -c Release --no-restore --filter 'FullyQualifiedName~PairingConsentTests|FullyQualifiedName~PairingCodeTests'
& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" build apps/windows/LinkDeck.PC/LinkDeck.App/LinkDeck.App.csproj -c Release --no-restore
```

14 passed, 0 failed, 0 skipped. Nine new cases in `LinkDeck.Tests/Protocol/PairingConsentTests.cs` use synthetic peers and a fake clock. Five existing tests cover code calculation. Windows Release build had 0 warnings and 0 errors. No full Windows suite run.

**Open checks** — Exercise actual packet routing, dialog and saved trust with test devices. Compare codes, accept and reconnect after restart. Separately reject, wait 60 seconds, disconnect mid-dialog and overlap two devices. Confirm no stale approval works and the second peer can retry. Check dropped acceptance delivery since Windows saves local approval before sending the response. No live pairing or device tests ran.

**1B · Android authorization implemented locally, 2027-01-01, device checks open.** In the Android Kotlin tree, `protocol/ConnectionManager.kt` creates a fresh socket for each explicit attempt. Discovery supplies an expected ID, manual IP uses the TLS peer's identity. `protocol/PairingManager.kt` binds one prompt to the socket, ID, certificate, direction and a monotonic 60-second deadline including connection time. `protocol/DeviceConnection.kt` flushes identity and pairing writes on IO. Trust is persisted via atomic replacement before local activation. `ui/screens/PairingScreen.kt` ties decisions and Back to the displayed request. Wake-on-LAN in `DeviceListScreen.kt` can only update an existing matching record. No wire changes. All four clipboard draft files matched their starting hashes.

From `apps/android/LinkDeck.Android` with the cached wrapper and JDK 17, both commands passed.

```powershell
.\gradlew.bat --offline --console=plain :app:compileDebugKotlin
.\gradlew.bat --offline --console=plain :app:testDebugUnitTest
```

37 passed, 0 failed, 0 skipped. The 19 cases in `PairingAuthorizationTest.kt` use synthetic peers, virtual time and temporary stores. They cover both directions, stale decisions, replacement, identity changes, expiry, failed writes, disconnects, persistence and Wake-on-LAN. No APK packaging, installation, UI automation, TLS socket or live device test. Verify discovery and manual IP, Back, cancellation, expired prompts, restart and two competing peers. A flushed response does not prove receipt. Check for one-sided trust on lost responses or local storage failure after sending approval.

**1C · Per-device permissions and session ownership, 2027-01-01.** Implemented locally. Use Android Plugin Settings or Windows Device Details. Receive includes incoming requests and data. Send includes commands and replies. Screen sharing needs both directions. Remote screen input additionally requires the corresponding input permission and session consent. Windows global settings still take precedence. Pairing and heartbeat traffic remain available.

- `PairingManager.kt` and `DeviceStore.cs` interpret missing `sendPlugins` as a legacy record. An old empty list meant all 17 current features. An old nonempty list applies in both directions. Explicit lists can now stay empty across restart. No automatic screen grant to a restricted list. New pairings retain the current full defaults. Older versions cannot enforce the new directions and may interpret an empty list as allow-all.
- Both `FeatureAccess` implementations and connection managers check the pinned active owner. Direct sends, broadcasts and queued writes check the recipient. File, clipboard image, artwork, screenshot and screen streams recheck permissions during transfer. Screen callbacks use the owning connection. Windows phone actions and data events follow their source. Android clipboard replies stay on the requesting socket. Four pre-existing clipboard draft files are unchanged by hash.
- Offline verification passed with 44 Android tests and 21 focused Windows tests, 0 skipped. Seven new cases per platform cover legacy and empty lists, restart, failed saves, all plugin names, two simulated recipients, revocation, replacement and input permission. Windows Release build passed with 0 warnings and 0 errors. Android compilation warned about the existing always-true condition in `DeviceListScreen.kt` and deprecated call API in `PhonePlugin.kt`.

From the Android root run `.\gradlew.bat --offline --console=plain :app:testDebugUnitTest`. From the repository root run the Windows commands below.

```powershell
& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" test apps/windows/LinkDeck.PC/LinkDeck.Tests/LinkDeck.Tests.csproj -c Release --no-restore --filter 'FullyQualifiedName~PairingConsentTests|FullyQualifiedName~PairingCodeTests|FullyQualifiedName~FeatureAccessTests'
& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" build apps/windows/LinkDeck.PC/LinkDeck.App/LinkDeck.App.csproj -c Release --no-restore
```

**Manual checks still open** — No app install, live TLS, UI or hardware tests. Pair two peers and verify only permitted recipients receive broadcasts, direct replies and phone data. Disable the last toggle, restart, then revoke screen, input and file access during a session. Check stale controls, stop, unpair and reconnect. Policy tests simulate delivery. They do not measure in-flight bytes, UI timing or native input. Already dispatched operations cannot be recalled. Screen packets still lack a per-share nonce for successive shares on one connection. File integrity and resume remain 2B.

**1D · Device management and privacy, 2027-01-01.** On Android open **Paired Devices → Privacy** for a device. On Windows use **Settings → Devices & privacy → Privacy center** or double-click the row. Android saves switches immediately. Windows uses **Save changes** and labels globally blocked features **PC off**. Peer reports come from the current identity packet and never grant permissions. Revoke all clears both lists while keeping trust. Forget removes local trust. Confirm removal separately at the other end if offline.

- `connectionPaused` defaults to false for existing pairings. Disconnect saves the pause before closing. Both connection managers check it on activation, retry and permission checks. Resume permits reconnect via discovery or a known address. A paused peer stays paused across app restart. Changes check the selected certificate.
- `SessionActivity.kt` and `SessionActivity.cs` retain up to 24 groups per live connection in memory. Entries contain known feature, direction, allowed/blocked, time and count. Clear or disconnect to discard them. Allowed means admitted or written locally, without a delivery guarantee. This history is independent of existing diagnostic logs.
- 50 Android unit tests and 27 focused Windows tests passed, 0 skipped. Six new tests per platform cover restart, denial, stale identity, failed writes, capability filtering and activity privacy. Windows Release build passed with 0 warnings or errors. Android compilation still warns about the existing always-true device-list condition. A separate local PowerShell smoke check instantiated the hidden WinForms dialog with temporary synthetic settings and no network services. Identity, 17 feature rows, resume, global override and deny-all save/reload passed. All four clipboard draft hashes matched.
- Repeat the Android and Windows build commands under 1C. Use this updated Windows test filter from the repository root.

```powershell
& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" test apps/windows/LinkDeck.PC/LinkDeck.Tests/LinkDeck.Tests.csproj -c Release --no-restore --filter 'FullyQualifiedName~PairingConsentTests|FullyQualifiedName~PairingCodeTests|FullyQualifiedName~FeatureAccessTests|FullyQualifiedName~DevicePrivacyTests'
```

**Open checks for 1A–D** — No live TLS pairing, Android UI, hardware or visual layout tests. With two paired devices, pause one during sharing, restart both apps, rediscover and verify it stays paused while the other operates. Resume, revoke all during input and file transfer, inspect activity and clear it. Forget and verify local removal after restart. Check stale callbacks, reconnect timing, remote unpair delivery and activity isolation.

**2A · Android foreground text sends.** The existing Quick Settings tile and notification still open MainActivity. Both now show a PC picker, as does Android text sharing. In-app sends and history taps use the PC on that screen. Offline, paused and denied targets stay disabled. Wait for the row to become available and tap to retry. Nothing is queued for later automatic delivery to a replacement connection.

- MainActivity checks resume, binding, window focus and device lock instead of sleeping. LinkDeckService no longer reads the clipboard for a service action. ClipboardPlugin gates listener and remote reads, skips sensitive-marked items and sends plain text only. Auto-sync still targets all permitted peers when enabled. It is suspended in the picker. File shares and the wire format are unchanged.
- ClipboardSender checks the selected session and send permission before reading and again before enqueue. Feedback reports local queue status only. Duplicate taps within one second are suppressed per session. A targeted clipboard item is excluded from automatic catch-up while its in-memory marker survives. No remote receipt or Windows paste confirmation is available.
- From `apps/android/LinkDeck.Android` with the cached wrapper and JDK 17, run the following in PowerShell.

```powershell
.\gradlew.bat --offline --console=plain '-Pandroid.builder.sdkDownload=false' :app:testDebugUnitTest
```

The initial compile command with the property unquoted failed during task selection. Quoting it fixed argument parsing. The suite passed first with 57 tests and then with 59 after review, 0 failed, 0 skipped. The first test run warned about SDK XML version 4 versus supported version 3. Nine new ClipboardSenderTest cases use fake sessions and a clock. They cover two targets, inactive reads, denial, replacement, offline retry, queue failure, duplicate suppression, automatic catch-up, sensitive flags and packet size. Reviewed the diff and ran `git diff --check` successfully.

**Still open** — No app installation, UI, live TLS, Windows or hardware tests this run. Check cold and warm starts, lock/unlock, Back, rotation, pairing during selection, sensitive clips, two PCs with auto-sync on and off, permission changes and disconnect/retry on hardware. Verify actual receipt and echo behavior after restart. The local checkpoint above supersedes the history, change event, image and delivery work from this earlier stage. Remaining 1A–D device checks are open.

## Next bounded task

2D — Bind mirrored notification actions and dismissal to a specific active pairing. Handle Android notification removal on Windows, suppress duplicate updates, and test same-ID collisions, stale actions, DND and lost permission using synthetic notifications. Avoid new transfer checks unless requested. Keep the next changes local until authorized.
