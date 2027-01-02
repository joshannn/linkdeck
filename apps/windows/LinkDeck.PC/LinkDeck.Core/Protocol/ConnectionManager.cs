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
        private readonly PeerRetries _retries = new();
        private volatile bool _stopped;
        public bool RetryPending(string id) => _retries.Pending(id);
        private readonly ConcurrentDictionary<string, string> _knownHosts = new();

        private TcpListener? _listener;
        private CancellationTokenSource? _serverCts;
        private Task? _acceptTask;

        internal event Action<string, string>? DeviceForgotten;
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
            ScheduleReconnect(device.DeviceId);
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
            DeviceForgotten?.Invoke(device.DeviceId, device.CertFingerprint);
            ResetBackoff(device.DeviceId);
            connection?.Send(Packet.PairUnpair());
            connection?.Close("Forgotten locally");
            return true;
        }

        public void Start()
        {
            _stopped = false;
            _serverCts = new CancellationTokenSource();
            _listener = new TcpListener(IPAddress.Any, Packet.TcpPort);
            _listener.Start();
            _acceptTask = Task.Run(AcceptLoopAsync);
            FileLogger.Info("ConnectionManager", $"TCP TLS server started on port {Packet.TcpPort}");
        }

        public void Stop()
        {
            _stopped = true;
            _serverCts?.Cancel();
            try { _listener?.Stop(); } catch { }
            _listener = null;

            _retries.Stop();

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

                    _ = HandleIncomingClientAsync(tcpClient, token);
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
                cancellationToken.ThrowIfCancellationRequested();

                var conn = new DeviceConnection(tcpClient, sslStream, isIncoming: true, Authorize);
                conn.PacketReceived += OnConnectionPacketReceived;
                conn.Disconnected += OnConnectionDisconnected;

                // Send identity packet immediately
                conn.Start(Packet.Identity(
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
            if (_stopped || !_connectingHosts.TryAdd(host, 1))
            {
                return;
            }

            TcpClient? tcpClient = null;
            try
            {
                FileLogger.Info("ConnectionManager", $"Connecting to remote device at {host}:{port}");
                tcpClient = new TcpClient();
                await tcpClient.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);

                var sslStream = _tlsManager.CreateSslStream(tcpClient.GetStream(), false, expectedFingerprint);
                await _tlsManager.AuthenticateAsClientAsync(sslStream, host, cancellationToken).ConfigureAwait(false);

                cancellationToken.ThrowIfCancellationRequested();
                if (_stopped) { tcpClient.Dispose(); return; }
                var conn = new DeviceConnection(tcpClient, sslStream, isIncoming: false, Authorize);
                var identified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void Identity(DeviceConnection peer, Packet packet)
                {
                    if (packet.Type == PacketTypes.Identity) identified.TrySetResult();
                }
                void Closed(DeviceConnection peer, string reason) => identified.TrySetResult();
                conn.PacketReceived += OnConnectionPacketReceived;
                conn.Disconnected += OnConnectionDisconnected;
                conn.PacketReceived += Identity;
                conn.Disconnected += Closed;

                // Send identity packet immediately
                conn.Start(Packet.Identity(
                    _appSettings.Data.DeviceId,
                    _appSettings.Data.DeviceName,
                    "desktop",
                    Packet.TcpPort,
                    _appSettings.Data.EnabledPlugins
                ));
                tcpClient = null; // DeviceConnection now owns the socket
                try { await identified.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false); }
                catch (TimeoutException) { if (conn.State == DeviceConnectionState.Connected) conn.Close("Identity timeout"); }
                catch (OperationCanceledException) { if (conn.State == DeviceConnectionState.Connected) conn.Close("Retry cancelled"); }
                finally
                {
                    conn.PacketReceived -= Identity;
                    conn.Disconnected -= Closed;
                }
            }
            catch (Exception ex)
            {
                tcpClient?.Dispose();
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

        public bool AcceptPairing(PairingRequest request, bool trustedScreen = false)
        {
            if (request.Peer is not DeviceConnection conn) return false;
            lock (_consent)
            {
                if (_stopped || !_pendingConnections.Contains(conn) ||
                    _pairingManager.IsPaired(request.DeviceId) || !_consent.TryApprove(request, conn))
                    return false;

                _pendingConnections.Remove(conn);
                try { _pairingManager.SaveApprovedDevice(request, trustedScreen); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    conn.Close("Could not persist approval");
                    return false;
                }
                if (!conn.TrySetPaired(request.DeviceId, request.DeviceName))
                {
                    _pairingManager.Unpair(request.DeviceId);
                    return false;
                }
                _connections[request.DeviceId] = conn;
            }
            RememberHost(conn, request.DeviceId);
            conn.Send(Packet.PairAccept());
            NotifyConnected(conn, request.DeviceId);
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
                        DeviceForgotten?.Invoke(device.DeviceId, device.CertFingerprint);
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
            var address = connection.RemoteEndpoint.Address;
            _knownHosts[devId] = (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
        }

        private void HandleIdentityPacket(DeviceConnection connection, Packet packet)
        {
            if (_stopped) { connection.Close("Server stopping"); return; }
            if (connection.RemoteDeviceId != null || connection.State != DeviceConnectionState.Connected) return;
            var body = packet.Body;
            if (!body.TryGetProperty("deviceId", out var idProp)) return;

            var devId = idProp.GetString();
            if (string.IsNullOrEmpty(devId)) return;

            var devName = body.TryGetProperty("deviceName", out var nameProp) ? nameProp.GetString() ?? "Phone" : "Phone";
            var remoteFp = connection.RemoteFingerprint;
            if (remoteFp == null) return;

            connection.ObserveIdentity(packet);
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
                    if (_stopped || current == null || current.ConnectionPaused || !string.Equals(current.CertFingerprint, remoteFp,
                            StringComparison.OrdinalIgnoreCase) || connection.State != DeviceConnectionState.Connected)
                    {
                        connection.Close("Pairing changed");
                        return;
                    }
                    if (_connections.TryGetValue(devId, out previous) && Owner(previous) != null &&
                        !connection.Priority.WinsOver(previous.Priority))
                    {
                        connection.Close("Redundant paired connection");
                        return;
                    }
                    if (!connection.TrySetPaired(devId, devName)) return;
                    RememberHost(connection, devId);
                    _connections[devId] = connection;
                }
                previous?.Close("Replaced by authenticated connection");
                _pairingManager.MarkSeen(devId);
                NotifyConnected(connection, devId);
            }
            else
            {
                connection.SetIdentity(devId, devName);
                lock (_consent)
                {
                    if (!_stopped && connection.State == DeviceConnectionState.Connected)
                        _pendingConnections.Add(connection);
                    else connection.Close("Connection unavailable");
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

        private void NotifyConnected(DeviceConnection connection, string id)
        {
            lock (_consent)
            {
                if (_stopped || Owner(connection) == null) return;
                ResetBackoff(id);
            }
            DeviceConnected?.Invoke(connection);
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

        private void ScheduleReconnect(string id)
        {
            var pin = _pairingManager.GetPairedDevice(id)?.CertFingerprint;
            if (pin == null) return;
            _retries.Schedule(id, () => !_stopped && !_connections.ContainsKey(id) && _knownHosts.ContainsKey(id) &&
                _pairingManager.GetPairedDevice(id) is { ConnectionPaused: false } paired && paired.CertFingerprint == pin,
                token => _knownHosts.TryGetValue(id, out var host)
                    ? ConnectToDeviceAsync(host, Packet.TcpPort, pin, token) : Task.CompletedTask);
        }

        private void ResetBackoff(string deviceId) => _retries.Reset(deviceId);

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
                        ScheduleReconnect(paired.DeviceId);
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
