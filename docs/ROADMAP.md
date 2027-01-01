# LinkDeck roadmap

Start with [the handoff](HANDOFF.md) for the current checkout, evidence and next task. Phase IDs are checkpoints. Version numbers in earlier plans are proposals, not commitments. A feature already present in the app still needs to meet its acceptance criteria.

## 1. Pairing, permissions and session isolation

| ID and status | Depends on | Work and acceptance checks |
|---|---|---|
| 1A · Windows unit tests passed, device checks open | Existing identity and TLS handshake | Windows acts as responder. Only a local decision for the current connection, device and certificate may create trust within 60 seconds. Test unexpected acceptance, expiry, replacement, rejection and duplicate decisions. Manually pair, cancel and reconnect with the pinned phone. |
| 1B · Android unit tests passed, device checks open | 1A role contract | Bind Android outgoing acceptance and incoming approval to a single live request. Invalidate on send failure, disconnect, timeout, replacement or cancellation. 19 new cases passed. Compare codes on real devices and check cancellation, restart and lost responses on both ends. No failed attempt may persist trust. |
| 1C · implemented in 1.2.0, device checks open | 1A–B | Separate per-device Receive and Send for all 17 plugins. Preserve legacy defaults and explicit deny-all. Check the active connection, certificate and permissions at dispatch, broadcast delivery, payload transfer, screen control and unpair. 14 new unit cases passed. Verify live with two peers, revoke one mid-session and confirm the other continues. |
| 1D · implemented in 1.2.0, live checks open | 1C | Android and Windows device privacy centers show identity, advertised features, directional access and recent activity without payloads. Disconnect pauses reconnect until Resume. Revoke all preserves pairing. Forget removes local trust. 12 new tests and an offscreen Windows dialog check passed. Verify two real peers, restart and mid-session revocation. |

## 2. Reliable everyday use

| ID and status | Depends on | Work and acceptance checks |
|---|---|---|
| 2A · history, receipts and PNG in 1.3.0, hardware checks open | 1C | Keep standard Android access. Send after focus and connection readiness from the tile, notification, share sheet or app. Use Windows change events, echo suppression, sensitive-item filtering, text and image paste, delivery feedback and per-device history with expiry and clear. Test duplicates, offline send, locked phone and two PCs. No silent background reads on restricted Android versions. |
| 2B · integrity and retry-to-resume in 1.3.0 | 1C | Validate shared roots including links, bound actual byte counts, verify checksums and commit files safely. Both endpoints advertise fileResume 1. Reselecting the unchanged source reuses a checkpoint for up to 24 hours. Interrupt and resume a large file, check final hash, reject truncated or oversized data and preserve existing files on failure. |
| 2C · 1.3.0 pause/resume verified, multi-peer checks open | 1B–C | Make reconnect ownership explicit, cancel stale jobs, drain shutdown work and show connection health including latency, last contact and retry state. Simulate simultaneous connects, Wi-Fi changes, sleep and restart. One active connection per peer must survive stale disconnects. Expect one Windows alert per phone across replacements and reconnects under 20 seconds. A longer absence should rearm the alert. |
| 2D · ring controls in 1.3.0, notification lifecycle next | 1D, 2C | Improve both UIs with clear device selection, navigation, accessible controls and offline/error states. Complete Phone Link-style notifications in both directions, replies, dismissals, messages, calls/history, contacts, photo and file sharing, and find/ring/stop for either device. Check permissions, DND, offline behavior, mirrored loops and device switching using synthetic data. Ring for up to 30 seconds and stop on local dismissal, requesting session stop, disconnect or revocation. |

## 3. Interactive media, deck and shipping

| ID and status | Depends on | Work and acceptance checks |
|---|---|---|
| 3A · JPEG baseline | 1C, 2C | Bidirectional low-latency screen sharing with touch, gestures, drag, keyboard and independent view/control consent. Separate reliable key transitions from coalesced movement. Follow [mirror benchmarks](MIRROR_BENCHMARKS.md), resolve the encoder gate first, then measure both directions at 30 fps and under 80 ms on a documented LAN. Test 20 start/stop cycles, rotation, loss and revocation without stuck input. |
| 3B · planned | 1D, 2C, timed media transport | Synchronize audio playback on phone and PC together and on multiple selected devices. Add clock alignment, drift correction, output switching, per-device volume and mute. Measure skew and recovery over 30 minutes with two and three endpoints. Agree a skew target before implementation. |
| 3C · planned | 1D, 3A | Phone as webcam with camera consent, visible capture state and a Windows camera source. Verify preview in a meeting app, front/back switching, rotation, reconnect, stop and camera release. Assess Windows camera distribution requirements first. |
| 3D · planned | 1C–D, 2C | Mobile Stream Deck-style editor and runtime. Custom hotkey, app, link, text and media tiles, pages, folders, profiles and pinned tiles. Persist layouts per host. Test edits, restart, navigation, missing apps and authorized execution on the selected PC only. |
| 3E · planned | 3D, host state feeds | Add cancellable action sequences, live toggle states, sliders, app-aware profiles, OBS and meeting integrations, versioned layout import/export. Verify state after external changes and reconnect, partial sequence failure and layout round trips. Reject unsafe imports and exclude credentials. |
| 3F · isolated Windows build output in 1.3.0, signing and CI open | Each shipping slice | Establish stable Android signing and an upgrade path from the debug package, Windows signing and installer identity strategy, one version source, CI and regression coverage. Check clean install, upgrade preserving pairings, rollback, artifact hashes and version consistency before publishing under separate authorization. |

## Checkpoint rule

For each slice, add focused regression tests with the change. Keep shared packet fixtures for both languages and exercise mixed versions before changing the wire format. Record actual commands, results, device gaps and the next bounded task in the handoff. A build alone does not close a device acceptance check.
