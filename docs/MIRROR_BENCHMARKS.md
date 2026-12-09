# LinkDeck Mirror Audit and Benchmarks

## Phase 0 — Architecture audit (2026-12-09)

### Current architecture

- **Windows features:** `LinkDeck.Core` exposes feature plug-ins through `IPlugin` (`Name`, packet prefix, initialize, packet handler, shutdown). `PluginManager` routes packets by prefix. `TrayApplicationContext` owns the app lifetime, managers, plug-ins, WinForms synchronization context, and installer entry point.
- **Android features:** `LinkDeckService` owns the `ConnectionManager`, plug-ins, and service coroutine scope. Compose screens observe plug-in `StateFlow`s. Screen capture uses a dedicated Android `HandlerThread` and a conflated `Channel<Image>`; screen network work runs from coroutine jobs on I/O dispatchers. Received JPEGs are decoded to `Bitmap` and published to a `StateFlow` for Compose rendering.
- **Control channel:** both sides use LinkDeck JSON packets on TLS/TCP port `17160`. Windows `DeviceConnection` has separate asynchronous reader/writer tasks and a bounded 128-packet control channel (`DropOldest`); heartbeat and packet-rate checks run in this connection layer. Video bytes currently do not use that packet channel.
- **Pairing and authentication:** the peers exchange persistent self-signed certificates, compare a six-digit confirmation code during initial pairing, and persist the peer SHA-256 certificate fingerprint. TLS 1.2/1.3 presents certificates in both directions and checks the saved fingerprint. The screen stream reuses the connected peer's pinned fingerprint for its separate TLS connection.
- **Current screen-share protocol:** packet types are `linkdeck.screen.request`, `.accept`, `.reject`, `.stop`, `.control`, and `.input`. A temporary TCP/TLS stream is opened on one of ports `17251–17260`; the listener is closed when sharing stops. Frames are an 8-byte size/width/height prefix followed by JPEG bytes, capped at 512 KiB. There is no magic/version, session token, timestamp, codec negotiation, stats, or keyframe request today.
- **Current Windows capture/display:** Windows captures only the primary display with GDI `CopyFromScreen`, scales to at most 1280x720, compresses JPEG on the CPU, and attempts a frame every 125 ms. Frames are sent one by one over TLS/TCP. Windows receiving the phone stream decodes JPEGs to bitmaps and marshals presentation to a WinForms `PictureBox` with `BeginInvoke`.
- **Current Android capture/display:** Android captures with `MediaProjection` and an `ImageReader` of three buffers. `acquireLatestImage()` feeds a conflated channel; the code rate-limits encoding to a minimum 90 ms interval, CPU-copies/scales/compresses JPEG, and sends each frame over TLS/TCP. When viewing the PC, Android decodes each JPEG to a bitmap and updates Compose state. Android requires its system MediaProjection consent for phone-to-PC sharing.
- **Current input and consent:** the control packet gates input locally and remotely. Touch samples are normalized to 0–1; Windows maps them to the primary display and injects mouse actions. Android injects through its Accessibility service and Remote Keyboard. Windows currently shows a consent dialog for both directions; Android separately requires OS screen-capture consent when sharing its own screen.
- **Build and installer:** Windows targets .NET 8 / Windows 10 build 22621, publishes a self-contained single-file x64 app, then packages a per-user installer with Inno Setup. Android uses Kotlin/JVM 17, min SDK 26, target SDK 35, and Gradle. The Android `release` build already enables R8 and resource shrinking; the currently installed APK is the debug variant. `packaging/windows/build-installer.ps1` selects the local .NET 8 SDK when `dotnet` is not on PATH.

### Design reconciliation

