# LinkDeck Screen Sharing (1.1.0)

LinkDeck 1.1.0 supports screen mirroring in both directions between a paired Android phone and the Windows host.

## View the PC on Android

1. Install LinkDeck 1.1.0 on Windows and Android, then connect the paired devices on the same reachable LAN.
2. In Android LinkDeck, open the paired PC's **Screen Share** tile and choose **View PC screen**.
3. Approve the request in the Windows prompt.
4. To control the PC from Android, enable **Allow this phone to control the PC** in the phone viewer.

## View Android on Windows

1. In Android LinkDeck, open the paired PC's **Screen Share** tile and choose **Share this phone**.
2. Approve Android's system screen-capture prompt for that session.
3. Approve the incoming share request in Windows. The Windows viewer opens after approval.
4. To control Android from Windows, enable **Allow PC to control the phone** in the Windows viewer and **Allow the PC to control this phone** on Android.

## Remote input setup

Remote touch/drag and keyboard input are opt-in on both endpoints. Android requires enabling **LinkDeck Remote Input** in Android Accessibility settings to receive touch gestures. To receive text and common keys in Android apps, also select **LinkDeck Remote Keyboard** in system keyboard settings and focus a text field on the phone. These Android settings can be disabled at any time.

Both users must approve each screen-share request. Android requires screen-capture consent each time the phone screen is shared. Requests time out after 30 seconds if the Windows host does not respond.

## Network and scope

Frames use a separate mutually authenticated TLS stream, pinned to the existing paired-device certificate. Windows listens on TCP ports `17251–17260`; the existing LinkDeck firewall rule covers TCP `17160–17260` and UDP `17160`. If using a custom firewall rule, allow those TCP ports on the trusted local network.

The feature mirrors the phone display or the PC's primary display. It does not create a virtual or extended Windows desktop. The versioned Android APK is debug-signed and installs as `com.linkdeck.debug`.
