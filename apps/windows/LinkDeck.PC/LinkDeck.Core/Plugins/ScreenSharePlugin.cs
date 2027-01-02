using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Drawing;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Channels;
using System.Windows.Forms;
using LinkDeck.Core.Helpers;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Plugins
{
    /// <summary>
    /// Paired-device screen mirroring. Control packets use the normal LinkDeck channel;
    /// screen frames use a separate mutually authenticated TLS connection to keep video
    /// traffic from delaying commands and pairing heartbeats.
    /// </summary>
    public sealed class ScreenSharePlugin : IPlugin
    {
        private const int StreamPortMin = 17251;
        private const int StreamPortMax = 17260;
        private const int MaxFrameBytes = 512 * 1024;
        private readonly MirrorPointer _pointer = new(InputSimulator.SetCursorPosition, () => InputSimulator.MouseDown(), () => InputSimulator.MouseUp());
        private readonly TlsManager _tlsManager;
        private readonly ConcurrentDictionary<DeviceConnection, ScreenSession> _sessions = new();

        public string Name => "screen";
        public string PacketTypePrefix => "linkdeck.screen.";

        public event Action<DeviceConnection, string, int, int, int, ScreenAudioOffer?>? IncomingShareRequested;
        public event Action<DeviceConnection, Bitmap, int, int>? FrameReceived;
        public event Action<DeviceConnection>? ShareStopped;
        public string? PhoneSound(DeviceConnection peer) =>
            _sessions.TryGetValue(peer, out var current) ? current.SoundStatus : null;

        public ScreenSharePlugin(TlsManager tlsManager)
        {
            _tlsManager = tlsManager ?? throw new ArgumentNullException(nameof(tlsManager));
        }

        public Task InitializeAsync() => Task.CompletedTask;

        public static bool CanShare(DeviceConnection connection) =>
            connection.Allows(PacketTypes.ScreenShareRequest, false) && connection.Allows(PacketTypes.ScreenShareAccept, true);

        private bool Live(ScreenSession session) =>
            _sessions.TryGetValue(session.Connection, out var current) && ReferenceEquals(current, session) &&
            !session.Token.IsCancellationRequested && CanShare(session.Connection) && session.StillAllowed();

        private async Task WatchAccessAsync(ScreenSession session)
        {
            try
            {
                while (Live(session))
                {
                    if (session.Listener == null && session.Sound?.Route.Target == "PHONE" &&
                        !session.Connection.Allows(PacketTypes.VolumeSet, false)) session.Sound.Change(new());
                    _pointer.Check(session, Environment.TickCount64, CanSendInput(session) && session.Connection.Allows(PacketTypes.ScreenShareInput, false));
                    await Task.Delay(200, session.Token).ConfigureAwait(false);
                }
                StopSession(session, true);
            }
            catch (OperationCanceledException) { }
        }

        public Task HandlePacketAsync(DeviceConnection connection, Packet packet)
        {
            if (!CanShare(connection)) return Task.CompletedTask;
            switch (packet.Type)
            {
                case PacketTypes.ScreenShareRequest:
                    if (TryGetString(packet.Body, "direction", out var direction))
                    {
                        IncomingShareRequested?.Invoke(
                            connection,
                            direction,
                            ReadInt(packet.Body, "port"),
                            ReadInt(packet.Body, "sourceWidth"),
                            ReadInt(packet.Body, "sourceHeight"),
                            ScreenAudioOffer.Parse(ReadInt(packet.Body, "port"), ReadInt(packet.Body, "audioPort"),
                                TryGetString(packet.Body, "audioTicket", out var ticket) ? ticket : ""));
                    }
                    break;

                case PacketTypes.ScreenShareControl:
                    if (_sessions.TryGetValue(connection, out var controlSession) && Live(controlSession))
                    {
                        if (packet.Body.TryGetProperty("audioRoute", out _))
                        {
                            ChangeSound(controlSession, packet.Body);
                            break;
                        }
                        if (!packet.Body.TryGetProperty("allowRemoteInput", out _)) break;
                        controlSession.PeerAllowsInput = ReadBool(packet.Body, "allowRemoteInput");
                        if (controlSession.Listener != null)
                            controlSession.PhonePointer = controlSession.PeerAllowsInput &&
                                TryGetString(packet.Body, "pointerSession", out var key) && key.Length == 32 && key.All(Uri.IsHexDigit)
                                    ? key : null;
                        if (!controlSession.PeerAllowsInput) _pointer.Release(controlSession);
                        FileLogger.Info("ScreenShare", $"Peer input permission for {connection.RemoteDeviceId}: {controlSession.PeerAllowsInput}");
                    }
                    break;

                case PacketTypes.ScreenShareInput:
                    if (_sessions.TryGetValue(connection, out var inputSession) && inputSession.Listener == null && Live(inputSession))
                    {
                        HandleRemoteInput(inputSession, packet.Body);
                    }
                    break;

                case PacketTypes.ScreenShareStop:
                case PacketTypes.ScreenShareReject:
                    StopShare(connection, notifyPeer: false);
                    break;
            }

            return Task.CompletedTask;
        }

        /// <summary>Approve a phone-to-PC screen share, start its TLS frame listener, and show its viewer.</summary>
        public (int Port, int SourceWidth, int SourceHeight) AcceptPhoneShare(DeviceConnection connection, int sourceWidth, int sourceHeight, Func<bool> stillAllowed, ScreenAudioOffer? audio = null)
        {
            if (!CanShare(connection)) throw new InvalidOperationException("Screen permissions or connection changed");
            StopShare(connection, notifyPeer: false);
            var listener = CreateListener(out var port);
            var session = new ScreenSession(connection, listener, sourceWidth, sourceHeight)
            {
                StillAllowed = stillAllowed,
                Sound = audio == null ? null : new MirrorSound(),
                LocalAllowsInput = false
            };
            _sessions[connection] = session;
            _ = WatchAccessAsync(session);

            if (!connection.Send(new Packet
            {
                Type = PacketTypes.ScreenShareAccept,
                Body = JsonSerializer.SerializeToElement(new
                {
                    direction = "phone_to_pc",
                    audio = audio != null,
                    audioSession = audio == null ? null : session.PointerId,
                    port,
                    allowRemoteInput = false,
                    sourceWidth,
                    sourceHeight
                })
            }))
            {
                StopSession(session, false);
                throw new IOException("Could not deliver screen approval");
            }

            _ = ReceivePhoneFramesAsync(session, audio);
            FileLogger.Info("ScreenShare", $"Accepted screen share from {connection.RemoteDeviceName} on port {port}");
            return (port, sourceWidth, sourceHeight);
        }

        /// <summary>Approve a request to mirror the PC desktop to the phone.</summary>
        public void AcceptPcShare(DeviceConnection connection, int phonePort, bool allowPhoneInput, ScreenAudioOffer? audio, Func<bool> stillAllowed)
        {
            if (phonePort is < StreamPortMin or > StreamPortMax)
                throw new ArgumentOutOfRangeException(nameof(phonePort), "Peer supplied a screen-stream port outside the LinkDeck range");

            if (!CanShare(connection)) throw new InvalidOperationException("Screen permissions or connection changed");
            StopShare(connection, notifyPeer: false);
            var bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1280, 720);
            var session = new ScreenSession(connection, null, bounds.Width, bounds.Height)
            {
                StillAllowed = stillAllowed,
                Sound = audio == null ? null : new MirrorSound(),
                LocalAllowsInput = allowPhoneInput
            };
            _sessions[connection] = session;
            _ = WatchAccessAsync(session);

            if (!connection.Send(new Packet
            {
                Type = PacketTypes.ScreenShareAccept,
                Body = JsonSerializer.SerializeToElement(new
                {
                    direction = "pc_to_phone",
                    allowRemoteInput = allowPhoneInput,
                    pointerSession = session.PointerId,
                    audio = audio != null,
                    audioSession = audio == null ? null : session.PointerId,
                    sourceWidth = bounds.Width,
                    sourceHeight = bounds.Height
                })
            }))
            {
                StopSession(session, false);
                throw new IOException("Could not deliver screen approval");
            }
            _ = Task.Run(() => SendDesktopFramesAsync(session, phonePort, audio));
            FileLogger.Info("ScreenShare", $"Approved PC desktop share to {connection.RemoteDeviceName}");
        }

        public void RejectShare(DeviceConnection connection, string reason = "User declined screen sharing")
        {
            connection.Send(new Packet
            {
                Type = PacketTypes.ScreenShareReject,
                Body = JsonSerializer.SerializeToElement(new { reason })
            });
        }

        public void SetLocalInputPermission(DeviceConnection connection, bool enabled)
        {
            if (!_sessions.TryGetValue(connection, out var session) || !Live(session)) return;
            session.LocalAllowsInput = enabled;
            if (!enabled) _pointer.Release(session);
            session.Connection.Send(new Packet
            {
                Type = PacketTypes.ScreenShareControl,
                Body = JsonSerializer.SerializeToElement(new { allowRemoteInput = enabled })
            });
        }

        public string? PhonePointerSession(DeviceConnection connection) =>
            _sessions.TryGetValue(connection, out var current) && Live(current) && CanSendInput(current) ? current.PhonePointer : null;

        public bool SendPointer(DeviceConnection connection, string session, string phase, PointF point, Size frame)
        {
            if (PhonePointerSession(connection) != session) return false;
            return connection.Send(new Packet
            {
                Type = PacketTypes.ScreenShareInput,
                Body = JsonSerializer.SerializeToElement(new { action = "pointer", session, phase, x = point.X, y = point.Y, frameWidth = frame.Width, frameHeight = frame.Height })
            });
        }

        public void SendGesture(DeviceConnection connection, PointF[] normalizedPoints, int durationMs)
        {
            if (!_sessions.TryGetValue(connection, out var session) || !Live(session) || session.Listener == null || !CanSendInput(session) || normalizedPoints.Length == 0) return;
            var points = MirrorGeometry.Sample(normalizedPoints).Select(p => new { x = Math.Clamp(p.X, 0f, 1f), y = Math.Clamp(p.Y, 0f, 1f) }).ToArray();
            session.Connection.Send(new Packet
            {
                Type = PacketTypes.ScreenShareInput,
                Body = JsonSerializer.SerializeToElement(new { action = "gesture", points, durationMs = Math.Clamp(durationMs, 40, 3000) })
            });
        }

        public void StopShare(DeviceConnection connection, bool notifyPeer = true)
        {
            if (_sessions.TryGetValue(connection, out var session)) StopSession(session, notifyPeer);
        }

        private void StopSession(ScreenSession session, bool notifyPeer)
        {
            if (!_sessions.TryRemove(new(session.Connection, session))) return;
            _pointer.Release(session);
            session.Cancel();
            if (notifyPeer)
                session.Connection.Send(new Packet { Type = PacketTypes.ScreenShareStop });
            ShareStopped?.Invoke(session.Connection);
            FileLogger.Info("ScreenShare", $"Stopped screen share with {session.Connection.RemoteDeviceId}");
        }

        private static void ChangeSound(ScreenSession session, JsonElement body)
        {
            var sound = session.Sound;
            if (sound == null || !TryGetString(body, "audioSession", out var id) || id != session.PointerId ||
                !TryGetString(body, "audioRoute", out var target)) return;
            int request = ReadInt(body, "routeRequest");
            if (request <= 0) return;
            var next = MirrorRoute.Parse(target, ReadInt(body, "delayMs"), session.Listener != null,
                session.Connection.Allows(PacketTypes.VolumeSet, false));
            bool denied = next == null || !sound.Change(next);
            var result = sound.Route;
            session.Connection.Send(new Packet
            {
                Type = PacketTypes.ScreenShareControl,
                Body = JsonSerializer.SerializeToElement(new
                {
                    audioSession = id, audioRoute = result.Target, delayMs = result.DelayMs,
                    routeRequest = request, routeDenied = denied
                })
            });
        }

        private async Task RunAudioAsync(ScreenSession session, string host, ScreenAudioOffer offer)
        {
            try
            {
                using var tcp = new TcpClient { NoDelay = true };
                using var setup = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                setup.CancelAfter(TimeSpan.FromSeconds(10));
                await tcp.ConnectAsync(host, offer.Port, setup.Token).ConfigureAwait(false);
                using var ssl = _tlsManager.CreateSslStream(tcp.GetStream(), false, session.Connection.RemoteFingerprint);
                await _tlsManager.AuthenticateAsClientAsync(ssl, host, setup.Token).ConfigureAwait(false);
                if (session.Listener == null)
                    await ScreenAudio.StreamAsync(ssl, offer.Ticket, () => Live(session), session.Token, session.Sound!).ConfigureAwait(false);
                else
                    await ScreenAudio.PlayPhoneAsync(ssl, offer.Ticket, () => Live(session), message =>
                    {
                        session.SoundStatus = message;
                        FileLogger.Info("ScreenShare", message);
                    }, session.Token, session.Sound!).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { FileLogger.Warning("ScreenShare", $"Mirror audio ended ({ex.GetType().Name})"); }
            finally { session.Sound?.Detach(true); if (session.Listener != null) session.SoundStatus = "Phone audio ended"; }
        }

        private async Task SendDesktopFramesAsync(ScreenSession session, int phonePort, ScreenAudioOffer? audio)
        {
            try
            {
                var host = (session.Connection.Client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString();
                if (string.IsNullOrWhiteSpace(host)) throw new IOException("Could not determine paired phone address");
                using var tcp = new TcpClient { NoDelay = true, SendBufferSize = 128 * 1024 };
                await tcp.ConnectAsync(host, phonePort, session.Token).ConfigureAwait(false);
                using var ssl = _tlsManager.CreateSslStream(tcp.GetStream(), false, session.Connection.RemoteFingerprint);
                await _tlsManager.AuthenticateAsClientAsync(ssl, host, session.Token).ConfigureAwait(false);

                if (audio != null && Live(session)) _ = RunAudioAsync(session, host, audio);
                using var capture = new DesktopCapture();
                var pacing = new MirrorPacing();
                var changes = new DesktopChanges();
                while (Live(session))
                {
                    long started = Stopwatch.GetTimestamp();
                    var frame = capture.Next(pacing.Quality);
                    if (frame != null && Live(session) && changes.ShouldSend(frame.Value.Jpeg.Span, Environment.TickCount64))
                    {
                        await WriteFrameAsync(ssl, frame.Value.Jpeg, frame.Value.Width, frame.Value.Height, session.Token).ConfigureAwait(false);
                        session.SourceWidth = frame.Value.SourceWidth;
                        session.SourceHeight = frame.Value.SourceHeight;
                    }
                    int delay = pacing.AfterFrame((long)Stopwatch.GetElapsedTime(started).TotalMilliseconds, frame?.Jpeg.Length ?? 0);
                    if (delay > 0) await Task.Delay(delay, session.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                FileLogger.Warning("ScreenShare", $"PC screen stream ended: {ex.Message}");
                StopSession(session, Live(session));
            }
        }

        private async Task ReceivePhoneFramesAsync(ScreenSession session, ScreenAudioOffer? audio)
        {
            try
            {
                using var tcp = await session.Listener!.AcceptTcpClientAsync(session.Token).ConfigureAwait(false);
                session.Listener.Stop();
                using var ssl = _tlsManager.CreateSslStream(tcp.GetStream(), false, session.Connection.RemoteFingerprint);
                await _tlsManager.AuthenticateAsServerAsync(ssl, session.Token).ConfigureAwait(false);
                if (audio != null && Live(session) && session.Connection.Client.Client.RemoteEndPoint is IPEndPoint endpoint)
                    _ = RunAudioAsync(session, endpoint.Address.ToString(), audio);
                // Drain TLS independently of GDI decoding. Only the newest waiting JPEG is useful.
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                var frames = LatestFrames();
                async Task DecodeAsync()
                {
                    try
                    {
                        await foreach (var frame in frames.Reader.ReadAllAsync(stop.Token).ConfigureAwait(false))
                        {
                            if (!Live(session)) return;
                            using var stream = new MemoryStream(frame.Jpeg, writable: false);
                            using var decoded = Image.FromStream(stream);
                            if (decoded.Width != frame.Width || decoded.Height != frame.Height)
                                throw new InvalidDataException("Mismatched frame");
                            if (decoded is Bitmap image && Live(session))
                                FrameReceived?.Invoke(session.Connection, image, session.SourceWidth, session.SourceHeight);
                        }
                    }
                    finally { stop.Cancel(); }
                }

                var decoder = DecodeAsync();
                try
                {
                    while (Live(session) && !stop.IsCancellationRequested)
                        frames.Writer.TryWrite(await ReadFrameAsync(ssl, stop.Token).ConfigureAwait(false));
                }
                finally
                {
                    frames.Writer.TryComplete();
                    await decoder.ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                FileLogger.Warning("ScreenShare", $"Phone screen stream ended: {ex.Message}");
                StopSession(session, Live(session));
            }
        }

        private static (TcpListener Listener, int Port) CreateListener(out int port)
        {
            for (var candidate = StreamPortMin; candidate <= StreamPortMax; candidate++)
            {
                var listener = new TcpListener(IPAddress.Any, candidate);
                try
                {
                    listener.Start(1);
                    port = candidate;
                    return (listener, candidate);
                }
                catch (SocketException) { listener.Stop(); }
            }
            throw new IOException($"No free screen stream port in {StreamPortMin}-{StreamPortMax}");
        }

        private static async Task WriteFrameAsync(Stream stream, ReadOnlyMemory<byte> jpeg, int width, int height, CancellationToken token)
        {
            var header = new byte[8];
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(0, 4), jpeg.Length);
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4, 2), (ushort)width);
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(6, 2), (ushort)height);
            await stream.WriteAsync(header, token).ConfigureAwait(false);
            await stream.WriteAsync(jpeg, token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
        }

        internal static Channel<(byte[] Jpeg, int Width, int Height)> LatestFrames() =>
            Channel.CreateBounded<(byte[], int, int)>(new BoundedChannelOptions(1)
            {
                SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest
            });

        private static async Task<(byte[] Jpeg, int Width, int Height)> ReadFrameAsync(Stream stream, CancellationToken token)
        {
            var header = new byte[8];
            await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
            var length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(0, 4));
            var width = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4, 2));
            var height = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(6, 2));
            if (length <= 0 || length > MaxFrameBytes || width == 0 || height == 0 || width > 4096 || height > 4096)
                throw new InvalidDataException("Invalid screen frame header");
            var jpeg = new byte[length];
            await stream.ReadExactlyAsync(jpeg, token).ConfigureAwait(false);
            return (jpeg, width, height);
        }

        private void HandleRemoteInput(ScreenSession session, JsonElement body)
        {
            if (!CanSendInput(session) || !TryGetString(body, "action", out var action)) return;
            if (action == "pointer")
            {
                if (!TryGetString(body, "session", out var id) || id != session.PointerId ||
                    !TryGetString(body, "phase", out var phase)) return;
                float x = ReadFloat(body, "x"), y = ReadFloat(body, "y");
                if (!(x is >= 0 and <= 1 && y is >= 0 and <= 1)) return;
                var screen = Screen.PrimaryScreen?.Bounds ?? Rectangle.Empty;
                if (screen.IsEmpty) { _pointer.Release(session); return; }
                if (body.TryGetProperty("frameWidth", out _) || body.TryGetProperty("frameHeight", out _))
                {
                    var seen = new Size(ReadInt(body, "frameWidth"), ReadInt(body, "frameHeight"));
                    if (seen != DesktopCapture.FrameSize(screen.Size)) { _pointer.Release(session); return; }
                }
                var pos = new Point(screen.Left + (int)Math.Round(x * (screen.Width - 1)),
                    screen.Top + (int)Math.Round(y * (screen.Height - 1)));
                _pointer.Apply(session, phase, pos, Environment.TickCount64, () =>
                    Live(session) && CanSendInput(session) && session.Connection.Allows(PacketTypes.ScreenShareInput, false));
                return;
            }
            if (action == "text")
            {
                var text = body.TryGetProperty("text", out var value) ? value.GetString() : null;
                if (!string.IsNullOrEmpty(text)) InputSimulator.SendText(text[..Math.Min(text.Length, 2000)]);
                return;
            }
            if (action == "key")
            {
                var key = body.TryGetProperty("key", out var keyValue) ? keyValue.GetString()?.ToLowerInvariant() : null;
                if (key is "enter" or "tab" or "backspace" or "delete" or "escape" or "space" or "left" or "right" or "up" or "down")
                    InputSimulator.SendSpecialKey(key);
                return;
            }
            if (action != "gesture" || !body.TryGetProperty("points", out var points) || points.ValueKind != JsonValueKind.Array) return;

            var bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1280, 720);
            var samples = points.EnumerateArray().Take(80).ToArray();
            if (samples.Any(p => !(ReadFloat(p, "x") is >= 0 and <= 1 && ReadFloat(p, "y") is >= 0 and <= 1))) return;
            var coords = samples.Select(p => new Point(
                bounds.Left + (int)(ReadFloat(p, "x") * Math.Max(1, bounds.Width - 1)),
                bounds.Top + (int)(ReadFloat(p, "y") * Math.Max(1, bounds.Height - 1)))).ToArray();
            if (coords.Length == 0) return;
            bool Allowed() => Live(session) && CanSendInput(session) && session.Connection.Allows(PacketTypes.ScreenShareInput, false);
            _pointer.Apply(session, "down", coords[0], Environment.TickCount64, Allowed);
            try
            {
                foreach (var point in coords.Skip(1))
                {
                    if (!Live(session) || !CanSendInput(session) || !session.Connection.Allows(PacketTypes.ScreenShareInput, false)) break;
                    _pointer.Apply(session, "move", point, Environment.TickCount64, Allowed);
                    Thread.Sleep(3);
                }
            }
            finally { _pointer.Release(session); }
        }

        private static bool CanSendInput(ScreenSession session) => session.LocalAllowsInput && session.PeerAllowsInput;
        private static int ReadInt(JsonElement body, string name) => body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : 0;
        private static bool ReadBool(JsonElement body, string name) => body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
        private static float ReadFloat(JsonElement body, string name) => body.TryGetProperty(name, out var value) && value.TryGetSingle(out var number) ? number : float.NaN;
        private static bool TryGetString(JsonElement body, string name, out string value)
        {
            value = body.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() ?? "" : "";
            return !string.IsNullOrWhiteSpace(value);
        }

        public Task ShutdownAsync()
        {
            foreach (var session in _sessions.Values.ToArray()) StopSession(session, false);
            return Task.CompletedTask;
        }

        private sealed class ScreenSession
        {
            private readonly CancellationTokenSource _cancellation = new();
            private readonly CancellationToken _token;
            public DeviceConnection Connection { get; }
            public TcpListener? Listener { get; }
            public CancellationToken Token => _token;
            public int SourceWidth { get; set; }
            public int SourceHeight { get; set; }
            public volatile string? PhonePointer;
            public volatile string? SoundStatus;
            public MirrorSound? Sound { get; init; }
            public string PointerId { get; } = Guid.NewGuid().ToString("N");
            public required Func<bool> StillAllowed { get; init; }
            public volatile bool LocalAllowsInput;
            public volatile bool PeerAllowsInput;

            public ScreenSession(DeviceConnection connection, (TcpListener Listener, int Port)? listener, int sourceWidth, int sourceHeight)
            {
                Connection = connection;
                Listener = listener?.Listener;
                SourceWidth = sourceWidth;
                SourceHeight = sourceHeight;
                _token = _cancellation.Token;
            }

            public void Cancel()
            {
                Sound?.Detach(true);
                _cancellation.Cancel();
                try { Listener?.Stop(); } catch { }
                _cancellation.Dispose();
            }
        }
    }
}
