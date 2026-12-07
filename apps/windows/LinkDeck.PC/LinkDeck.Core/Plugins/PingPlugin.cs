using System;
using System.Text.Json;
using System.Threading.Tasks;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Plugins
{
    /// <summary>
    /// Handles round-trip connection latency tests between PC and phone.
    /// </summary>
    public class PingPlugin : IPlugin
    {
        public string Name => "ping";
        public string PacketTypePrefix => "linkdeck.ping.";

        private readonly ConnectionManager _connectionManager;

        public event Action<string, long>? PingCompleted; // deviceId, rttMs

        public PingPlugin(ConnectionManager connectionManager)
        {
            _connectionManager = connectionManager ?? throw new ArgumentNullException(nameof(connectionManager));
        }

        public Task InitializeAsync() => Task.CompletedTask;

        public Task HandlePacketAsync(DeviceConnection connection, Packet packet)
        {
            switch (packet.Type)
            {
                case PacketTypes.PingRequest:
                    long clientTime = packet.Body.TryGetProperty("timestamp", out var tsP) && tsP.TryGetInt64(out var tsVal) ? tsVal : 0;
                    connection.Send(new Packet
                    {
                        Type = PacketTypes.PingResponse,
                        Body = JsonSerializer.SerializeToElement(new
                        {
                            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                            remoteTimestamp = clientTime
                        })
                    });
                    break;

                case PacketTypes.PingResponse:
                    long origTime = packet.Body.TryGetProperty("remoteTimestamp", out var rtsP) && rtsP.TryGetInt64(out var rtsVal) ? rtsVal : 0;
                    if (origTime > 0 && connection.RemoteDeviceId != null)
                    {
                        long rtt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - origTime;
                        FileLogger.Info("PingPlugin", $"Ping round-trip time with {connection.RemoteDeviceId}: {rtt}ms");
                        PingCompleted?.Invoke(connection.RemoteDeviceId, rtt);
                    }
                    break;
            }

            return Task.CompletedTask;
        }

        public void SendPing(string deviceId)
        {
            var body = JsonSerializer.SerializeToElement(new { timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
            _connectionManager.Send(deviceId, new Packet { Type = PacketTypes.PingRequest, Body = body });
        }

        public Task ShutdownAsync() => Task.CompletedTask;
    }
}
