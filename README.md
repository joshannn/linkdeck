# LinkDeck

LinkDeck is a local-network companion for controlling and sharing features between an Android phone and a Windows PC.

## Architecture

```text
Android client (Kotlin / Compose)
        ↕ discovery, pairing, pinned TLS/TCP
Windows host (C# / .NET / WinForms)
```

- `apps/android/LinkDeck.Android/` contains the Android UI, foreground service, protocol, and feature plugins.
- `apps/windows/LinkDeck.PC/` contains the Windows tray app, shared protocol/core library, and .NET unit tests.
- Both clients use LinkDeck's paired-device protocol. Screen video uses a separate mutually authenticated TLS stream.
- `packaging/windows/` contains the Windows installer definition and repeatable packaging script.
- `assets/branding/` contains the supplied LinkDeck logo and its app-mark crop; `tools/branding/generate_brand_assets.py` regenerates Android launcher and Windows app/tray icons from that source image.
- `distribution/releases/` is the local output folder for versioned packages; binaries are published as GitHub Release assets rather than committed to Git history.
- `docs/` contains setup notes, project history, and the Obsidian map.

To regenerate the branding assets after changing the source image, install Pillow with `py -m pip install Pillow`, then run `py tools/branding/generate_brand_assets.py` from the repository root.

## Tech stack

- Android: Kotlin, Jetpack Compose, Gradle, Android SDK 35; minimum Android API 26.
- Windows: C#, .NET 8, WinForms, Windows APIs, Inno Setup 7 for the installer.
- Transport: local network discovery, paired device certificates, TLS/TCP, and feature packets.

## Prerequisites

- Windows 10/11 x64 for the host app.
- Android 8.0/API 26 or newer.
- Android development: JDK 17 and the Android SDK; use the included Gradle wrapper.
- Windows development: .NET 8 SDK. Inno Setup 7 is required to build the Windows installer.
- Phone and PC must be able to reach each other on the same LAN. LinkDeck uses TCP ports `17160–17260` and UDP port `17160`.

## Quick start

### Install the packaged applications

