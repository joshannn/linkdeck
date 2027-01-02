using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LinkDeck.Core.Helpers;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Plugins
{
    public record PhoneVolumeStreams(int Media, int Ring, int Alarm, string RingerMode);

    /// <summary>
    /// Handles bi-directional volume control:
    /// - Exposes PC master and per-app audio sessions to phone
    /// - Enables PC to query and adjust phone media, ring, and alarm streams
    /// </summary>
    public class VolumePlugin : IPlugin
    {
        public string Name => "volume";
        public string PacketTypePrefix => "linkdeck.volume.";

        private readonly AudioManager _audioManager;
        private readonly ConnectionManager _connectionManager;
        private readonly System.Threading.Timer _stateBroadcastTimer;

        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<DeviceConnection, PhoneVolumeStreams> _phoneStates = new();
        public PhoneVolumeStreams? GetPhoneVolumeStreams(DeviceConnection peer) =>
            _phoneStates.TryGetValue(peer, out var value) ? value : null;
        public event Action<DeviceConnection, PhoneVolumeStreams>? PhoneVolumeChanged;

        public VolumePlugin(AudioManager audioManager, ConnectionManager connectionManager)
        {
            _audioManager = audioManager ?? throw new ArgumentNullException(nameof(audioManager));
            _connectionManager = connectionManager ?? throw new ArgumentNullException(nameof(connectionManager));
            _stateBroadcastTimer = new System.Threading.Timer(_ => BroadcastPcVolumeState(), null, Timeout.Infinite, Timeout.Infinite);
        }

        public Task InitializeAsync()
        {
            _audioManager.VolumeChanged += OnPcVolumeChanged;
            return Task.CompletedTask;
        }

        public Task HandlePacketAsync(DeviceConnection connection, Packet packet)
        {
            switch (packet.Type)
            {
                case PacketTypes.VolumeRequest:
                    SendPcVolumeState(connection);
                    break;

                case PacketTypes.VolumeSet:
                    HandleVolumeSet(connection, packet);
                    break;

                case PacketTypes.VolumeState:
                    HandlePhoneVolumeState(connection, packet);
                    break;
            }

            return Task.CompletedTask;
        }

        private void SendPcVolumeState(DeviceConnection connection)
        {
            connection.Send(CreatePcVolumeStatePacket());
        }

        private void OnPcVolumeChanged()
        {
            // Coalesce rapid slider updates so the host does not rebuild and broadcast the
            // complete audio mixer snapshot for every pointer sample.
            try { _stateBroadcastTimer.Change(60, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }

        private void BroadcastPcVolumeState()
        {
            _connectionManager.Broadcast(CreatePcVolumeStatePacket());
        }

        private Packet CreatePcVolumeStatePacket()
        {
            var state = _audioManager.GetCurrentState();
            var body = JsonSerializer.SerializeToElement(new
            {
                master = new { level = state.MasterLevel, muted = state.MasterMuted },
                // Keep collection property names aligned with the Android wire contract.
                apps = state.AppSessions.Select(app => new
                {
                    name = app.Name,
                    pid = app.Pid,
                    level = app.Level,
                    muted = app.Muted
                }),
                outputs = state.OutputDevices.Select(device => new
                {
                    deviceId = device.Id,
                    name = device.Name,
                    isDefault = device.IsDefault
                }),
                micMuted = state.MicMuted
            });

            return new Packet { Type = PacketTypes.VolumeState, Body = body };
        }

        private void HandleVolumeSet(DeviceConnection connection, Packet packet)
        {
            var body = packet.Body;
            if (!body.TryGetProperty("target", out var targetProp)) return;
            string target = targetProp.GetString()?.ToLowerInvariant() ?? "";

            if (target == "output")
            {
                FileLogger.Info("VolumePlugin", $"Received output switch payload from '{connection.RemoteDeviceName}': {body.GetRawText()}");
            }

            int level = body.TryGetProperty("level", out var lProp) && lProp.TryGetInt32(out var lVal) ? lVal : -1;
            bool? muted = body.TryGetProperty("muted", out var mProp) && (mProp.ValueKind == JsonValueKind.True || mProp.ValueKind == JsonValueKind.False)
                ? mProp.GetBoolean()
                : null;

            if (target == "master")
            {
                if (level >= 0)
                {
                    _audioManager.SetMasterVolume(level, muted);
                }
                else if (muted.HasValue)
                {
                    _audioManager.SetMasterVolume(_audioManager.GetCurrentState().MasterLevel, muted.Value);
                }
            }
            else if (target == "app")
            {
                if (body.TryGetProperty("id", out var idProp) && idProp.TryGetInt32(out var pid))
                {
                    if (level >= 0)
                    {
                        _audioManager.SetAppVolume(pid, level, muted);
                    }
                    else if (muted.HasValue)
                    {
                        var cur = _audioManager.GetCurrentState().AppSessions.Find(a => a.Pid == pid)?.Level ?? 100;
                        _audioManager.SetAppVolume(pid, cur, muted.Value);
                    }
                }
            }
            else if (target == "output")
            {
                if (body.TryGetProperty("deviceId", out var idProp) || body.TryGetProperty("id", out idProp))
                {
                    var devId = idProp.GetString();
                    if (!string.IsNullOrEmpty(devId))
                    {
                        bool switched = _audioManager.SetDefaultOutputDevice(devId);
                        FileLogger.Info("VolumePlugin", $"Output switch request for exact device ID '{devId}' completed={switched}.");
                    }
                }
                // Return the authoritative device list/default state even if Windows rejected the request.
                SendPcVolumeState(connection);
            }
        }

        private void HandlePhoneVolumeState(DeviceConnection connection, Packet packet)
        {
            try
            {
                if (packet.Body.TryGetProperty("streams", out var sProp))
                {
                    int media = sProp.TryGetProperty("media", out var m) && m.TryGetInt32(out var mv) ? mv : 0;
                    int ring = sProp.TryGetProperty("ring", out var r) && r.TryGetInt32(out var rv) ? rv : 0;
                    int alarm = sProp.TryGetProperty("alarm", out var a) && a.TryGetInt32(out var av) ? av : 0;
                    string mode = sProp.TryGetProperty("ringerMode", out var rm) ? rm.GetString() ?? "normal" : "normal";

                    var streams = new PhoneVolumeStreams(media, ring, alarm, mode);
                    _phoneStates.AddOrUpdate(connection, streams);
                    PhoneVolumeChanged?.Invoke(connection, streams);
                }
            }
            catch (Exception ex)
            {
                FileLogger.Warning("VolumePlugin", $"Error parsing phone volume state: {ex.Message}");
            }
        }

        public void SetPhoneVolumeStream(string deviceId, string streamType, int level, string? ringerMode = null)
        {
            var body = JsonSerializer.SerializeToElement(new
            {
                target = "stream",
                id = streamType, // "media", "ring", "alarm"
                level = level,
                ringerMode = ringerMode
            });
            _connectionManager.Send(deviceId, new Packet { Type = PacketTypes.VolumeSet, Body = body });
        }

        public Task ShutdownAsync()
        {
            _audioManager.VolumeChanged -= OnPcVolumeChanged;
            _stateBroadcastTimer.Dispose();
            return Task.CompletedTask;
        }
    }
}
