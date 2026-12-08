# LinkDeck

LinkDeck is a local network companion app for controlling and sharing features between an Android phone and a Windows PC. The repository contains an Android client and a Windows tray application backed by a shared packet protocol.

## Project layout

- `LinkDeck.Android/` — Android application (Kotlin, Jetpack Compose, Android Gradle Plugin).
- `LinkDeck.PC/LinkDeck.App/` — Windows tray application.
- `LinkDeck.PC/LinkDeck.Core/` — Windows protocol, pairing, and feature plug-ins.
- `LinkDeck.PC/LinkDeck.Tests/` — .NET protocol unit tests.
- `_kdeconnect_reference/` — extracted KDE Connect source used as a behavior reference; it is not part of either LinkDeck build.
- `docs/SESSION_WORK_2026-12-07.md` — detailed record of the latest fixes and device checks.

## Feature areas

Version 1.1.1 fixes PC output-device discovery and switching in the Android volume mixer. The clients include pairing and device discovery, media controls and metadata, volume controls, touchpad/input and keyboard, presentation controls, clipboard, file browsing/transfers, PC commands and status, screenshots, two-way screen mirroring with optional remote touch/text input, microphone controls, phone notifications/media, and power actions. Feature availability depends on pairing, platform permissions, host configuration, and the connected device/application.

### Screen mirroring

Open **Screen Share** for a paired PC. The phone can request the PC's primary display or share its own display to the Windows viewer. The host must approve each request. Frames use a separate mutually authenticated TLS stream on TCP ports `17251–17260`; add these ports to the LinkDeck Windows Firewall rule if the connection is blocked.

Screen mirroring is not a virtual extended desktop. Android asks for screen-capture consent for each phone-sharing session. Touch control is opt-in on both devices; controlling Android also requires enabling LinkDeck under Android Accessibility settings. Sending text into Android apps requires selecting LinkDeck Remote Keyboard in Android keyboard settings and focusing a text field on the phone.

## Requirements

- Windows 10/11 x64 for the packaged PC installer.
- Android 8.0/API 26 or newer (configured target SDK 35).
- Both devices on a mutually reachable local network. LinkDeck uses TCP/UDP port `17160`; Windows Firewall may need an inbound rule.
- Android SDK/JDK 17 and Gradle wrapper for Android development; .NET 8 SDK for PC development.

## Build

### Android debug APK

From PowerShell:

```powershell
cd LinkDeck.Android
.\gradlew.bat assembleDebug
```

APK output:
`releases/LinkDeck-Android-1.1.1.apk`

Gradle writes `app-debug.apk`; copy the built artifact to the versioned filename above when preparing it for distribution. This APK is signed with the debug key and uses the `com.linkdeck.debug` application ID.

Install on a connected device:

```powershell
adb install -r ..\releases\LinkDeck-Android-1.1.1.apk
```

The debug application ID has the `.debug` suffix (`com.linkdeck.debug`).

### Windows installer

From the repository root:

```powershell
powershell -ExecutionPolicy Bypass -File installer\build-installer.ps1
```

This publishes a self-contained Windows x64 app and packages it as a per-user setup program. Inno Setup 7 is required to compile the installer.

Installer output: `releases/LinkDeck-Setup-1.1.1.exe`

The installer adds a Start Menu shortcut, offers an optional desktop shortcut, and registers an uninstaller. It does not add Windows Firewall rules automatically; configure TCP ports `17160–17260` and UDP port `17160` in LinkDeck settings if needed.

### Protocol unit tests

```powershell
dotnet test LinkDeck.PC\LinkDeck.Tests\LinkDeck.Tests.csproj -c Release
```

## First connection

1. Start LinkDeck on Windows; it runs from the system tray.
2. Allow LinkDeck through Windows Firewall for the trusted local network (TCP/UDP `17160`). The app has a Firewall settings action; adding firewall rules may require administrator privileges.
3. Start LinkDeck on Android and keep both devices on the same reachable LAN.
4. Pair the discovered devices using the displayed pairing confirmation/code on both sides.
5. Grant Android permissions only for features you intend to use. Notification access, media-session access, battery optimization exemption, clipboard access, and call/SMS permissions are platform- and feature-dependent.
6. Configure PC shared folders in LinkDeck settings before browsing files from Android. Browsing is limited to those explicitly shared roots and their accessible descendants.

## Configuration and data

Windows settings/device data are stored under `%APPDATA%\LinkDeck`. Shared folders are the roots configured there. Avoid adding broad or sensitive locations unless you intend to expose their contents to paired devices. Android background behavior is subject to Android's clipboard, battery, and foreground-service restrictions; reopening the app can be necessary for clipboard catch-up.

## Security and testing notes

The protocol code includes device discovery, TLS/certificates, pairing, subnet checks, and reconnect handling. Use pairing only on networks you trust and review the configured shared folders. Unit tests cover protocol behavior; they do not establish that every operating-system integration works on every machine. Consult `docs/SESSION_WORK_2026-12-07.md` for the latest hardware validation and outstanding checks.

## Contributing

Keep Android and Windows packet behavior aligned when changing a feature. Add/update protocol tests for packet or serialization changes, then validate the affected feature on both endpoints when hardware is available.