1. Keep control and high-rate video separate. Preserve port 17160 for pairing, heartbeat, feature traffic, and low-rate mirror control. The existing temporary TLS stream already avoids video head-of-line blocking; replace its JPEG framing with a versioned H.264 frame protocol and introduce an `ITransport` boundary without moving video onto the JSON channel.
2. Reuse certificate-pinned mutual TLS and the paired-device store. A second shared secret/Ed25519 exchange is unnecessary for this protocol and would create another trust lifecycle. Add a per-session random token in the control negotiation and bind it to the TLS session before accepting video.
3. Use the requested `linkdeck.mirror.*` namespace for the new protocol while retaining the existing `linkdeck.screen.*` path until both installed clients negotiate the new version. This avoids breaking the already deployed screen-share implementation and other features.
4. Replace GDI/JPEG with Windows Graphics Capture/D3D11 and hardware H.264 first, then software fallback. On Android, use async MediaCodec output to a `SurfaceView`; use bounded latest-frame queues and explicit stage telemetry. Retain the Android-to-PC direction while migrating it to the same transport/frame contract.
5. Separate viewing consent from remote-input consent. The latest mirror specification explicitly requires PC user consent for each share and separate control permission; this governs the conflicting earlier zero-confirmation proposal. Android's OS MediaProjection gate remains mandatory for phone capture. Do not promise silent capture or bypass platform consent.
6. The first phase is PC-only capture/encode-to-file, so it will not alter the deployed protocol or touchpad, clipboard, media, file, or power features. Each later phase must remain independently buildable and preserve both directions.

### Phase test plan

| Phase | Evidence and acceptance |
| --- | --- |
| 0 — Audit | This architecture/reconciliation/test plan; clean baseline builds and existing unit-test results. No source-code changes. |
| 1 — PC capture and encode to file | Capture 1920x1080 at 60 FPS; report capture/encode FPS, per-frame encode time, GPU/CPU utilization, encoder selected, file decode validity, and fallback behavior when the preferred hardware encoder is unavailable. Acceptance: measured encoder completion under 8 ms/frame and demonstrated fallback. |
| 2 — Transport and Android decode | Versioned control negotiation; authenticated bounded video transport; MediaCodec surface rendering. Measure stable FPS, RTT, frame drops, memory, and capture-to-display latency on the paired phone. Acceptance: 30 FPS stable, under 80 ms, 20 connect/disconnect cycles. |
| 3 — Optimize | Record per-stage timing, queue depth, drops, bitrate, memory, and end-to-end latency. Acceptance: 60 FPS and under 50 ms on the available LAN/hardware. |
| 4 — Touch control | Exercise tap, drag, multi-touch where supported, keyboard, letterboxing, monitor scaling, rotation, and viewport changes. Acceptance: clicks land at measured expected host coordinates and no control feedback loop occurs. |
| 5 — Resilience and adaptive bitrate | Simulate bandwidth/packet loss and Wi-Fi interruption; exercise sleep/wake, resolution change, encoder failure, 20 reconnect cycles, and a one-hour memory soak. Acceptance: automatic recovery and flat memory trend. |
| 6 — Security and UX | Verify consent, separate input permission, session indicator/stop, active-session-only listener binding, pinning/token rejection, and encrypted video capture. Acceptance: unpaired peers and invalid tokens cannot view/control; no plaintext frames on transport. |
| 7 — Virtual display | Explicitly excluded from this task unless separately requested. |

### Baseline build and unit-test results

| Check | Result | Notes |
| --- | --- | --- |
| Windows Release solution build | **PASS** — 0 warnings, 0 errors; 8.80 s | .NET SDK 8.0.428 via `%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe`. |
| Windows protocol unit tests | **PASS** — 23 passed, 0 failed, 0 skipped; 61 ms | Existing `LinkDeck.Tests` project. |
| Android debug APK assembly | **PASS** — 35 actionable tasks; 46 s | Android SDK printed an XML v4 compatibility warning but build succeeded. |
| Android debug unit tests | **PASS** — 18 passed, 0 failed, 0 skipped | Packet/framer, pairing-code, and reconnect-backoff tests. |
| Existing live mirror performance | **NOT MEASURED in this audit** | Existing implementation's code cadence is 8 FPS max from the PC and about 11 FPS max from the phone; those are configured limits, not observed measurements. |
| Phase 1 hardware encoder performance | **NOT TESTED at Phase 0 audit** | The WGC/H.264 benchmark had not yet been added at the time of this baseline snapshot; see the Phase 1 results below. |
| Real-device latency / 60 FPS / soak / recovery | **NOT TESTED** | Reserved for their corresponding phases and acceptance checks. |

