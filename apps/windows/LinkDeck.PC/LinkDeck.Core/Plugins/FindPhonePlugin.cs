using System;
using System.Text.Json;
using System.Threading.Tasks;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Plugins
{
    /// <summary>
    /// Handles the "Find My Phone" feature: triggers phone ringing at maximum volume until dismissed.
    /// </summary>
    public class FindPhonePlugin : IPlugin
    {
        public string Name => "findphone";
        public string PacketTypePrefix => "linkdeck.findphone.";

        private readonly ConnectionManager _connectionManager;

        public event Action<string>? RingingDismissed;

        public FindPhonePlugin(ConnectionManager connectionManager)
        {
            _connectionManager = connectionManager ?? throw new ArgumentNullException(nameof(connectionManager));
        }

        public Task InitializeAsync() => Task.CompletedTask;

        public Task HandlePacketAsync(DeviceConnection connection, Packet packet)
        {
            if (packet.Type == PacketTypes.FindPhoneStop)
            {
                if (connection.RemoteDeviceId != null)
                {
                    RingingDismissed?.Invoke(connection.RemoteDeviceId);
                    FileLogger.Info("FindPhonePlugin", $"Phone ring dismissed by user on {connection.RemoteDeviceId}");
                }
            }
            return Task.CompletedTask;
        }

        public void RingPhone(string deviceId)
        {
            _connectionManager.Send(deviceId, new Packet
            {
                Type = PacketTypes.FindPhoneRing,
                Body = JsonSerializer.SerializeToElement(new { })
            });
            FileLogger.Info("FindPhonePlugin", $"Sent ring command to phone {deviceId}");
        }

        public Task ShutdownAsync() => Task.CompletedTask;
    }
}
