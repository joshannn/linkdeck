using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LinkDeck.Core.Logging;
using Makaretu.Dns;

namespace LinkDeck.Core.Protocol
{
    public record DiscoveredDevice(
        string DeviceId,
        string DeviceName,
        string DeviceType,
        string Host,
        int Port,
        long LastSeen
    );

    /// <summary>
    /// Handles local discovery via mDNS (_linkdeck._tcp) and UDP broadcast fallback on port 17160.
    /// </summary>
    public class DiscoveryManager : IDisposable
    {
        private const string ServiceName = "_linkdeck._tcp";
        private const int BroadcastIntervalMs = 5000;
        private const int DeviceStaleTimeoutMs = 30000;

        private readonly string _localDeviceId;
        private readonly string _localDeviceName;
        private readonly List<string> _localPlugins;

        private MulticastService? _mdnsService;
        private ServiceDiscovery? _serviceDiscovery;

        private UdpClient? _udpListener;
        private CancellationTokenSource? _cts;
        private Task? _udpBroadcastTask;
        private Task? _udpReceiveTask;
        private Task? _cleanupTask;

        private readonly ConcurrentDictionary<string, DiscoveredDevice> _discoveredDevices = new();

        public event Action<DiscoveredDevice>? DeviceDiscovered;
        public event Action<string>? DeviceLost;

        public DiscoveryManager(string localDeviceId, string localDeviceName, List<string> localPlugins)
        {
            _localDeviceId = localDeviceId;
            _localDeviceName = localDeviceName;
            _localPlugins = localPlugins;
        }

        public IReadOnlyList<DiscoveredDevice> GetDiscoveredDevices() => _discoveredDevices.Values.ToList();

        public void Start()
        {
            _cts = new CancellationTokenSource();

            StartMdns();
            StartUdpListener();
            _udpBroadcastTask = Task.Run(UdpBroadcastLoopAsync);
            _cleanupTask = Task.Run(CleanupLoopAsync);

            FileLogger.Info("DiscoveryManager", "Discovery manager started (mDNS + UDP)");
        }

        public void Stop()
        {
            _cts?.Cancel();

            StopMdns();
            _udpListener?.Close();
            _udpListener?.Dispose();
            _udpListener = null;

            FileLogger.Info("DiscoveryManager", "Discovery manager stopped");
        }

