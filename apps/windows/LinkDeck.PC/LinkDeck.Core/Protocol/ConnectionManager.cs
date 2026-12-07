using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using LinkDeck.Core.Config;
using LinkDeck.Core.Logging;
using Microsoft.Win32;

namespace LinkDeck.Core.Protocol
{
    /// <summary>
    /// Central connection coordinator for Windows PC:
    /// - TCP server listener on port 17160 with subnet filtering and TLS mutual authentication
    /// - Outgoing connections to paired or discovered devices
    /// - Auto-reconnect with exponential backoff (1s - 30s)
    /// - Instant retry on network changes and PC power resume events
    /// - Packet routing and certificate pinning verification
    /// </summary>
    public class ConnectionManager : IDisposable
    {
        private readonly TlsManager _tlsManager;
        private readonly PairingManager _pairingManager;
        private readonly AppSettings _appSettings;
        private readonly ConcurrentDictionary<string, DeviceConnection> _connections = new();
        private readonly ConcurrentDictionary<string, DeviceConnection> _pendingConnections = new();
        private readonly ConcurrentDictionary<string, byte> _connectingHosts = new();
        private readonly ConcurrentDictionary<string, long> _backoffDelays = new();
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _reconnectCts = new();
        private readonly ConcurrentDictionary<string, string> _knownHosts = new();

        private TcpListener? _listener;
        private CancellationTokenSource? _serverCts;
        private Task? _acceptTask;

        public event Action<DeviceConnection, Packet>? PacketReceived;
        public event Action<DeviceConnection>? DeviceConnected;
        public event Action<DeviceConnection, string>? DeviceDisconnected;

        public ConnectionManager(
            TlsManager tlsManager,
            PairingManager pairingManager,
            AppSettings appSettings)
        {
            _tlsManager = tlsManager ?? throw new ArgumentNullException(nameof(tlsManager));
            _pairingManager = pairingManager ?? throw new ArgumentNullException(nameof(pairingManager));
            _appSettings = appSettings ?? throw new ArgumentNullException(nameof(appSettings));

            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }

        public IReadOnlyDictionary<string, DeviceConnection> GetActiveConnections() => _connections;

        public void Start()
        {
            _serverCts = new CancellationTokenSource();
            _listener = new TcpListener(IPAddress.Any, Packet.TcpPort);
            _listener.Start();
            _acceptTask = Task.Run(AcceptLoopAsync);
            FileLogger.Info("ConnectionManager", $"TCP TLS server started on port {Packet.TcpPort}");
        }

        public void Stop()
        {
            _serverCts?.Cancel();
            try { _listener?.Stop(); } catch { }
            _listener = null;

            foreach (var cts in _reconnectCts.Values)
            {
                cts.Cancel();
                cts.Dispose();
            }
            _reconnectCts.Clear();

            foreach (var conn in _connections.Values)
            {
                conn.Close("Server stopping");
            }
            _connections.Clear();

            foreach (var conn in _pendingConnections.Values)
            {
                conn.Close("Server stopping");
            }
            _pendingConnections.Clear();

            FileLogger.Info("ConnectionManager", "Connection manager stopped");
        }

        private async Task AcceptLoopAsync()
        {
            var token = _serverCts?.Token ?? CancellationToken.None;

            while (!token.IsCancellationRequested && _listener != null)
            {
                try
                {
                    var tcpClient = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                    var remoteIp = ((IPEndPoint)tcpClient.Client.RemoteEndPoint!).Address;

                    if (!SubnetValidator.IsLocalSubnet(remoteIp, allowLoopback: true))
                    {
                        FileLogger.Warning("ConnectionManager", $"Rejecting connection from non-local IP: {remoteIp}");
                        tcpClient.Close();
                        continue;
                    }

                    _ = Task.Run(() => HandleIncomingClientAsync(tcpClient, token), token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (!token.IsCancellationRequested)
                    {
                        FileLogger.Error("ConnectionManager", "Accept loop error", ex);
                        await Task.Delay(1000, token).ConfigureAwait(false);
                    }
                }
            }
        }

        private async Task HandleIncomingClientAsync(TcpClient tcpClient, CancellationToken cancellationToken)
        {
            try
            {
                var sslStream = _tlsManager.CreateSslStream(tcpClient.GetStream(), false);
                await _tlsManager.AuthenticateAsServerAsync(sslStream, cancellationToken).ConfigureAwait(false);

                var conn = new DeviceConnection(tcpClient, sslStream, isIncoming: true);
                conn.PacketReceived += OnConnectionPacketReceived;
                conn.Disconnected += OnConnectionDisconnected;

                // Send identity packet immediately
                conn.Send(Packet.Identity(
                    _appSettings.Data.DeviceId,
                    _appSettings.Data.DeviceName,
                    "desktop",
                    Packet.TcpPort,
                    _appSettings.Data.EnabledPlugins
                ));
            }
            catch (Exception ex)
            {
                FileLogger.Warning("ConnectionManager", $"Incoming TLS handshake failed: {ex.Message}");
                tcpClient.Close();
            }
        }

        public async Task ConnectToDeviceAsync(string host, int port = Packet.TcpPort, string? expectedFingerprint = null, CancellationToken cancellationToken = default)
        {
            if (!_connectingHosts.TryAdd(host, 1))
            {
                return;
            }

            try
            {
                FileLogger.Info("ConnectionManager", $"Connecting to remote device at {host}:{port}");
                var tcpClient = new TcpClient();
                await tcpClient.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);

                var sslStream = _tlsManager.CreateSslStream(tcpClient.GetStream(), false, expectedFingerprint);
                await _tlsManager.AuthenticateAsClientAsync(sslStream, host, cancellationToken).ConfigureAwait(false);

                var conn = new DeviceConnection(tcpClient, sslStream, isIncoming: false);
                conn.PacketReceived += OnConnectionPacketReceived;
                conn.Disconnected += OnConnectionDisconnected;

                // Send identity packet immediately
                conn.Send(Packet.Identity(
                    _appSettings.Data.DeviceId,
                    _appSettings.Data.DeviceName,
                    "desktop",
                    Packet.TcpPort,
                    _appSettings.Data.EnabledPlugins
                ));
            }
            catch (Exception ex)
            {
                FileLogger.Warning("ConnectionManager", $"Failed to connect to {host}:{port}: {ex.Message}");
            }
            finally
            {
                _connectingHosts.TryRemove(host, out _);
            }
        }