## Phase 1 — PC capture and H.264 file benchmark (2026-12-09)

### Implementation

- Added `WgcMirrorCapture`, using Windows Graphics Capture on the primary display, a free-threaded three-buffer capture pool, D3D11 BGRA8, bounded latest-frame delivery, and a fixed-size texture pool. The benchmark supports both pooled staging readback and a GPU DXGI-surface input path to Media Foundation.
- On this Windows build, the default WGC frame cadence was throttled below the display rate. The benchmark now sets `GraphicsCaptureSession.MinUpdateInterval` to zero when the API is available. This property is supported beginning with Windows build 26100; the API is checked before use.
- Added a Media Foundation low-latency H.264 MP4 benchmark path. Hardware transforms are enabled by default; `--software` forces the software fallback. This is a diagnostic file path, not yet the live mirror transport.
- Added `tools/mirror-benchmark` with an optional moving test window for repeatable capture-cadence tests.

### Measured runs

Hardware run (5.00 s, moving window, AMD Radeon 780M; Media Foundation low-latency and disable-throttling attributes enabled):

| Metric | Result |
| --- | --- |
| Display / encoded output | 1920×1080; 301 frames; 60/1 FPS; H.264; ffmpeg decoded the complete file without errors. |
| WGC callbacks | 444 callbacks (88.7 callbacks/s); 322 frames read; 301 submitted; 21 pacing drops; 122 capture-pool/latest-frame drops. Callback rate is not the encoded output rate. |
| Capture copy | Mean 1.58 ms; p95 1.70 ms. |
| Sink-writer submission | Mean 0.12 ms; p95 0.03 ms for `WriteSample`. This is call/submission time, not hardware encoder completion time. |
| Capture-to-encoder output | 279 samples observed during the run; mean 25.98 ms; p95 34.14 ms. Computed by correlating the WGC QPC capture timestamp with the most recent H.264 sample timestamp reported at Media Foundation `ProcessOutput`. It includes staging readback and sink-writer queueing, so it is a pipeline-lag measurement, not the encoder's isolated compute duration. |
| Encoder selection | Hardware Media Foundation transform detected via its hardware URL attribute; friendly name and MFT CLSID were not exposed. `f79eac7d-e545-4387-bdee-d647d7bde42a` is the video-encoder category GUID, not the encoder CLSID. |
| CPU / GPU | Separate instrumented repeat: process averaged 6.95% CPU normalized over 16 logical processors. Video Codec 0 averaged 6.85%, max 9.86% (four available samples). GPU counter polling increased capture-copy and output lag; those latency values are not mixed into the uninstrumented hardware run above. |
| File | 15,270,040 bytes; 1920×1080 H.264, 301 frames at 60/1 FPS. |

Software fallback run (5.00 s, moving window):

| Metric | Result |
| --- | --- |
| Display / encoded output | 1920×1080; 301 frames; 60/1 FPS; H.264; ffmpeg decoded the complete file without errors. |
| WGC callbacks | 325 callbacks (64.9 callbacks/s); 318 frames read; 301 submitted; 17 pacing drops; 7 capture-pool/latest-frame drops. |
| Capture copy | Mean 1.67 ms; p95 1.90 ms. |
| Sink-writer submission | Mean 0.02 ms; p95 0.03 ms for `WriteSample`; not an encoder-completion measurement. |
| Capture-to-encoder output | 300 samples observed during the run; mean 16.23 ms; p95 27.50 ms using the same timestamp correlation. |
| Encoder selection | Hardware transform not detected; software was explicitly forced. The active MFT did not expose a friendly name. |
| File | 1,647,545 bytes; 1920×1080 H.264, 301 frames at 60/1 FPS. |

