# LinkDeck screen sharing

These instructions describe the local builds after 1.3.0. Install matching builds for touch in both directions, phone-to-PC typing and live sound routing. Pair once and keep both devices on the same reachable LAN. USB is only needed for developer installation or diagnostics.

## Remember a trusted pair

In the Windows pairing dialog or the phone's **Device privacy** window, enable **Allow screen sharing both ways without asking again**. Existing pairs can also choose **Remember** on the first Windows share prompt. This gives that phone ongoing access to the primary PC display while connected. The PC can receive the phone's screen without another LinkDeck dialog. Only enable this for a device you control.

In **Device privacy**, both Send and Receive for **screen** must be enabled. **Include PC system audio** is a separate choice. Clearing remembered access, disabling screen permission or forgetting the device removes automatic approval. Changing a saved grant can stop a running share. Phone and PC input permissions are independent of viewing. Leave **input** disabled for view-only devices.

## View Windows on Android

1. Open **Screen Share** for the paired PC. Optionally turn on **Play PC sound on this phone**, then tap **View PC screen**.
2. Windows shows a sharing bar. For a first-time request, choose whether to share the screen and any requested audio. If the pair already has remembered viewing access, enable sound in Windows **Device privacy** before starting.
3. For touch, find the floating **Sharing screen** window near the upper-left corner of the Windows desktop. Check **Allow phone touch and keyboard** beside **Stop sharing**. On Android tap **Controls**, turn on **Touch and keyboard**, then tap **Done** to close the dialog. The button should read **Touch on**. Tap, hold and drag directly within the image. The controls also show decoded frame rate, audio status and text input.
4. Press Android Back, choose **Stop sharing**, or close the Windows sharing bar to end the session.

### Live sound

Windows keeps playing through the selected multimedia output. LinkDeck captures that output mix using WASAPI loopback. Other apps, calls and alerts on that endpoint may be audible. The microphone is never opened by this feature. The phone uses its media output and volume. Protected content or apps using another output may be silent. During a share, open **Controls** (or **Touch on**) → **Windows output**. Choose a connected playback device. Windows changes the system default, which stays selected after the share. Apps pinned to another endpoint may need their own setting changed. Bluetooth, wired and USB devices appear when Windows exposes them as active outputs. A headphone jack that shares a speaker endpoint may have no separate entry.

### Choose speakers during a share

Enable sound before starting the share. On Android, use **Controls** while viewing Windows, or stay on **Screen Share** while sharing the phone. Choose **Both**, **Phone only** or **PC only**. The menu can also switch the Windows output when mirroring video without sound. The PC must grant Volume access for changing Windows devices or muting its output.

Playing only on the receiving device temporarily mutes the source's Windows output or Android media stream. This affects other apps on that output. LinkDeck releases its mute on return to dual playback or when the share ends. Some devices also silence the captured stream when muted. If this happens, choose **Both**. LinkDeck leaves pre-existing mutes alone.

When sharing Android with **Both** selected, increase **Delay Windows sound** in 10 ms steps if the PC plays first. The slider spans 0–500 ms. Listen to a short spoken clip and adjust until speech lines up. The delay resets each share.

A separate pinned TLS connection carries timestamped stereo PCM. A short queue bounds delay and Android skips stale blocks. Physical speakers can still produce an audible echo. The PC output is undelayed. Acoustic alignment, Bluetooth delay and long-run drift need hardware measurements.

## View Android on Windows

1. For sound, turn on **Play phone sound on PC** on Android 10 or newer. Android requires recording permission for playback capture. LinkDeck uses app playback only and never opens the microphone. Apps can block capture. Calls, DRM content, work-profile audio and some system sounds may be silent.
2. Choose **Share this phone** and approve Android's screen-capture prompt. Use the whole display for accurate touch mapping. Approve on Windows if prompted. Audio follows the shared screen in one direction per session. Phone sound never grants permission to capture Windows output.
3. Enable **Allow PC touch and drag** on the phone and **Allow PC touch on the phone** in the Windows viewer. Enable **LinkDeck Remote Input** in Android Accessibility. You can click and drag inside the viewer. Windows-to-phone typing was removed.
4. The viewer title shows frame rate and phone audio status. “Connected” can still be silent. “Received” indicates nonzero audio samples reached the Windows player. Close the viewer or stop sharing on Android to end both streams.

## Motion and touch

The local JPEG builds prioritize a fresh picture during motion. Both aim for about 60 frames per second when capture, encoding, network and playback keep up. Repeated slow or large frames reduce JPEG quality from 58 toward 40. Sustained headroom restores detail gradually. The long side remains capped at 1280 pixels. The Android viewer uses reduced color depth, so gradients can show banding.

Check the Android **Controls** panel for decoded fps and the Windows viewer title for presented fps during continuous scrolling. An unchanged Windows desktop sends a refresh about once a second. Android may stop producing frames when idle. Neither counter measures end-to-end delay.

For a quick manual check, scroll text quickly in each direction and stop abruptly. Check that the last update appears promptly and that labels remain readable. Tap the edges, then drag across the picture and into a black margin. Rotate mid-drag and confirm the contact releases. Both updated clients send the displayed frame dimensions with pointer events so obsolete coordinates can be rejected.

## Compatibility and limits

The current viewer mirrors one display. Live single-pointer movement requires both updated endpoints. Older clients use completed gestures where available and ignore optional audio fields. Black margins do not initiate a gesture. Rotation, display scaling, cancellation and disconnect recovery require live verification. Multi-finger input and hardware video transport remain open.

The paired control connection uses TCP 17160. Video and optional sound use separate temporary, mutually authenticated sockets on TCP 17251–17260. See [the benchmark record](MIRROR_BENCHMARKS.md) for the separate H.264 experiment.
