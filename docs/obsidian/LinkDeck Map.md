# LinkDeck — project map

> Obsidian dashboard for the LinkDeck source workspace. Open `LinkDeck.canvas` for the visual map; use the tree and links below to navigate the implementation.

## At a glance

```mermaid
flowchart LR
    Phone[Android client\nKotlin + Compose]
    Net[Local network\nDiscovery → Pair → TLS/TCP :17160]
    Host[Windows host\nTray app + .NET Core]
    Phone <--> Net <--> Host
    Phone --> PhoneUI[UI screens]
    Phone --> PhoneSvc[Foreground service + plugins]
    Host --> HostPlugins[Core plugins]
    Host --> OS[Windows APIs\nMedia / Audio / Input / Files / Power]
    PhoneSvc <--> HostPlugins
```

## Workspace tree

```text
LinkDeck
├── apps/
│   ├── android/LinkDeck.Android/               Android client
│   │   ├── app/src/main/kotlin/com/linkdeck/   UI, service, plugins, protocol
│   │   ├── gradle/                              Wrapper and dependency versions
│   │   └── settings.gradle.kts                  Android build root
│   └── windows/LinkDeck.PC/                    Windows host solution
│       ├── LinkDeck.App/                        Tray UI and settings
│       ├── LinkDeck.Core/                       Protocol, plugins, helpers
│       ├── LinkDeck.Tests/                      Protocol unit tests
│       └── LinkDeck.sln
├── packaging/windows/                           Inno Setup definition and build script
├── distribution/releases/                       Versioned APK and Windows installer
├── docs/
│   ├── SCREEN_SHARE.md                           Screen mirroring and permissions
│   ├── SESSION_WORK_2026-12-07.md               Fixes and device-validation notes
│   └── obsidian/                                 Project map, canvas, and image
└── README.md                                     Build, install, pairing, requirements
```

## Feature map

| Feature | Android entry point | Windows implementation / dependency |
|---|---|---|
| Device discovery and pairing | `protocol/`, `PairingScreen.kt`, `DeviceListScreen.kt` | `Protocol/DiscoveryManager.cs`, `PairingManager.cs`, `ConnectionManager.cs` |
| Media playback, metadata, seek | `MediaControlScreen.kt`, `plugins/MediaPlugin.kt`, `service/` | `Plugins/MediaPlugin.cs`, `Helpers/MediaSessionManager.cs` |
| Volume and mute | media UI, `plugins/VolumePlugin.kt` | `Plugins/VolumePlugin.cs`, Windows audio mixer APIs |
| Touchpad and keyboard | `TouchpadScreen.kt`, `KeyboardScreen.kt`, `plugins/InputPlugin.kt` | `Plugins/InputPlugin.cs`, Win32 input |
| Presentation | `PresentationScreen.kt` | input/command packet handling |
| Clipboard | `ClipboardScreen.kt`, `plugins/ClipboardPlugin.kt` | `Plugins/ClipboardPlugin.cs`, Windows clipboard/STA thread |
| Browse and send files | `FileBrowserScreen.kt`, `FileScreen.kt`, `protocol/FileTransferManager.kt` | `Plugins/FilePlugin.cs`, `Protocol/FileTransferManager.cs`, configured shared roots |
| PC commands and power | `CommandScreen.kt`, `PowerScreen.kt` | `Plugins/CommandPlugin.cs`, `PowerPlugin.cs`, Windows process/power APIs |
| Status and screenshot | `StatusScreen.kt`, `ScreenshotScreen.kt` | `Plugins/StatusPlugin.cs`, `ScreenshotPlugin.cs` |
| Microphone, find phone, phone features | corresponding plugin/UI and Android services | `MicPlugin.cs`, `FindPhonePlugin.cs`, `PhonePlugin.cs`, notification plugin |

## Connection and message path

1. Discovery advertises/searches for LinkDeck using mDNS with UDP fallback.
2. The Android and Windows clients establish a TCP connection on port `17160` and negotiate TLS using their device certificates.
3. Pairing exchanges device identity/fingerprints and requires user confirmation.
4. Feature plug-ins exchange typed protocol packets over the paired connection.
5. File transfer uses the file-transfer managers; browsing exposes configured Windows shared roots and accessible descendants.

## Build and install map

- Android debug build: `cd apps/android/LinkDeck.Android` → `./gradlew.bat :app:assembleDebug`.
- Windows installer build: `powershell -ExecutionPolicy Bypass -File packaging/windows/build-installer.ps1`.
- Protocol tests: `dotnet test apps/windows/LinkDeck.PC/LinkDeck.Tests/LinkDeck.Tests.csproj -c Release`.
- Current distribution artifacts are under `distribution/releases/`; Gradle's raw output uses `app-debug.apk`.

## Current validation snapshot

- Live verified: pairing/connection, two-way clipboard foreground/reopen catch-up, relative ten-second seek, volume range, Browse PC, and a file transfer with matching hashes.
- Android background clipboard sync remains constrained by Android's background access rules.
- Power actions were updated but not invoked live because shutdown/sleep actions can disrupt the host.
- This was not a complete regression of every feature or every media player.

See [[docs/SESSION_WORK_2026-12-07]] for detailed evidence and remaining checks.
