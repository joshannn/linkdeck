using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using LinkDeck.Core.Logging;

namespace LinkDeck.Core.Protocol
{
    public enum DeviceConnectionState
    {
        Connecting,
        Connected,
        Paired,
        Disconnected
    }

    /// <summary>
    /// Represents an active, authenticated bidirectional TLS connection with a single device.
    /// Manages async reader/writer channels, rate limiting, and 10s ping/25s timeout heartbeat.
    /// </summary>
    public class DeviceConnection : IDisposable, IPairingPeer
    {
        private readonly TcpClient _tcpClient;
        private readonly SslStream _sslStream;
        private readonly PacketFramer _framer;
        private readonly Channel<Packet> _sendChannel = Channel.CreateBounded<Packet>(new BoundedChannelOptions(128)
        {
            FullMode = BoundedChannelFullMode.DropOldest
        });

        private readonly CancellationTokenSource _cts = new();
        internal ConnectionPriority Priority { get; private set; }
        private readonly System.Timers.Timer _heartbeatTimer;

        private long _lastReceivedTimeMs = Environment.TickCount64;
        public long LastContactMs => Math.Max(0, Environment.TickCount64 - Interlocked.Read(ref _lastReceivedTimeMs));
        private readonly ConcurrentQueue<long> _rateWindow = new();
        private int _isDisposed = 0;

        internal object SessionToken { get; } = new();
        public SessionActivity Activity { get; } = new();
        public System.Collections.Generic.IReadOnlySet<string>? Capabilities { get; internal set; }
        public string? RemoteDeviceId { get; private set; }
        public string? RemoteDeviceName { get; private set; }
        public string? RemoteFingerprint { get; }
        public bool IsIncoming { get; }
        private int _state = (int)DeviceConnectionState.Connected;
        public DeviceConnectionState State => (DeviceConnectionState)Volatile.Read(ref _state);
        public long RoundTripTimeMs { get; private set; }
        public TcpClient Client => _tcpClient;
        public Socket Socket => _tcpClient.Client;
        internal System.Net.IPEndPoint RemoteEndpoint { get; }
        public SslStream Stream => _sslStream;

        public event Action<DeviceConnection, Packet>? PacketReceived;
        public event Action<DeviceConnection, string>? Disconnected;

        private readonly Func<DeviceConnection, string, bool, bool> _authorize;
        internal DeviceConnection(TcpClient tcpClient, SslStream sslStream, bool isIncoming,
            Func<DeviceConnection, string, bool, bool> authorize)
        {
            _tcpClient = tcpClient ?? throw new ArgumentNullException(nameof(tcpClient));
            _sslStream = sslStream ?? throw new ArgumentNullException(nameof(sslStream));
            RemoteEndpoint = (System.Net.IPEndPoint)tcpClient.Client.RemoteEndPoint!;
            IsIncoming = isIncoming;
            _authorize = authorize;
            _framer = new PacketFramer(_sslStream);

            RemoteFingerprint = TlsManager.GetRemoteCertificateFingerprint(sslStream);

            _heartbeatTimer = new System.Timers.Timer(Packet.HeartbeatIntervalMs)
            {
                AutoReset = true
            };
            _heartbeatTimer.Elapsed += (s, e) => OnHeartbeatTick();
        }

        internal void Start(Packet identity)
        {
            // Subscribe and queue our identity before a fast peer can reply or disconnect.
            var client = IsIncoming ? RemoteEndpoint : Socket.LocalEndPoint;
            Priority = new(IsIncoming, identity.Id, ((System.Net.IPEndPoint)client!).Port);
            Send(identity);
            _heartbeatTimer.Start();
            _ = Task.Run(WriterLoopAsync);
            _ = Task.Run(ReaderLoopAsync);
        }

        internal bool SupportsResume { get; private set; }

        internal void ObserveIdentity(Packet packet)
        {
            SupportsResume = packet.Body.TryGetProperty("fileResume", out var value) &&
                value.ValueKind == System.Text.Json.JsonValueKind.Number && value.TryGetInt32(out var version) && version == 1;
            if (IsIncoming) Priority = Priority with { ClientTime = packet.Id };
        }

        public void SetIdentity(string deviceId, string deviceName)
        {
            RemoteDeviceId = deviceId;
            RemoteDeviceName = deviceName;
        }

        internal bool TrySetPaired(string deviceId, string deviceName)
        {
            RemoteDeviceId = deviceId;
            RemoteDeviceName = deviceName;
            return Interlocked.CompareExchange(ref _state, (int)DeviceConnectionState.Paired,
                (int)DeviceConnectionState.Connected) == (int)DeviceConnectionState.Connected;
        }

