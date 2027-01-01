# LinkDeck 1.2.0

Update both Android and Windows for the new pairing and permission checks.

- Pairing approval is tied to a live connection, the device identity and the certificate, with a 60-second deadline.
- Choose Send and Receive permissions per device for 17 features. Disabling the last feature now persists after restart.
- Open **Paired Devices → Privacy** on Android or **Settings → Devices & privacy → Privacy center** on Windows to review identity, capabilities and recent activity. The activity list keeps up to 24 groups in memory for the current connection, without packet contents.
- Disconnect pauses automatic reconnection until Resume. Revoke all preserves pairing. Forget removes local trust.
- Screen controls, phone actions and payload transfers check the owning connection and its permissions.
- Android's Quick Settings tile, notification and text sharing now open a PC picker. LinkDeck checks foreground access and the selected connection before queuing text. Sensitive-marked clipboard items are skipped.

## Upgrading

Use the APK and Windows installer under Assets. Android retains the debug-signed package `com.linkdeck.debug` with version code 9. The Windows installer includes a locally signed notification identity package. The installer itself has no commercial publisher signature. Windows notification setup is optional.

Legacy empty plugin lists retain their old all-enabled meaning for the 17 existing features. Restricted lists carry over in both directions. Review grants after updating. Older versions may treat a new empty list as unrestricted.

## Verification limits

Automated coverage includes pairing, permission persistence, session ownership and privacy controls. Live pairing, phone installation, device upgrades and mid-stream revocation still need physical-device testing. Queued text has no remote receipt yet. Clipboard history is still shared across PCs. Automatic sync can send to all permitted devices. Disable it for manual-only sharing.
