using System;
using System.Text.Json;
using System.Threading.Tasks;
using LinkDeck.Core.Helpers;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Plugins
{
    public record PhoneStatusSnapshot(
        string DeviceName,
        int BatteryLevel,
        bool IsCharging,
        string NetworkType,
        int SignalStrength,
        string WifiName,
        long StorageFreeBytes,
        long StorageTotalBytes,
        long TimestampMs
    );

    /// <summary>
    /// Handles bi-directional status reporting:
    /// - Reports PC metrics (CPU, RAM, battery, uptime, volume, IP) to phone
    /// - Receives phone battery, network signal/Wi-Fi name, and storage for PC display
    /// </summary>
    public class StatusPlugin : IPlugin
    {
        public string Name => "status";
        public string PacketTypePrefix => "linkdeck.status.";

        private readonly ConnectionManager _connectionManager;
        private readonly AudioManager _audioManager;

        public PhoneStatusSnapshot? LastPhoneStatus { get; private set; }
        public event Action<PhoneStatusSnapshot>? PhoneStatusChanged;

        public StatusPlugin(ConnectionManager connectionManager, AudioManager audioManager)
        {
            _connectionManager = connectionManager ?? throw new ArgumentNullException(nameof(connectionManager));
            _audioManager = audioManager ?? throw new ArgumentNullException(nameof(audioManager));
        }

        public Task InitializeAsync() => Task.CompletedTask;

        public Task HandlePacketAsync(DeviceConnection connection, Packet packet)
        {
            switch (packet.Type)
            {
                case PacketTypes.StatusRequest:
                    SendPcStatus(connection);
                    break;

                case PacketTypes.StatusPhone:
                    HandlePhoneStatus(packet);
                    break;
            }

            return Task.CompletedTask;
        }

        private void SendPcStatus(DeviceConnection connection)
        {
            var snap = SystemInfo.GetSnapshot();
            var audio = _audioManager.GetCurrentState();

            var body = JsonSerializer.SerializeToElement(new
            {
                name = snap.PcName,
                ip = snap.LocalIp,
                user = snap.LoggedInUser,
                uptime = snap.UptimeSeconds,
                cpu = snap.CpuUsagePercent,
                ram = new
                {
                    totalMb = snap.Ram.TotalMb,
                    usedMb = snap.Ram.UsedMb,
                    percent = snap.Ram.PercentUsed
                },
                battery = new
                {
                    level = snap.Battery.Level,
                    charging = snap.Battery.IsCharging,
                    hasBattery = snap.Battery.HasBattery
                },
                volume = new
                {
                    level = audio.MasterLevel,
                    muted = audio.MasterMuted
                },
                os = snap.OsVersion
            });

            connection.Send(new Packet { Type = PacketTypes.StatusPc, Body = body });
        }

        private void HandlePhoneStatus(Packet packet)
        {
            try
            {
                var body = packet.Body;
                string name = body.TryGetProperty("name", out var nP) ? nP.GetString() ?? "Phone" : "Phone";

                int bLevel = 0;
                bool bCharging = false;
                if (body.TryGetProperty("battery", out var bProp))
                {
                    bLevel = bProp.TryGetProperty("level", out var blP) && blP.TryGetInt32(out var blV) ? blV : 0;
                    bCharging = bProp.TryGetProperty("charging", out var bcP) && bcP.GetBoolean();
                }

                string netType = "Unknown";
                int signal = 0;
                string wifi = "";
                if (body.TryGetProperty("network", out var netProp))
                {
                    netType = netProp.TryGetProperty("type", out var ntP) ? ntP.GetString() ?? "" : "";
                    signal = netProp.TryGetProperty("signalStrength", out var ssP) && ssP.TryGetInt32(out var ssV) ? ssV : 0;
                    wifi = netProp.TryGetProperty("wifiName", out var wnP) ? wnP.GetString() ?? "" : "";
                }

                long free = body.TryGetProperty("storageFree", out var sfP) && sfP.TryGetInt64(out var sfV) ? sfV : 0;
                long total = body.TryGetProperty("storageTotal", out var stP) && stP.TryGetInt64(out var stV) ? stV : 0;

                var snapshot = new PhoneStatusSnapshot(
                    DeviceName: name,
                    BatteryLevel: bLevel,
                    IsCharging: bCharging,
                    NetworkType: netType,
                    SignalStrength: signal,
                    WifiName: wifi,
                    StorageFreeBytes: free,
                    StorageTotalBytes: total,
                    TimestampMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                );

                LastPhoneStatus = snapshot;
                PhoneStatusChanged?.Invoke(snapshot);
                FileLogger.Debug("StatusPlugin", $"Updated phone status: Battery {bLevel}%, Wi-Fi '{wifi}'");
            }
            catch (Exception ex)
            {
                FileLogger.Warning("StatusPlugin", $"Error parsing phone status: {ex.Message}");
            }
        }

        public void RequestPhoneStatus(string deviceId)
        {
            _connectionManager.Send(deviceId, new Packet { Type = PacketTypes.StatusRequest, Body = JsonSerializer.SerializeToElement(new { }) });
        }

        public Task ShutdownAsync() => Task.CompletedTask;
    }
}
