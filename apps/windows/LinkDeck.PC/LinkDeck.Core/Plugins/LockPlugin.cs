using System;
using System.Text.Json;
using System.Threading.Tasks;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Plugins
{
    /// <summary>
    /// Handles sending lock command to paired phone (requires phone Device Admin opt-in).
    /// </summary>
    public class LockPlugin : IPlugin
    {
        public string Name => "lock";
        public string PacketTypePrefix => "linkdeck.lock.";

        private readonly ConnectionManager _connectionManager;

        public event Action<string, string>? LockResultReceived;

        public LockPlugin(ConnectionManager connectionManager)
        {
            _connectionManager = connectionManager ?? throw new ArgumentNullException(nameof(connectionManager));
        }

        public Task InitializeAsync() => Task.CompletedTask;

        public Task HandlePacketAsync(DeviceConnection connection, Packet packet)
        {
            if (packet.Type == PacketTypes.LockResult)
            {
                string status = packet.Body.TryGetProperty("status", out var sP) ? sP.GetString() ?? "" : "";
                if (connection.RemoteDeviceId != null)
                {
                    LockResultReceived?.Invoke(connection.RemoteDeviceId, status);
                    FileLogger.Info("LockPlugin", $"Received lock result from {connection.RemoteDeviceId}: {status}");
                }
            }
            return Task.CompletedTask;
        }

        public void LockPhone(string deviceId)
        {
            _connectionManager.Send(deviceId, new Packet
            {
                Type = PacketTypes.LockCommand,
                Body = JsonSerializer.SerializeToElement(new { })
            });
            FileLogger.Info("LockPlugin", $"Sent lock command to phone {deviceId}");
        }

        public Task ShutdownAsync() => Task.CompletedTask;
    }
}