        public void AddManualDevice(string host, int port = Packet.TcpPort)
        {
            var id = $"manual-{host}:{port}";
            var dev = new DiscoveredDevice(id, $"Manual ({host})", "phone", host, port, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            _discoveredDevices[id] = dev;
            DeviceDiscovered?.Invoke(dev);
        }

        private void StartMdns()
        {
            try
            {
                _mdnsService = new MulticastService();
                _serviceDiscovery = new ServiceDiscovery(_mdnsService);

                var profile = new ServiceProfile(
                    $"LinkDeck-{_localDeviceName}-{_localDeviceId}",
                    ServiceName,
                    (ushort)Packet.TcpPort
                );
                profile.AddProperty("deviceId", _localDeviceId);
                profile.AddProperty("deviceName", _localDeviceName);
                profile.AddProperty("deviceType", "desktop");
                profile.AddProperty("protocolVersion", Packet.ProtocolVersion.ToString());

                _serviceDiscovery.Advertise(profile);

                _serviceDiscovery.ServiceInstanceDiscovered += (s, e) =>
                {
                    try
                    {
                        var devId = "";
                        var devName = e.ServiceInstanceName?.ToString() ?? "Unknown";
                        var devType = "phone";
                        var port = Packet.TcpPort;
                        string? host = null;

                        var srv = e.Message.Answers.OfType<SRVRecord>().FirstOrDefault();
                        if (srv != null)
                        {
                            port = srv.Port;
                        }

                        var aRecord = e.Message.Answers.OfType<ARecord>().FirstOrDefault();
                        if (aRecord != null)
                        {
                            host = aRecord.Address.ToString();
                        }

                        var txt = e.Message.Answers.OfType<TXTRecord>().FirstOrDefault();
                        if (txt != null)
                        {
                            foreach (var prop in txt.Strings)
                            {
                                var parts = prop.Split('=', 2);
                                if (parts.Length == 2)
                                {
                                    if (parts[0] == "deviceId") devId = parts[1];
                                    else if (parts[0] == "deviceName") devName = parts[1];
                                    else if (parts[0] == "deviceType") devType = parts[1];
                                }
                            }
                        }

                        if (string.IsNullOrEmpty(devId))
                        {
                            devId = e.ServiceInstanceName?.Labels.FirstOrDefault() ?? Guid.NewGuid().ToString();
                        }

                        if (devId == _localDeviceId || string.IsNullOrEmpty(host)) return;

                        var dev = new DiscoveredDevice(devId, devName, devType, host, port, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                        bool changed = !_discoveredDevices.TryGetValue(devId, out var prev) || prev.Host != host || prev.Port != port;
                        _discoveredDevices[devId] = dev;

                        if (changed)
                        {
                            FileLogger.Info("DiscoveryManager", $"mDNS device discovered: {devName} ({host}:{port})");
                            DeviceDiscovered?.Invoke(dev);
                        }
                    }
                    catch (Exception ex)
                    {
                        FileLogger.Warning("DiscoveryManager", "Error parsing mDNS discovery record", ex);
                    }
                };

                _mdnsService.Start();
                _serviceDiscovery.QueryServiceInstances(ServiceName);
                FileLogger.Info("DiscoveryManager", "mDNS service started and querying");
            }
            catch (Exception ex)
            {
                FileLogger.Warning("DiscoveryManager", "Failed to initialize mDNS", ex);
            }
        }

        private void StopMdns()
        {
            try
            {
                _serviceDiscovery?.Dispose();
                _mdnsService?.Stop();
                _mdnsService?.Dispose();
            }
            catch (Exception ex)
            {
                FileLogger.Warning("DiscoveryManager", "Error stopping mDNS", ex);
            }
            _serviceDiscovery = null;
            _mdnsService = null;
        }

        private void StartUdpListener()
        {
            try
            {
                _udpListener = new UdpClient();
                _udpListener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _udpListener.Client.Bind(new IPEndPoint(IPAddress.Any, Packet.UdpPort));
                _udpReceiveTask = Task.Run(UdpReceiveLoopAsync);
            }
            catch (Exception ex)
            {
                FileLogger.Warning("DiscoveryManager", $"Failed to bind UDP discovery port {Packet.UdpPort}", ex);
            }
        }

        private async Task UdpReceiveLoopAsync()
        {
            var token = _cts?.Token ?? CancellationToken.None;

            while (!token.IsCancellationRequested && _udpListener != null)
            {
                try
                {
                    var result = await _udpListener.ReceiveAsync(token).ConfigureAwait(false);
                    var remoteIp = result.RemoteEndPoint.Address;

                    if (!SubnetValidator.IsLocalSubnet(remoteIp, allowLoopback: true))
                    {
                        continue;
                    }

                    var text = Encoding.UTF8.GetString(result.Buffer).Trim();
                    var packet = Packet.FromJson(text);

                    if (packet != null && packet.Type == PacketTypes.Identity)
                    {
                        var body = packet.Body;
                        if (body.TryGetProperty("deviceId", out var idProp))
                        {
                            var devId = idProp.GetString();
                            if (string.IsNullOrEmpty(devId) || devId == _localDeviceId) continue;

                            var devName = body.TryGetProperty("deviceName", out var nameProp) ? nameProp.GetString() ?? "Unknown" : "Unknown";
                            var devType = body.TryGetProperty("deviceType", out var typeProp) ? typeProp.GetString() ?? "phone" : "phone";
                            var port = body.TryGetProperty("tcpPort", out var portProp) && portProp.TryGetInt32(out var p) ? p : Packet.TcpPort;

                            var dev = new DiscoveredDevice(devId, devName, devType, remoteIp.ToString(), port, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                            bool changed = !_discoveredDevices.TryGetValue(devId, out var prev) || prev.Host != dev.Host || prev.Port != port;
                            _discoveredDevices[devId] = dev;

                            if (changed)
                            {
                                FileLogger.Info("DiscoveryManager", $"UDP broadcast device discovered: {devName} ({remoteIp}:{port})");
                                DeviceDiscovered?.Invoke(dev);
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (!token.IsCancellationRequested)
                    {
                        FileLogger.Warning("DiscoveryManager", "UDP receiver error", ex);
                        await Task.Delay(1000, token).ConfigureAwait(false);
                    }
                }
            }
        }

        private async Task UdpBroadcastLoopAsync()
        {
            var token = _cts?.Token ?? CancellationToken.None;
            var identityPacket = Packet.Identity(_localDeviceId, _localDeviceName, "desktop", Packet.TcpPort, _localPlugins);
            var payload = Encoding.UTF8.GetBytes(identityPacket.ToJson() + "\n");

            using var sender = new UdpClient();
            sender.EnableBroadcast = true;
            var endpoint = new IPEndPoint(IPAddress.Broadcast, Packet.UdpPort);

            while (!token.IsCancellationRequested)
            {
                try
                {
                    await sender.SendAsync(payload, payload.Length, endpoint).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    FileLogger.Debug("DiscoveryManager", $"UDP broadcast ping failed: {ex.Message}");
                }

                try
                {
                    await Task.Delay(BroadcastIntervalMs, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private async Task CleanupLoopAsync()
        {
            var token = _cts?.Token ?? CancellationToken.None;

            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(10000, token).ConfigureAwait(false);
                    long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

                    foreach (var pair in _discoveredDevices)
                    {
                        if (now - pair.Value.LastSeen > DeviceStaleTimeoutMs)
                        {
                            if (_discoveredDevices.TryRemove(pair.Key, out _))
                            {
                                DeviceLost?.Invoke(pair.Key);
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        public void Dispose()
        {
            Stop();
            _cts?.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
