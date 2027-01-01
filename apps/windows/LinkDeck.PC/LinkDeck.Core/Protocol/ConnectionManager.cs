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
        private readonly PairingConsent _consent = new(TimeProvider.System);
        private readonly ConcurrentDictionary<string, DeviceConnection> _connections = new();
        // An identity claim alone must not reserve a device ID or replace an open dialog.
        private readonly HashSet<DeviceConnection> _pendingConnections = new();
        private readonly ConcurrentDictionary<string, byte> _connectingHosts = new();
        private readonly ConcurrentDictionary<string, long> _backoffDelays = new();
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _reconnectCts = new();
        private readonly ConcurrentDictionary<string, string> _knownHosts = new();

        private TcpListener? _listener;
        private CancellationTokenSource? _serverCts;
        private Task? _acceptTask;

        public event Action<PairingRequest>? PairingRequested;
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

        public bool PauseDevice(PairedDevice device)
        {
            DeviceConnection? connection;
            lock (_consent)
            {
                if (!_pairingManager.SetPaused(device, true)) return false;
                _connections.TryGetValue(device.DeviceId, out connection);
            }
            ResetBackoff(device.DeviceId);
            connection?.Close("Disconnected locally");
            return true;
        }

        public bool ReconnectDevice(PairedDevice device, DiscoveredDevice? discovered)
        {
            var current = _pairingManager.GetPairedDevice(device.DeviceId);
            if (current == null || current.CertFingerprint != device.CertFingerprint ||
                current.ConnectionPaused != device.ConnectionPaused) return false;
            if (device.ConnectionPaused && !_pairingManager.SetPaused(device, false)) return false;
            ResetBackoff(device.DeviceId);
            if (discovered?.DeviceId == device.DeviceId)
                _ = ConnectToDeviceAsync(discovered.Host, discovered.Port, current.CertFingerprint);
            else if (_knownHosts.TryGetValue(device.DeviceId, out var host))
                _ = ConnectToDeviceAsync(host, Packet.TcpPort, current.CertFingerprint);
            return true;
        }

        public bool ForgetDevice(PairedDevice device)
        {
            DeviceConnection? connection;
            lock (_consent)
            {
                if (!_pairingManager.Forget(device)) return false;
                _connections.TryGetValue(device.DeviceId, out connection);
                _knownHosts.TryRemove(device.DeviceId, out _);
            }
            ResetBackoff(device.DeviceId);
            connection?.Send(Packet.PairUnpair());
            connection?.Close("Forgotten locally");
            return true;
        }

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

            DeviceConnection[] pending;
            lock (_consent)
            {
                pending = _pendingConnections.ToArray();
                _pendingConnections.Clear();
                foreach (var conn in pending) _consent.Disconnect(conn);
            }
            foreach (var conn in pending) conn.Close("Server stopping");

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

                var conn = new DeviceConnection(tcpClient, sslStream, isIncoming: true, Authorize);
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

                var conn = new DeviceConnection(tcpClient, sslStream, isIncoming: false, Authorize);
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

        public bool IsCurrentRequest(PairingRequest request)
        {
            lock (_consent) return _consent.IsCurrent(request);
        }

        public bool AcceptPairing(PairingRequest request)
        {
            if (request.Peer is not DeviceConnection conn) return false;
            lock (_consent)
            {
                if (!_pendingConnections.Contains(conn) ||
                    _pairingManager.IsPaired(request.DeviceId) || !_consent.TryApprove(request, conn))
                    return false;

                _pendingConnections.Remove(conn);
                try { _pairingManager.SaveApprovedDevice(request); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    conn.Close("Could not persist approval");
                    return false;
                }
                conn.SetPaired(request.DeviceId, request.DeviceName);
                _connections[request.DeviceId] = conn;
            }
            RememberHost(conn, request.DeviceId);
            conn.Send(Packet.PairAccept());
            ResetBackoff(request.DeviceId);
            DeviceConnected?.Invoke(conn);
            return true;
        }

        public void RejectPairing(PairingRequest request, string reason)
        {
            if (request.Peer is not DeviceConnection conn) return;
            lock (_consent)
            {
                if (!_consent.Reject(request)) return;
                _pendingConnections.Remove(conn);
            }
            conn.Send(Packet.PairReject(reason));
            conn.Close(reason);
        }

        private PairedDevice? Owner(DeviceConnection connection)
        {
            if (connection.State != DeviceConnectionState.Paired || connection.RemoteDeviceId is not string id ||
                !_connections.TryGetValue(id, out var current)) return null;
            var device = _pairingManager.GetPairedDevice(id);
            return FeatureAccess.Owns(connection, current, device, connection.RemoteFingerprint) ? device : null;
        }

        private bool Authorize(DeviceConnection connection, string type, bool sending) =>
            FeatureAccess.Allows(Owner(connection), _appSettings.Data.EnabledPlugins, type, sending);

        private void OnConnectionPacketReceived(DeviceConnection connection, Packet packet)
        {
            switch (packet.Type)
            {
                case PacketTypes.Identity:
                    HandleIdentityPacket(connection, packet);
                    break;

                case PacketTypes.PairRequest:
                case PacketTypes.PairAccept:
                    // This host never initiates pairing. A peer cannot approve its own request.
                    HandlePairingPacket(connection, packet);
                    break;

                case PacketTypes.PairReject:
                    var reason = packet.Body.TryGetProperty("reason", out var rProp) ? rProp.GetString() ?? "Rejected" : "Rejected";
                    if (connection.State != DeviceConnectionState.Connected) return;
                    connection.Close($"Pairing rejected: {reason}");
                    break;

                case PacketTypes.PairUnpair:
                    lock (_consent)
                    {
                        if (Owner(connection) is not { } device) return;
                        _pairingManager.Unpair(device.DeviceId);
                    }
                    connection.Close("Unpaired by phone");
                    break;

                default:
                    if (Owner(connection) == null) return;
                    var allowed = connection.Allows(packet.Type, sending: false);
                    connection.Activity.Record(packet.Type, false, allowed);
                    if (allowed) PacketReceived?.Invoke(connection, packet);
                    break;
            }
        }

        private void RememberHost(DeviceConnection connection, string devId)
        {
            if (connection.Socket.RemoteEndPoint is IPEndPoint remoteEp)
            {
                var ip = remoteEp.Address.IsIPv4MappedToIPv6 ? remoteEp.Address.MapToIPv4() : remoteEp.Address;
                _knownHosts[devId] = ip.ToString();
            }
        }

        private void HandleIdentityPacket(DeviceConnection connection, Packet packet)
        {
            if (connection.RemoteDeviceId != null || connection.State != DeviceConnectionState.Connected) return;
            var body = packet.Body;
            if (!body.TryGetProperty("deviceId", out var idProp)) return;

            var devId = idProp.GetString();
            if (string.IsNullOrEmpty(devId)) return;

            var devName = body.TryGetProperty("deviceName", out var nameProp) ? nameProp.GetString() ?? "Phone" : "Phone";
            var remoteFp = connection.RemoteFingerprint;
            if (remoteFp == null) return;

            connection.Capabilities = SessionActivity.Capabilities(body);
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

                DeviceConnection? previous;
                lock (_consent)
                {
                    var current = _pairingManager.GetPairedDevice(devId);
                    if (current == null || current.ConnectionPaused || !string.Equals(current.CertFingerprint, remoteFp,
                            StringComparison.OrdinalIgnoreCase) || connection.State != DeviceConnectionState.Connected)
                    {
                        connection.Close("Pairing changed");
                        return;
                    }
                    RememberHost(connection, devId);
                    connection.SetPaired(devId, devName);
                    _connections.TryGetValue(devId, out previous);
                    _connections[devId] = connection;
                }
                previous?.Close("Replaced by authenticated connection");
                _pairingManager.MarkSeen(devId);
                ResetBackoff(devId);

                FileLogger.Info("ConnectionManager", $"Authenticated paired connection: {devName} ({devId})");
                DeviceConnected?.Invoke(connection);
            }
            else
            {
                connection.SetIdentity(devId, devName);
                lock (_consent)
                {
                    if (connection.State == DeviceConnectionState.Connected)
                        _pendingConnections.Add(connection);
                }
                FileLogger.Info("ConnectionManager", $"Unpaired device connected: {devName} ({devId})");
            }
        }

        private void HandlePairingPacket(DeviceConnection connection, Packet packet)
        {
            PairingRequest? request;
            lock (_consent)
            {
                if (connection.RemoteDeviceId is not string id || _pairingManager.IsPaired(id) ||
                    !_pendingConnections.Contains(connection))
                    return;

                request = _consent.Receive(packet.Type, connection, _tlsManager.LocalCertificateFingerprint);
            }
            if (request != null) PairingRequested?.Invoke(request);
        }

        private void OnConnectionDisconnected(DeviceConnection connection, string reason)
        {
            if (connection.RemoteDeviceId is not string devId) return;
            lock (_consent)
            {
                _consent.Disconnect(connection);
                _pendingConnections.Remove(connection);
                if (!_connections.TryRemove(new KeyValuePair<string, DeviceConnection>(devId, connection))) return;
            }
            DeviceDisconnected?.Invoke(connection, reason);
            if (_pairingManager.GetPairedDevice(devId)?.ConnectionPaused == false) ScheduleReconnect(devId);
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
                    if (paired?.ConnectionPaused == false && _knownHosts.TryGetValue(deviceId, out var host))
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
                if (!paired.ConnectionPaused && !_connections.ContainsKey(paired.DeviceId))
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