        public bool AcceptPairing(string deviceId, string deviceName)
        {
            if (!_pendingConnections.TryRemove(deviceId, out var conn))
            {
                return false;
            }

            var remoteFp = conn.RemoteFingerprint;
            if (string.IsNullOrEmpty(remoteFp))
            {
                conn.Close("Missing certificate fingerprint");
                return false;
            }

            _pairingManager.ConfirmPairing(deviceId, deviceName, remoteFp);
            conn.SetPaired(deviceId, deviceName);
            _connections[deviceId] = conn;
            conn.Send(Packet.PairAccept());
            ResetBackoff(deviceId);
            DeviceConnected?.Invoke(conn);
            return true;
        }

        public void RejectPairing(string deviceId, string reason = "User rejected pairing")
        {
            if (_pendingConnections.TryRemove(deviceId, out var conn))
            {
                conn.Send(Packet.PairReject(reason));
                conn.Close(reason);
            }
            _pairingManager.RejectPairing(reason);
        }

        private void OnConnectionPacketReceived(DeviceConnection connection, Packet packet)
        {
            switch (packet.Type)
            {
                case PacketTypes.Identity:
                    HandleIdentityPacket(connection, packet);
                    break;

                case PacketTypes.PairRequest:
                    HandlePairRequestPacket(connection, packet);
                    break;

                case PacketTypes.PairAccept:
                    HandlePairAcceptPacket(connection);
                    break;

                case PacketTypes.PairReject:
                    var reason = packet.Body.TryGetProperty("reason", out var rProp) ? rProp.GetString() ?? "Rejected" : "Rejected";
                    _pairingManager.RejectPairing(reason);
                    connection.Close($"Pairing rejected: {reason}");
                    break;

                case PacketTypes.PairUnpair:
                    if (connection.RemoteDeviceId != null)
                    {
                        _pairingManager.Unpair(connection.RemoteDeviceId);
                        connection.Close("Unpaired by phone");
                    }
                    break;

                default:
                    // Enforce security: Reject packets from unpaired devices
                    if (connection.RemoteDeviceId == null || !_pairingManager.IsPaired(connection.RemoteDeviceId))
                    {
                        FileLogger.Warning("ConnectionManager", $"Rejecting packet {packet.Type} from unpaired connection");
                        return;
                    }

                    PacketReceived?.Invoke(connection, packet);
                    break;
            }
        }

        private void HandleIdentityPacket(DeviceConnection connection, Packet packet)
        {
            var body = packet.Body;
            if (!body.TryGetProperty("deviceId", out var idProp)) return;

            var devId = idProp.GetString();
            if (string.IsNullOrEmpty(devId)) return;

            var devName = body.TryGetProperty("deviceName", out var nameProp) ? nameProp.GetString() ?? "Phone" : "Phone";
            var remoteFp = connection.RemoteFingerprint;
            if (remoteFp == null) return;

            if (connection.Socket.RemoteEndPoint is IPEndPoint remoteEp)
            {
                var ip = remoteEp.Address.IsIPv4MappedToIPv6 ? remoteEp.Address.MapToIPv4() : remoteEp.Address;
                _knownHosts[devId] = ip.ToString();
            }

            var paired = _pairingManager.GetPairedDevice(devId);
            if (paired != null)
            {
                // Certificate Pinning Verification
                if (!string.Equals(paired.CertFingerprint, remoteFp, StringComparison.OrdinalIgnoreCase))
                {
                    FileLogger.Error("ConnectionManager", $"Certificate mismatch for paired device {devId}! Pinning violation. Terminating.");
                    connection.Close("Certificate pinning mismatch");
                    return;
                }

                _pendingConnections.TryRemove(devId, out _);
                connection.SetPaired(devId, devName);
                _connections[devId] = connection;
                ResetBackoff(devId);

                FileLogger.Info("ConnectionManager", $"Authenticated paired connection: {devName} ({devId})");
                DeviceConnected?.Invoke(connection);
            }
            else
            {
                connection.SetIdentity(devId, devName);
                _pendingConnections[devId] = connection;
                FileLogger.Info("ConnectionManager", $"Unpaired device connected: {devName} ({devId})");
            }
        }