1. Download and run [LinkDeck for Windows](https://github.com/joshannn/linkdeck/releases/download/v1.10/LinkDeck-Setup-1.10.exe).
2. Download and install [LinkDeck for Android](https://github.com/joshannn/linkdeck/releases/download/v1.10/LinkDeck-Android-1.10.apk). The APK is signed with the LinkDeck debug key and uses package ID `com.linkdeck.debug`. Version 1.10 uses version code 11 and updates the matching 1.3.0 APK in place.
3. Allow LinkDeck through Windows Firewall for the trusted LAN. The LinkDeck rule covers TCP `17160–17260` and UDP `17160`.
4. Start both apps, pair the devices using the confirmation shown on each, then select a feature from the Android device list.

### Build Android

From the repository root in PowerShell:

```powershell
cd apps\android\LinkDeck.Android
.\gradlew.bat :app:assembleDebug
```

The APK is written to `apps/android/LinkDeck.Android/app/build/outputs/apk/debug/app-debug.apk`.

### Build the Windows installer

From the repository root:

```powershell
powershell -ExecutionPolicy Bypass -File packaging\windows\build-installer.ps1
```

The script publishes a self-contained Windows x64 app and writes `distribution/releases/LinkDeck-Setup-1.10.exe`. It also signs a sparse identity package using a local development certificate so Windows can offer notification-listener access. The optional installer task trusts the self-signed public certificate in the machine-wide Trusted Root store (with UAC); the private key remains in the Windows certificate store and must never be committed. The user must enable notification access from LinkDeck's tray menu and accept Windows' permission prompt. A public code-signing certificate is needed for friction-free production distribution.

## What's new in 1.10

- Screen sharing adapts JPEG quality to frame processing time and network writes. Both viewers skip superseded frames. Touch now accounts for changes to the displayed image size.
- Android Home adapts to the available space. Control combines the keyboard and touchpad. The volume mixer opens directly from Home.
- The Windows tray lets you choose among connected phones for media, messages and file sending. Each phone has its own playback state.

See the [1.10 release notes](docs/RELEASE_NOTES_1.10.md) for installation and known limits.

## Previous release 1.3.0

- Windows shows one connection alert per phone across rapid reconnects. Open device privacy to check ping, last contact and retry status.
- Each pairing has its own in-memory clipboard history for the last 30 texts within one hour. A text stays unconfirmed until the other device reports copying it. For images, use **Copy PNG to PC** on Android or **Send Clipboard to Phone** on Windows.
- To resume an interrupted transfer, select the same unchanged file again within 24 hours. Both devices need 1.3.0. The receiver can retain four partial downloads of up to 512 MiB each. A missing or expired checkpoint starts a full transfer.
- Use **Find PC** on Android or **Find My Phone** in the Windows tray. You can stop ringing remotely. Each ring lasts up to 30 seconds.

## Device privacy

Open **Paired Devices → Privacy** on Android or **Settings → Devices & privacy → Privacy center** on Windows. Review each device's identity, advertised capabilities, recent activity and permissions. Android saves switches immediately. Windows applies changes with **Save changes** and respects global plugin settings.

**Disconnect** pauses reconnection until you resume. **Revoke all** turns off feature traffic while retaining the pairing. **Forget** removes local trust. Update both devices before relying on directional permissions. Older clients can interpret empty permission lists as full access.

For a targeted Android clipboard send, open the Quick Settings tile or notification and select the PC. Automatic sync can send to every permitted PC. Disable it for manual-only sharing.

See [release notes](docs/RELEASE_NOTES_1.3.0.md) for migration details and verification limits.

## Screen sharing

Screen Share mirrors the PC's primary display to Android or the Android display to Windows. The Android PC viewer becomes immersive full-screen when the first frame arrives; Android Back exits and stops that session. It does not create a virtual extended desktop. Android requests system screen-capture consent for every phone-sharing session. Both devices must allow remote control. Enable LinkDeck Remote Input in Android Accessibility for touch and drag. The local build supports typing from Android to Windows only. It also adds speaker selection and live Windows output switching during a share. See [Screen sharing setup](docs/SCREEN_SHARE.md).

## Phone notifications, calls, and messages

Android call history and SMS conversations are fetched on demand from the Windows tray menu **Phone Call History & Messages...**; Android requires the related runtime permissions. Android notifications are forwarded through the existing notification listener. Windows notifications can be mirrored to Android after installing the identity-enabled Windows installer and accepting notification access from **Enable Windows notifications on Android...** in the tray menu. Phone history contents are requested only when its window is opened or refreshed.

## Browser media

Chrome and Chromium based browser tabs can appear beside native Windows media sessions. Use the Windows tray menu's **Browser Media Extension Setup...** item to load the included unpacked extension and copy its per-PC token into the extension Options page. The extension needs permission to inspect media metadata in web tabs; it sends only media-session fields and playback state to the loopback-only host bridge. See [Browser media setup and limits](docs/BROWSER_MEDIA.md).

## Environment variables and secrets

No environment variables or external credentials are required for the current application. `.env.example` records this. Windows settings and certificates are generated locally at runtime under `%APPDATA%\LinkDeck`; Android identity data stays in app-private storage. Do not commit local certificates, signing keys, credentials, or `.env` files.

## Dependency manifests

- Android dependency versions: `apps/android/LinkDeck.Android/gradle/libs.versions.toml` and the Gradle build files.
- Windows dependencies: `apps/windows/LinkDeck.PC/LinkDeck.App/LinkDeck.App.csproj` and the Core/Tests project files.
- This repository does not use npm, Python requirements, or another JavaScript package manager.

## Documentation and validation

- [Roadmap and acceptance criteria](docs/ROADMAP.md) · [Current handoff and next task](docs/HANDOFF.md)
- [Screen sharing setup](docs/SCREEN_SHARE.md)
- [Browser media setup and limits](docs/BROWSER_MEDIA.md)
- [Mirror capture and latency measurements](docs/MIRROR_BENCHMARKS.md)
- [Session work log](docs/SESSION_WORK_2026-12-07.md)
- [Obsidian project map](docs/obsidian/LinkDeck%20Map.md)

Protocol unit tests are in `apps/windows/LinkDeck.PC/LinkDeck.Tests/`. They do not replace live validation of Windows/Android integrations.