        /// <summary>
        /// Enqueues a packet to be sent asynchronously over TLS.
        /// Thread-safe and non-blocking.
        /// </summary>
        public bool Send(Packet packet)
        {
            if (_isDisposed == 1 || State == DeviceConnectionState.Disconnected) return false;
            if (!CanSend(packet.Type))
            {
                Activity.Record(packet.Type, true, false);
                return false;
            }
            return _sendChannel.Writer.TryWrite(packet);
        }

        internal bool Allows(string type, bool sending) => _isDisposed == 0 &&
            State == DeviceConnectionState.Paired && _authorize(this, type, sending);

        private bool CanSend(string type) => FeatureAccess.Transport(type) || Allows(type, sending: true);

        private async Task ReaderLoopAsync()
        {
            try
            {
                while (!_cts.Token.IsCancellationRequested)
                {
                    var packet = await _framer.ReadPacketAsync(_cts.Token).ConfigureAwait(false);
                    if (packet == null)
                    {
                        // EOF
                        break;
                    }

                    Interlocked.Exchange(ref _lastReceivedTimeMs, Environment.TickCount64);

                    if (IsRateLimited())
                    {
                        FileLogger.Warning("DeviceConnection", $"Dropping packet {packet.Type}: exceeded rate limit of {Packet.MaxPacketsPerSecond} pkts/sec");
                        continue;
                    }

                    // Handle heartbeat internally
                    if (packet.Type == PacketTypes.HeartbeatPing)
                    {
                        long origTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        if (packet.Body.TryGetProperty("timestamp", out var tsProp) && tsProp.TryGetInt64(out var tsVal))
                        {
                            origTime = tsVal;
                        }
                        Send(Packet.Pong(origTime));
                    }
                    else if (packet.Type == PacketTypes.HeartbeatPong)
                    {
                        if (packet.Body.TryGetProperty("timestamp", out var tsProp) && tsProp.TryGetInt64(out var tsVal))
                        {
                            RoundTripTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - tsVal;
                            FileLogger.Debug("DeviceConnection", $"Heartbeat pong from {RemoteDeviceId}, RTT: {RoundTripTimeMs}ms");
                        }
                    }
                    else
                    {
                        PacketReceived?.Invoke(this, packet);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Normal cancellation
            }
            catch (Exception ex)
            {
                FileLogger.Warning("DeviceConnection", $"Reader terminated with error: {ex.Message}");
            }
            finally
            {
                CloseInternal("Remote connection closed or error encountered");
            }
        }

        private async Task WriterLoopAsync()
        {
            try
            {
                while (await _sendChannel.Reader.WaitToReadAsync(_cts.Token).ConfigureAwait(false))
                {
                    while (_sendChannel.Reader.TryRead(out var packet))
                    {
                        bool allowed = CanSend(packet.Type);
                        if (allowed) await _framer.WritePacketAsync(packet, _cts.Token).ConfigureAwait(false);
                        Activity.Record(packet.Type, true, allowed);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Normal cancellation
            }
            catch (Exception ex)
            {
                FileLogger.Warning("DeviceConnection", $"Writer terminated with error: {ex.Message}");
                CloseInternal("Writer stream error");
            }
        }

        private void OnHeartbeatTick()
        {
            if (_isDisposed == 1) return;

            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long elapsed = LastContactMs;

            if (elapsed > Packet.HeartbeatTimeoutMs)
            {
                FileLogger.Warning("DeviceConnection", $"Heartbeat timeout ({elapsed}ms > {Packet.HeartbeatTimeoutMs}ms) for device: {RemoteDeviceId}");
                CloseInternal("Heartbeat timeout");
                return;
            }

            Send(Packet.Ping(now));
        }

        private bool IsRateLimited()
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _rateWindow.Enqueue(now);
            long cutoff = now - 1000L;

            while (_rateWindow.TryPeek(out var oldest) && oldest < cutoff)
            {
                _rateWindow.TryDequeue(out _);
            }

            return _rateWindow.Count > Packet.MaxPacketsPerSecond;
        }

        public void Close(string reason = "Explicit close requested")
        {
            CloseInternal(reason);
        }

        private void CloseInternal(string reason)
        {
            if (Interlocked.CompareExchange(ref _isDisposed, 1, 0) == 0)
            {
                Interlocked.Exchange(ref _state, (int)DeviceConnectionState.Disconnected);
                Activity.Clear();
                FileLogger.Info("DeviceConnection", $"Closing connection ({reason}) with {RemoteDeviceId ?? "unknown"}");

                _heartbeatTimer.Stop();
                _heartbeatTimer.Dispose();

                _cts.Cancel();
                _sendChannel.Writer.TryComplete();

                try { _sslStream.Dispose(); } catch { }
                try { _tcpClient.Close(); } catch { }
                _cts.Dispose();

                Disconnected?.Invoke(this, reason);
            }
        }

        public void Dispose()
        {
            Close("Disposed");
            GC.SuppressFinalize(this);
        }
    }
}
