# LinkDeck

LinkDeck connects an Android phone and a Windows PC over a local network. It provides media and volume controls, touchpad and keyboard input, presentation controls, clipboard sharing, file transfers, PC commands and status, screenshots, microphone controls, and phone notifications/media features.

This GitHub repository contains the installable builds and release documentation. The application source code is maintained separately and is not included here.

## Downloads

- [Android APK — v1.0.0](releases/LinkDeck-Android-v1.0.0.apk)
- [Windows setup installer — v1.0.0](releases/LinkDeck-Setup-1.0.0.exe)

The Android package is built from the debug variant (`com.linkdeck.debug`), but is named with the app version for easier identification. The Windows setup installs the self-contained x64 app per-user. It adds a Start Menu shortcut, offers an optional desktop shortcut, and registers an uninstaller.

## Install

### Android

Copy the APK to the phone and open it, or install with Android Debug Bridge:

```powershell
adb install -r releases\LinkDeck-Android-v1.0.0.apk
```

Android may ask you to allow installation from the app used to open the APK. Grant LinkDeck the platform permissions needed for the features you use.

### Windows

Run `releases\LinkDeck-Setup-1.0.0.exe` and follow the setup wizard. LinkDeck runs in the system tray after launch. Windows Firewall may need an inbound rule for TCP/UDP port `17160`; the app provides a firewall setup action that may require administrator privileges. The installer does not change firewall settings automatically.

## Pair and connect

1. Put both devices on the same reachable local network.
2. Start LinkDeck on Windows and Android.
3. Pair the devices using the confirmation/code shown in the apps.
4. Grant Android permissions for the features you intend to use.
5. Configure the PC shared folders in LinkDeck settings before browsing files from the phone. The phone can browse within configured shared folders and their accessible descendants.

Windows settings and paired-device data are stored under `%APPDATA%\LinkDeck`. Review shared-folder selections carefully; their contents are made available to paired devices. Android can restrict clipboard access while LinkDeck is backgrounded, so reopening the app may be needed to sync a clipboard change made in the background.

## Validation

Build and hardware-test details, including known platform limitations and features not yet exercised end-to-end, are recorded in [the latest session work log](docs/SESSION_WORK_2026-12-07.md). A successful install or protocol unit test does not by itself verify every feature on every device.