Repeat run on the same host (2026-12-09, animated test window; hardware selected by default):

| Metric | Hardware MFT | Forced software |
| --- | ---: | ---: |
| Duration / output | 5.02 s; 1920×1080; 301 frames; 60/1 FPS | 5.01 s; 1920×1080; 301 frames; 60/1 FPS |
| WGC callbacks | 555 (110.6/s) | 401 (80.0/s) |
| Frames read / submitted | 405 / 301 | 390 / 301 |
| Pacing / capture-pool drops | 104 / 149 | 89 / 11 |
| Capture copy mean / p95 | 2.03 / 3.17 ms | 2.02 / 3.08 ms |
| `WriteSample` submission mean / p95 | 0.14 / 0.06 ms | 0.03 / 0.05 ms |
| Capture-to-encoder-output mean / p95 | 29.28 / 41.44 ms (273 samples) | 17.35 / 30.02 ms (300 samples) |
| Encoder | Hardware MFT; friendly name and CLSID not exposed; category GUID `f79eac7d-e545-4387-bdee-d647d7bde42a` | Hardware MFT not detected; software explicitly forced |
| File size | 15,149,753 bytes | 1,793,506 bytes |
| Decode check | **PASS** — ffprobe counted 301 H.264 frames; ffmpeg decoded to null without errors | **PASS** — ffprobe counted 301 H.264 frames; ffmpeg decoded to null without errors |

Profiled repeat after setting `MF_LOW_LATENCY=1` on the sink-writer transforms (2026-12-09):

| Metric | Hardware MFT | Forced software |
| --- | ---: | ---: |
| Output | 1920×1080 H.264; 301 frames at 60/1 FPS; 5.00 s run | 1920×1080 H.264; 301 frames at 60/1 FPS; 5.01 s run |
| Capture callbacks / frames read / submitted | 1,089 (217.6/s) / 736 / 301 | 771 (154.0/s) / 730 / 301 |
| Capture copy mean / p95 | 2.12 / 3.32 ms | 3.26 / 5.46 ms |
| Sample preparation and CPU upload mean / p95 | 1.54 / 2.73 ms | 2.83 / 4.86 ms |
| Per-frame CPU benchmark processing mean / p95 | 1.60 / 2.80 ms | 2.90 / 4.96 ms |
| `WriteSample` mean / p95 | 0.03 / 0.07 ms | 0.04 / 0.07 ms |
| Statistics poll mean / p95 | 0.01 / 0.03 ms | 0.02 / 0.03 ms |
| WriteSample-entry to encoded-output mean / p95 | 22.71 / 34.86 ms (268 observed samples) | 16.85 / 21.56 ms (297 observed samples) |
| Capture-to-encoded-output mean / p95 | 23.69 / 38.17 ms (268 observed samples) | 23.58 / 32.46 ms (297 observed samples) |
| Encoder selection | Hardware MFT; CLSID unavailable; video-encoder category GUID `f79eac7d-e545-4387-bdee-d647d7bde42a`; transform and video processor both reported `MF_LOW_LATENCY=1` | Hardware MFT not detected; software explicitly forced |
| Decode check | **PASS** — ffprobe counted 301 frames; ffmpeg decoded without errors | **PASS** — ffprobe counted 301 frames; ffmpeg decoded without errors |

GPU-native repeat after correcting DXGI surface initialization (2026-12-09; AMD Radeon 780M; `--gpu-input --pattern`):

