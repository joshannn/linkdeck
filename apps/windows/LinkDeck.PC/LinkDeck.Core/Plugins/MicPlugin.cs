using System;
using System.Text.Json;
using System.Threading.Tasks;
using LinkDeck.Core.Helpers;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Plugins
{
    /// <summary>
    /// Handles microphone mute/unmute toggle and status reporting.
    /// </summary>
    public class MicPlugin : IPlugin
    {
        public string Name => "mic";
        public string PacketTypePrefix => "linkdeck.mic.";

        private readonly AudioManager _audioManager;
        private readonly ConnectionManager _connectionManager;

        public MicPlugin(AudioManager audioManager, ConnectionManager connectionManager)
        {
            _audioManager = audioManager ?? throw new ArgumentNullException(nameof(audioManager));
            _connectionManager = connectionManager ?? throw new ArgumentNullException(nameof(connectionManager));
        }

        public Task InitializeAsync() => Task.CompletedTask;

        public Task HandlePacketAsync(DeviceConnection connection, Packet packet)
        {
            if (packet.Type == PacketTypes.MicToggle)
            {
                bool isMuted = _audioManager.ToggleMicMute();
                SendMicState(connection, isMuted);
            }
            return Task.CompletedTask;
        }

        public void ToggleMic()
        {
            bool isMuted = _audioManager.ToggleMicMute();
            _connectionManager.Broadcast(new Packet
            {
                Type = PacketTypes.MicState,
                Body = JsonSerializer.SerializeToElement(new { muted = isMuted })
            });
        }

        private static void SendMicState(DeviceConnection connection, bool isMuted)
        {
            connection.Send(new Packet
            {
                Type = PacketTypes.MicState,
                Body = JsonSerializer.SerializeToElement(new { muted = isMuted })
            });
        }

        public Task ShutdownAsync() => Task.CompletedTask;
    }
}