        private void HandlePairRequestPacket(DeviceConnection connection, Packet packet)
        {
            var devId = connection.RemoteDeviceId;
            var devName = connection.RemoteDeviceName ?? "Phone";
            var remoteFp = connection.RemoteFingerprint;
            if (devId == null || remoteFp == null) return;

            _pendingConnections[devId] = connection;
            var localFp = _tlsManager.LocalCertificateFingerprint;
            _pairingManager.HandleIncomingPairRequest(devId, devName, localFingerprint: localFp, remoteFingerprint: remoteFp);
        }

        private void HandlePairAcceptPacket(DeviceConnection connection)
        {
            var devId = connection.RemoteDeviceId;
            var devName = connection.RemoteDeviceName ?? "Phone";
            var remoteFp = connection.RemoteFingerprint;
            if (devId != null && remoteFp != null)
            {
                _pendingConnections.TryRemove(devId, out _);
                _pairingManager.ConfirmPairing(devId, devName, remoteFp);
                connection.SetPaired(devId, devName);
                _connections[devId] = connection;
                ResetBackoff(devId);
                DeviceConnected?.Invoke(connection);
            }
        }

        private void OnConnectionDisconnected(DeviceConnection connection, string reason)
        {
            var devId = connection.RemoteDeviceId;
            if (devId != null)
            {
                _pendingConnections.TryRemove(devId, out _);
                _connections.TryRemove(devId, out _);
                DeviceDisconnected?.Invoke(connection, reason);

                if (_pairingManager.IsPaired(devId))
                {
                    ScheduleReconnect(devId);
                }
            }
        }

        public static long GetNextBackoffDelay(long currentDelay)
        {
            if (currentDelay <= 0) return Packet.ReconnectInitialMs;
            var next = (long)(currentDelay * Packet.ReconnectMultiplier);
            return Math.Min(next, Packet.ReconnectMaxMs);
        }

        private void ScheduleReconnect(string deviceId)
        {
            var current = _backoffDelays.GetOrAdd(deviceId, 0);
            var next = GetNextBackoffDelay(current);
            _backoffDelays[deviceId] = next;

            if (_reconnectCts.TryRemove(deviceId, out var existingCts))
            {
                existingCts.Cancel();
                existingCts.Dispose();
            }

            var cts = new CancellationTokenSource();
            _reconnectCts[deviceId] = cts;

            Task.Delay((int)next, cts.Token).ContinueWith(async t =>
            {
                if (!t.IsCanceled)
                {
                    var paired = _pairingManager.GetPairedDevice(deviceId);
                    if (paired != null && _knownHosts.TryGetValue(deviceId, out var host))
                    {
                        await ConnectToDeviceAsync(host, Packet.TcpPort, paired.CertFingerprint, cts.Token).ConfigureAwait(false);
                    }
                }
            }, TaskScheduler.Default);
        }

        private void ResetBackoff(string deviceId)
        {
            _backoffDelays.TryRemove(deviceId, out _);
            if (_reconnectCts.TryRemove(deviceId, out var cts))
            {
                cts.Cancel();
                cts.Dispose();
            }
        }

        public void RetryAllDisconnectedNow()
        {
            FileLogger.Info("ConnectionManager", "Triggering immediate reconnect for all paired disconnected devices");
            foreach (var paired in _pairingManager.GetAllPairedDevices())
            {
                if (!_connections.ContainsKey(paired.DeviceId))
                {
                    ResetBackoff(paired.DeviceId);
                    if (_knownHosts.TryGetValue(paired.DeviceId, out var host))
                    {
                        _ = ConnectToDeviceAsync(host, Packet.TcpPort, paired.CertFingerprint);
                    }
                }
            }
        }

        private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
        {
            if (e.IsAvailable)
            {
                FileLogger.Info("ConnectionManager", "Network availability changed to UP");
                RetryAllDisconnectedNow();
            }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume)
            {
                FileLogger.Info("ConnectionManager", "System resumed from sleep / standby. Triggering immediate reconnect.");
                RetryAllDisconnectedNow();
            }
        }

        public bool Send(string deviceId, Packet packet)
        {
            if (_connections.TryGetValue(deviceId, out var conn))
            {
                return conn.Send(packet);
            }
            return false;
        }

        public void Broadcast(Packet packet)
        {
            foreach (var conn in _connections.Values)
            {
                conn.Send(packet);
            }
        }

        public void Dispose()
        {
            Stop();
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _serverCts?.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
