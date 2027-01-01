using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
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
        private readonly TlsManager _tlsManager;
        private readonly ConcurrentDictionary<DeviceConnection, ScreenSession> _sessions = new();

        public string Name => "screen";
        public string PacketTypePrefix => "linkdeck.screen.";

        public event Action<DeviceConnection, string, int, int, int>? IncomingShareRequested;
        public event Action<DeviceConnection, Bitmap, int, int>? FrameReceived;
        public event Action<DeviceConnection>? ShareStopped;

        public ScreenSharePlugin(TlsManager tlsManager)
        {
            _tlsManager = tlsManager ?? throw new ArgumentNullException(nameof(tlsManager));
        }

        public Task InitializeAsync() => Task.CompletedTask;

        public static bool CanShare(DeviceConnection connection) =>
            connection.Allows(PacketTypes.ScreenShareRequest, false) && connection.Allows(PacketTypes.ScreenShareAccept, true);

        private bool Live(ScreenSession session) =>
            _sessions.TryGetValue(session.Connection, out var current) && ReferenceEquals(current, session) &&
            !session.Token.IsCancellationRequested && CanShare(session.Connection);

        private async Task WatchAccessAsync(ScreenSession session)
        {
            try
            {
                while (Live(session)) await Task.Delay(250, session.Token).ConfigureAwait(false);
                StopSession(session, false);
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
                            ReadInt(packet.Body, "sourceHeight"));
                    }
                    break;

                case PacketTypes.ScreenShareControl:
                    if (_sessions.TryGetValue(connection, out var controlSession) && Live(controlSession))
                    {
                        controlSession.PeerAllowsInput = ReadBool(packet.Body, "allowRemoteInput");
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
        public (int Port, int SourceWidth, int SourceHeight) AcceptPhoneShare(DeviceConnection connection, int sourceWidth, int sourceHeight)
        {
            if (!CanShare(connection)) throw new InvalidOperationException("Screen permissions or connection changed");
            StopShare(connection, notifyPeer: false);
            var listener = CreateListener(out var port);
            var session = new ScreenSession(connection, listener, sourceWidth, sourceHeight)
            {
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

            _ = ReceivePhoneFramesAsync(session);
            FileLogger.Info("ScreenShare", $"Accepted screen share from {connection.RemoteDeviceName} on port {port}");
            return (port, sourceWidth, sourceHeight);
        }

        /// <summary>Approve a request to mirror the PC desktop to the phone.</summary>
        public void AcceptPcShare(DeviceConnection connection, int phonePort, bool allowPhoneInput)
        {
            if (phonePort is < StreamPortMin or > StreamPortMax)
                throw new ArgumentOutOfRangeException(nameof(phonePort), "Peer supplied a screen-stream port outside the LinkDeck range");

            if (!CanShare(connection)) throw new InvalidOperationException("Screen permissions or connection changed");
            StopShare(connection, notifyPeer: false);
            var bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1280, 720);
            var session = new ScreenSession(connection, null, bounds.Width, bounds.Height)
            {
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
                    sourceWidth = bounds.Width,
                    sourceHeight = bounds.Height
                })
            }))
            {
                StopSession(session, false);
                throw new IOException("Could not deliver screen approval");
            }
            _ = SendDesktopFramesAsync(session, phonePort);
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
            if (!_sessions.TryGetValue(connection, out var session) || !Live(session) || session.Listener == null) return;
            session.LocalAllowsInput = enabled;
            session.Connection.Send(new Packet
            {
                Type = PacketTypes.ScreenShareControl,
                Body = JsonSerializer.SerializeToElement(new { allowRemoteInput = enabled })
            });
        }

        public void SendGesture(DeviceConnection connection, PointF[] normalizedPoints)
        {
            if (!_sessions.TryGetValue(connection, out var session) || !Live(session) || session.Listener == null || !CanSendInput(session) || normalizedPoints.Length == 0) return;
            var points = normalizedPoints.Take(80).Select(p => new { x = Math.Clamp(p.X, 0f, 1f), y = Math.Clamp(p.Y, 0f, 1f) }).ToArray();
            session.Connection.Send(new Packet
            {
                Type = PacketTypes.ScreenShareInput,
                Body = JsonSerializer.SerializeToElement(new { action = "gesture", points })
            });
        }

        public void SendText(DeviceConnection connection, string text)
        {
            if (!_sessions.TryGetValue(connection, out var session) || !Live(session) || session.Listener == null || !CanSendInput(session) || string.IsNullOrEmpty(text)) return;
            session.Connection.Send(new Packet
            {
                Type = PacketTypes.ScreenShareInput,
                Body = JsonSerializer.SerializeToElement(new { action = "text", text = text[..Math.Min(text.Length, 2000)] })
            });
        }

        public void SendKey(DeviceConnection connection, string key)
        {
            if (!_sessions.TryGetValue(connection, out var session) || !Live(session) || session.Listener == null || !CanSendInput(session) || string.IsNullOrWhiteSpace(key)) return;
            session.Connection.Send(new Packet
            {
                Type = PacketTypes.ScreenShareInput,
                Body = JsonSerializer.SerializeToElement(new { action = "key", key = key[..Math.Min(key.Length, 24)] })
            });
        }

        public void StopShare(DeviceConnection connection, bool notifyPeer = true)
        {
            if (_sessions.TryGetValue(connection, out var session)) StopSession(session, notifyPeer);
        }

        private void StopSession(ScreenSession session, bool notifyPeer)
        {
            if (!_sessions.TryRemove(new(session.Connection, session))) return;
            session.Cancel();
            if (notifyPeer)
                session.Connection.Send(new Packet { Type = PacketTypes.ScreenShareStop });
            ShareStopped?.Invoke(session.Connection);
            FileLogger.Info("ScreenShare", $"Stopped screen share with {session.Connection.RemoteDeviceId}");
        }

        private async Task SendDesktopFramesAsync(ScreenSession session, int phonePort)
        {
            try
            {
                var host = (session.Connection.Client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString();
                if (string.IsNullOrWhiteSpace(host)) throw new IOException("Could not determine paired phone address");
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(host, phonePort, session.Token).ConfigureAwait(false);
                using var ssl = _tlsManager.CreateSslStream(tcp.GetStream(), false, session.Connection.RemoteFingerprint);
                await _tlsManager.AuthenticateAsClientAsync(ssl, host, session.Token).ConfigureAwait(false);

                while (Live(session))
                {
                    var frame = CaptureDesktopFrame();
                    if (frame != null && Live(session))
                    {
                        await WriteFrameAsync(ssl, frame.Value.Jpeg, frame.Value.Width, frame.Value.Height, session.Token).ConfigureAwait(false);
                        session.SourceWidth = frame.Value.SourceWidth;
                        session.SourceHeight = frame.Value.SourceHeight;
                    }
                    await Task.Delay(125, session.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                FileLogger.Warning("ScreenShare", $"PC screen stream ended: {ex.Message}");
                StopSession(session, Live(session));
            }
        }

        private async Task ReceivePhoneFramesAsync(ScreenSession session)
        {
            try
            {
                using var tcp = await session.Listener!.AcceptTcpClientAsync(session.Token).ConfigureAwait(false);
                using var ssl = _tlsManager.CreateSslStream(tcp.GetStream(), false, session.Connection.RemoteFingerprint);
                await _tlsManager.AuthenticateAsServerAsync(ssl, session.Token).ConfigureAwait(false);
                while (Live(session))
                {
                    var frame = await ReadFrameAsync(ssl, session.Token).ConfigureAwait(false);
                    if (!Live(session)) return;
                    using var stream = new MemoryStream(frame.Jpeg, writable: false);
                    using var decoded = Image.FromStream(stream);
                    var ownedBitmap = new Bitmap(decoded);
                    FrameReceived?.Invoke(session.Connection, ownedBitmap, session.SourceWidth, session.SourceHeight);
                    ownedBitmap.Dispose();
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

        private static (byte[] Jpeg, int Width, int Height, int SourceWidth, int SourceHeight)? CaptureDesktopFrame()
        {
            try
            {
                var bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1280, 720);
                var ratio = Math.Min(1.0, Math.Min(1280.0 / bounds.Width, 720.0 / bounds.Height));
                var width = Math.Max(1, (int)(bounds.Width * ratio));
                var height = Math.Max(1, (int)(bounds.Height * ratio));
                using var capture = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
                using (var graphics = Graphics.FromImage(capture))
                    graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);

                using var scaled = new Bitmap(capture, new Size(width, height));
                var encoder = ImageCodecInfo.GetImageEncoders().FirstOrDefault(e => e.FormatID == ImageFormat.Jpeg.Guid);
                if (encoder == null)
                {
                    using var output = new MemoryStream();
                    scaled.Save(output, ImageFormat.Jpeg);
                    return (output.ToArray(), width, height, bounds.Width, bounds.Height);
                }

                for (long quality = 55; quality >= 25; quality -= 10)
                {
                    using var output = new MemoryStream();
                    using var parameters = new EncoderParameters(1)
                    {
                        Param = { [0] = new EncoderParameter(Encoder.Quality, quality) }
                    };
                    scaled.Save(output, encoder, parameters);
                    if (output.Length <= 180 * 1024 || quality == 25)
                        return (output.ToArray(), width, height, bounds.Width, bounds.Height);
                }
            }
            catch (Exception ex) { FileLogger.Warning("ScreenShare", $"Desktop capture failed: {ex.Message}"); }
            return null;
        }

        private static async Task WriteFrameAsync(Stream stream, byte[] jpeg, int width, int height, CancellationToken token)
        {
            var header = new byte[8];
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(0, 4), jpeg.Length);
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4, 2), (ushort)width);
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(6, 2), (ushort)height);
            await stream.WriteAsync(header, token).ConfigureAwait(false);
            await stream.WriteAsync(jpeg, token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
        }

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
            var coords = points.EnumerateArray().Take(80).Select(p => new Point(
                bounds.Left + (int)(ReadFloat(p, "x") * Math.Max(1, bounds.Width - 1)),
                bounds.Top + (int)(ReadFloat(p, "y") * Math.Max(1, bounds.Height - 1)))).ToArray();
            if (coords.Length == 0) return;
            InputSimulator.SetCursorPosition(coords[0].X, coords[0].Y);
            InputSimulator.MouseDown();
            try
            {
                foreach (var point in coords.Skip(1))
                {
                    if (!Live(session) || !CanSendInput(session) || !session.Connection.Allows(PacketTypes.ScreenShareInput, false)) break;
                    InputSimulator.SetCursorPosition(point.X, point.Y);
                    Thread.Sleep(8);
                }
            }
            finally { InputSimulator.MouseUp(); }
        }

        private static bool CanSendInput(ScreenSession session) => session.LocalAllowsInput && session.PeerAllowsInput;
        private static int ReadInt(JsonElement body, string name) => body.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : 0;
        private static bool ReadBool(JsonElement body, string name) => body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
        private static float ReadFloat(JsonElement body, string name) => body.TryGetProperty(name, out var value) && value.TryGetSingle(out var number) ? number : 0f;
        private static bool TryGetString(JsonElement body, string name, out string value)
        {
            value = body.TryGetProperty(name, out var property) ? property.GetString() ?? "" : "";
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
                _cancellation.Cancel();
                try { Listener?.Stop(); } catch { }
                _cancellation.Dispose();
            }
        }
    }
}
