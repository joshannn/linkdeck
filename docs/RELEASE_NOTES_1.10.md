# LinkDeck 1.10

Install both files for matching screen sharing and controls. Version 1.10 follows 1.3.0 under the new release numbering scheme.

## Installation

- Android 8 or later — download **LinkDeck-Android-1.10.apk** and open it on your phone. This is a debug-signed build of `com.linkdeck.debug` with version code 11. It upgrades the matching 1.3.0 installation in place.
- Windows x64 — exit LinkDeck from the tray and run **LinkDeck-Setup-1.10.exe**. The installer lacks a public code-signing signature. The optional Windows notification feature uses a locally signed identity package. Leave the notification option unchecked to skip machine-wide certificate trust.

## Changes

- Adaptive JPEG compression, latest-frame handling and touch mapping in both directions. Desktop video refreshes less frequently when idle.
- Live audio routing during sharing, including a Windows output selector and adjustable Windows delay when sharing Android.
- Responsive Android Home, combined touchpad and keyboard, custom shortcuts and a direct volume mixer.
- Windows tray device picker and separate playback state for each phone.

## Verification and limits

The APK passed signature verification and installed over 1.3.0. The packaged Windows app connected to Android and opened a PC-to-phone video stream. Phone-to-PC touch worked after enabling **Allow phone touch and keyboard** on the floating Windows sharing bar, enabling **Touch and keyboard** on Android and tapping **Done**. The focused Android and Windows mirror and touch tests passed before the version update.

Smoothness still varies. One Android UI sample missed 53 of 120 rendering deadlines. The roughly 60 fps target and end-to-end input latency remain unverified. This sample does not measure video FPS. Reverse-direction performance, multi-output synchronization and the installer upgrade flow need additional device testing.
