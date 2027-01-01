# LinkDeck 1.3.0

Update both apps for clipboard delivery confirmation, resumable transfers and remote ring controls.

## Changes

- Fixed an Android startup crash when the notification listener connected before the service had initialized.
- Windows suppresses repeated connection alerts during socket replacements and reconnects under 20 seconds. Device privacy shows latency, time since the last packet and retry state.
- Clipboard history keeps up to 30 text items per pairing in memory for one hour. Clear it from the Android clipboard screen or Windows tray. Text stays unconfirmed until the other device reports copying it. Auto-sync can send to all permitted peers. Android requires foreground focus to read clipboard text.
- Share PNG images up to 1 MiB and 4096 pixels per side. Android uses an explicit file picker for sending.
- Send an unchanged file again within 24 hours to resume on compatible devices. The receiver can retain four partial downloads of up to 512 MiB each. LinkDeck verifies the saved prefix and final SHA-256. Larger files use a full transfer. Windows preserves existing files with the same name.
- Find PC and Find My Phone support remote stop and a 30-second limit. Phone alarms use the configured volume.

## Installation

Download the APK and Windows x64 setup executable from Assets. The Android build uses the same debug signing certificate as 1.2.0, package `com.linkdeck.debug`, version code 10. Install over the previous version to preserve pairing. The Windows installer has no commercial publisher signature. Windows notification mirroring is optional and uses a locally signed identity package. Enable it only if you accept the publisher trust and notification access prompts.

## Verification

77 Android tests and 68 Windows tests passed. Browser bridge tests were excluded. The corrected APK was upgraded in place on a paired phone. Cold and warm launches, reconnection, a 15 ms ping, Disconnect and Resume, and a 32 MiB Android-to-Windows transfer with matching SHA-256 were verified against a Windows build. The installed Windows upgrade, repeated tray alerts, live interrupted resume, multi-device behavior, clipboard receipts, PNG paste and ring controls still need hardware checks.

## SHA-256

```text
d493fd61e7f3edf02905fe42da80f93ecd4c0fc1430ee28bf678dd01b711ec1e  LinkDeck-Android-1.3.0.apk
6e975fdfde408e6056e9fe2eb872cdef71eaf9ce235ac1412e6789418c632a33  LinkDeck-Setup-1.3.0.exe
```