| Metric | Result |
| --- | --- |
| Output | 1920×1080 H.264; 301 frames at 60/1 FPS; 5.01 s run; 15,235,655 bytes |
| Capture callbacks / frames read / submitted | 795 (158.8/s) / 584 / 301 |
| WGC GPU-to-GPU copy mean / p95 | 0.05 / 0.08 ms |
| Sample preparation mean / p95 | 0.04 / 0.07 ms |
| `WriteSample` mean / p95 | 0.03 / 0.05 ms |
| WriteSample-entry to encoded-output mean / p95 | 17.95 / 33.68 ms (283 observed samples) |
| Capture-to-encoded-output mean / p95 | 14.60 / 31.38 ms (283 observed samples) |
| Low-latency settings | Sink writer / transform `MF_LOW_LATENCY=1`; hardware transform `CODECAPI_AVLowLatencyMode=TRUE`, HRESULT `0x00000000` |
| Input / encoder | GPU DXGI surface / hardware video-encoder MFT; CLSID unavailable. `f79eac7d-e545-4387-bdee-d647d7bde42a` is the category GUID, not the MFT CLSID. |
| Decode check | **PASS** — ffprobe counted 301 frames; ffmpeg decoded without errors |

The prior GPU attempt returned `E_INVALIDARG` on `WriteSample`: `MFCreateDXGISurfaceBuffer` created an `IMF2DBuffer` with current length zero. The benchmark now sets it to `IMF2DBuffer.ContiguousLength` before adding it to the sample. Microsoft defines the DXGI surface buffer API [here](https://learn.microsoft.com/en-us/windows/win32/api/mfapi/nf-mfapi-mfcreatedxgisurfacebuffer); the H.264 test file then decoded successfully. The codec low-latency property is documented [here](https://learn.microsoft.com/en-us/windows/win32/medfound/codecapi-avlowlatencymode).

### Adapter-specific repeats (2026-12-09)

The benchmark now reports the D3D11 capture adapter and can select a DXGI adapter by index. Adapter index 0 resolves to the AMD Radeon 780M; index 1 resolves to the NVIDIA GeForce RTX 5050 Laptop GPU on this machine.

| Run | Capture/encoder adapter and input | Encoded output | Encoder input-to-output completion | Capture-to-output | Decode |
| --- | --- | --- | ---: | ---: | --- |
| Default adapter, GPU surface | AMD Radeon 780M | 1920×1080 H.264, 301 frames at 60 FPS; 5.01 s | 16.73 / 27.23 ms mean/p95 | 13.55 / 24.13 ms mean/p95 | **PASS**, ffprobe and ffmpeg |
| Adapter 0, GPU surface | AMD Radeon 780M | 1920×1080 H.264, 301 frames at 60 FPS; 5.00 s | 16.81 / 21.54 ms mean/p95 | 13.56 / 18.09 ms mean/p95 | **PASS**, ffprobe and ffmpeg |
| Adapter 1, CPU staging | NVIDIA GeForce RTX 5050 Laptop GPU | 1920×1080 H.264, 301 frames at 60 FPS; 5.01 s | 16.81 / 21.90 ms mean/p95 | 19.14 / 24.52 ms mean/p95 | **PASS**, ffprobe and ffmpeg |
| Adapter 1, GPU surface | NVIDIA GeForce RTX 5050 Laptop GPU | No output file completed | `WriteSample` failed with `E_INVALIDARG` | Not measured | **FAIL** |

The NVIDIA GPU-surface attempt selected a hardware transform whose friendly name was `Microsoft AVC DX12 Encoder HMFT`, but submission failed at `WriteSample`; that path is not validated. The NVIDIA CPU-staging run produced a valid file but did not meet the 8 ms target.

`IMFSinkWriterEx::GetTransformForStream` returns the transform *category* GUID as its third output parameter. Earlier notes incorrectly labeled the returned video-encoder category GUID as the encoder CLSID. The benchmark now reads `MFT_TRANSFORM_CLSID_Attribute` when the transform exposes it; in these runs, the instantiated MFT did not expose that attribute, so the CLSID is reported as unavailable. See Microsoft's [GetTransformForStream parameter definition](https://learn.microsoft.com/en-us/windows/win32/api/mfreadwrite/nf-mfreadwrite-imfsinkwriterex-gettransformforstream) and [MFT_TRANSFORM_CLSID_Attribute](https://learn.microsoft.com/en-us/windows/win32/medfound/mft-transform-clsid-attribute).

### Gate result and limits

- **Capture, hardware H.264 output, valid file, hardware utilization, and forced software fallback: demonstrated on this PC.**
- **Strict under-8-ms encoder completion acceptance: not met at the sink-writer input/output boundary.** CPU input measured 22.71 ms mean / 34.86 ms p95 in the profiled run; GPU-surface input measured 17.95 ms mean / 33.68 ms p95 in the latest run. These boundaries include sink-writer/MFT queueing, but exclude WGC delivery and CPU readback; they are encode-stage completion measures, not isolated MFT compute time. GPU input removed the readback and reduced CPU sample preparation, but did not meet the 8-ms completion target. `WriteSample` submission itself is only 0.03/0.05 ms for the GPU run. Both `MF_LOW_LATENCY` and `CODECAPI_AVLowLatencyMode` were set successfully on the hardware transform; this still did not bring encode-stage completion below 8 ms. An initialized native sink-writer statistics call works; the generated Vortice convenience wrapper returned `E_INVALIDARG` because it left the required structure-size field unset. Microsoft documents the encoded timestamp statistic [here](https://learn.microsoft.com/en-us/windows/win32/api/mfreadwrite/ns-mfreadwrite-mf_sink_writer_statistics). The hardware transform name is also unavailable from this MFT.
- The AMD GPU-surface input path is proven to produce a valid H.264 file: WGC copies to a bounded D3D11 texture pool, `MFCreateDXGISurfaceBuffer` wraps those GPU-backed textures, and the sink writer receives a reset DXGI device manager. This path still exceeds the 8 ms output-completion target. The equivalent NVIDIA GPU-surface path fails `WriteSample` with `E_INVALIDARG`; its CPU-staging path works but remains over the latency limit.
- Therefore Phase 1 is **partially validated, acceptance gate still open**. The available pipeline-lag measurement exceeds the 8-ms target, while isolated MFT execution time is still unknown. Per the staged plan, do not start Phase 2 transport/Android decode until the under-8-ms encoder requirement is met and demonstrated or the acceptance criterion is explicitly revised.

### Reproducing the benchmark

```powershell
dotnet run --project tools/mirror-benchmark/LinkDeck.MirrorBenchmark.csproj -c Release -- --output "$env:TEMP\linkdeck-hardware.mp4" --seconds 5 --fps 60 --pattern
dotnet run --project tools/mirror-benchmark/LinkDeck.MirrorBenchmark.csproj -c Release -- --output "$env:TEMP\linkdeck-software.mp4" --seconds 5 --fps 60 --software --pattern
```

## Phase result ledger

| Phase | Status | Evidence |
| --- | --- | --- |
| 0 — Architecture audit | Complete | Architecture and baseline results above. |
| 1 — PC capture and H.264 file benchmark | **Partially validated; acceptance gate open** | AMD GPU input and NVIDIA CPU-staging paths produced valid 1080p60 301-frame H.264 files. Their latest encode-stage completion means were 16.73 ms and 16.81 ms; neither meets the 8-ms requirement. NVIDIA GPU-surface submission failed. Do not start Phase 2. |
| 2–6 | Not started | Held by the Phase 1 gate in the supplied plan. |

Do not interpret configured cadence, a successful build, output FPS, or a fast `WriteSample` return as end-to-end capture-to-display latency or measured hardware encoder completion time.
