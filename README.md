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
- `distribution/releases/` is the local output folder for versioned packages; binaries are published as GitHub Release assets rather than committed to Git history.
- `docs/` contains setup notes, project history, and the Obsidian map.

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

1. Download and run [LinkDeck for Windows](https://github.com/joshannn/linkdeck-private/releases/latest/download/LinkDeck-Setup-1.1.0.exe).
2. Download and install [LinkDeck for Android](https://github.com/joshannn/linkdeck-private/releases/latest/download/LinkDeck-Android-1.1.0.apk). The APK is debug-signed and uses package ID `com.linkdeck.debug`.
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

The script publishes a self-contained Windows x64 app and writes `distribution/releases/LinkDeck-Setup-1.1.0.exe`.

## Screen sharing

Screen Share mirrors the PC's primary display to Android or the Android display to Windows. It does not create a virtual extended desktop. Android requests system screen-capture consent for every phone-sharing session. Remote touch, text, and common keys require opt-in on both devices; controlling Android also requires enabling LinkDeck Remote Input in Accessibility settings and selecting LinkDeck Remote Keyboard for text input. See [Screen sharing setup](docs/SCREEN_SHARE.md).

## Environment variables and secrets

No environment variables or external credentials are required for the current application. `.env.example` records this. Windows settings and certificates are generated locally at runtime under `%APPDATA%\LinkDeck`; Android identity data stays in app-private storage. Do not commit local certificates, signing keys, credentials, or `.env` files.

## Dependency manifests

- Android dependency versions: `apps/android/LinkDeck.Android/gradle/libs.versions.toml` and the Gradle build files.
- Windows dependencies: `apps/windows/LinkDeck.PC/LinkDeck.App/LinkDeck.App.csproj` and the Core/Tests project files.
- This repository does not use npm, Python requirements, or another JavaScript package manager.

## Documentation and validation

- [Screen sharing setup](docs/SCREEN_SHARE.md)
- [Session work log](docs/SESSION_WORK_2026-12-07.md)
- [Obsidian project map](docs/obsidian/LinkDeck%20Map.md)

Protocol unit tests are in `apps/windows/LinkDeck.PC/LinkDeck.Tests/`. They do not replace live validation of Windows/Android integrations.
