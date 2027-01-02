using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using LinkDeck.Core.Helpers;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Plugins
{
    /// <summary>
    /// Handles bi-directional media control:
    /// 1. Exposes Windows PC SMTC playback to phone with live sync and album art serving.
    /// 2. Receives and tracks phone media playback state for the PC tray controller flyout.
    /// </summary>
    public class MediaPlugin : IPlugin
    {
        public string Name => "media";
        public string PacketTypePrefix => "linkdeck.media.";

        private readonly MediaSessionManager _mediaSessionManager;
        private readonly ConnectionManager _connectionManager;
        private readonly FileTransferManager _fileTransferManager;

        // Tracks what is currently playing on the phone
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<DeviceConnection, MediaStateSnapshot> _phoneStates = new();
        public MediaStateSnapshot? GetPhoneMediaState(DeviceConnection peer) =>
            _phoneStates.TryGetValue(peer, out var value) ? value : null;
        public event Action<DeviceConnection, MediaStateSnapshot>? PhoneMediaStateChanged;

        public MediaPlugin(
            MediaSessionManager mediaSessionManager,
            ConnectionManager connectionManager,
            FileTransferManager fileTransferManager)
        {
            _mediaSessionManager = mediaSessionManager ?? throw new ArgumentNullException(nameof(mediaSessionManager));
            _connectionManager = connectionManager ?? throw new ArgumentNullException(nameof(connectionManager));
            _fileTransferManager = fileTransferManager ?? throw new ArgumentNullException(nameof(fileTransferManager));
        }

        public Task InitializeAsync()
        {
            _mediaSessionManager.StateChanged += OnPcMediaStateChanged;
            return Task.CompletedTask;
        }

        public async Task HandlePacketAsync(DeviceConnection connection, Packet packet)
        {
            switch (packet.Type)
            {
                case PacketTypes.MediaRequest:
                    await SendPcMediaStateAsync(connection).ConfigureAwait(false);
                    break;

                case PacketTypes.MediaCommand:
                    await HandleMediaCommandAsync(connection, packet).ConfigureAwait(false);
                    break;

                case PacketTypes.MediaAlbumArt:
                    await ServePcAlbumArtAsync(connection).ConfigureAwait(false);
                    break;

                case PacketTypes.MediaState:
                    // Received media state from the phone (phone media playing)
                    HandlePhoneMediaState(connection, packet);
                    break;
            }
        }

        private async Task SendPcMediaStateAsync(DeviceConnection connection)
        {
            var state = await _mediaSessionManager.GetCurrentStateAsync().ConfigureAwait(false);
            var body = JsonSerializer.SerializeToElement(new
            {
                title = state.Title,
                artist = state.Artist,
                album = state.Album,
                app = state.AppName,
                position = state.PositionMs,
                duration = state.DurationMs,
                playing = state.IsPlaying,
                shuffle = state.Shuffle,
                repeat = state.Repeat,
                speed = state.PlaybackSpeed,
                players = state.Players.Select(player => new
                {
                    id = player.Id,
                    name = player.Name,
                    isActive = player.IsActive,
                    title = player.Title,
                    artist = player.Artist,
                    album = player.Album,
                    position = player.PositionMs,
                    duration = player.DurationMs,
                    playing = player.IsPlaying,
                    albumArtAvailable = player.AlbumArtAvailable
                }),
                activePlayer = state.ActivePlayerId,
                albumArtAvailable = state.AlbumArtAvailable
            });

            connection.Send(new Packet { Type = PacketTypes.MediaState, Body = body });
        }

        private void OnPcMediaStateChanged(MediaStateSnapshot state)
        {
            var body = JsonSerializer.SerializeToElement(new
            {
                title = state.Title,
                artist = state.Artist,
                album = state.Album,
                app = state.AppName,
                position = state.PositionMs,
                duration = state.DurationMs,
                playing = state.IsPlaying,
                shuffle = state.Shuffle,
                repeat = state.Repeat,
                speed = state.PlaybackSpeed,
                players = state.Players.Select(player => new
                {
                    id = player.Id,
                    name = player.Name,
                    isActive = player.IsActive,
                    title = player.Title,
                    artist = player.Artist,
                    album = player.Album,
                    position = player.PositionMs,
                    duration = player.DurationMs,
                    playing = player.IsPlaying,
                    albumArtAvailable = player.AlbumArtAvailable
                }),
                activePlayer = state.ActivePlayerId,
                albumArtAvailable = state.AlbumArtAvailable
            });

            _connectionManager.Broadcast(new Packet { Type = PacketTypes.MediaState, Body = body });
        }

        private async Task HandleMediaCommandAsync(DeviceConnection connection, Packet packet)
        {
            if (!packet.Body.TryGetProperty("action", out var actionProp)) return;
            var action = actionProp.GetString()?.ToLowerInvariant();

            FileLogger.Debug("MediaPlugin", $"Executing media command: {action}");

            switch (action)
            {
                case "play":
                    await _mediaSessionManager.PlayAsync();
                    break;
                case "pause":
                    await _mediaSessionManager.PauseAsync();
                    break;
                case "toggle":
                    await _mediaSessionManager.TogglePlayPauseAsync();
                    break;
                case "stop":
                    await _mediaSessionManager.StopAsync();
                    break;
                case "next":
                    await _mediaSessionManager.NextAsync();
                    break;
                case "previous":
                    await _mediaSessionManager.PreviousAsync();
                    break;
                case "seek":
                    if (packet.Body.TryGetProperty("value", out var seekVal) && seekVal.TryGetInt64(out var posMs))
                    {
                        await _mediaSessionManager.SeekAsync(posMs);
                    }
                    break;
                case "seekby":
                    if (packet.Body.TryGetProperty("value", out var seekByVal) && seekByVal.TryGetInt64(out var deltaMs))
                    {
                        await _mediaSessionManager.SeekByAsync(deltaMs);
                    }
                    break;
                case "shuffle":
                    if (packet.Body.TryGetProperty("value", out var shufVal))
                    {
                        await _mediaSessionManager.SetShuffleAsync(shufVal.GetBoolean());
                    }
                    break;
                case "repeat":
                    if (packet.Body.TryGetProperty("value", out var repVal))
                    {
                        await _mediaSessionManager.SetRepeatAsync(repVal.GetString() ?? "");
                    }
                    break;
                case "speed":
                    if (packet.Body.TryGetProperty("value", out var spdVal) && spdVal.TryGetDouble(out var spd))
                    {
                        await _mediaSessionManager.SetPlaybackSpeedAsync(spd);
                    }
                    break;
                case "selectplayer":
                    if (packet.Body.TryGetProperty("value", out var pVal))
                    {
                        _mediaSessionManager.SelectPlayer(pVal.GetString() ?? "");
                    }
                    break;
            }

            // Immediately broadcast new state after command
            await _mediaSessionManager.NotifyStateAsync();
        }

        private async Task ServePcAlbumArtAsync(DeviceConnection connection)
        {
            var artBytes = _mediaSessionManager.GetCachedAlbumArt();
            if (artBytes == null || artBytes.Length == 0) return;

            string transferId = Guid.NewGuid().ToString("N");
            var ms = new MemoryStream(artBytes);

            var (port, checksum) = await _fileTransferManager.StartSendSessionAsync(
                transferId: transferId,
                sourceStream: ms,
                totalBytes: artBytes.Length,
                fileName: "album_art.jpg",
                peer: connection, packetType: PacketTypes.MediaAlbumArt
            ).ConfigureAwait(false);

            connection.Send(new Packet
            {
                Type = PacketTypes.MediaAlbumArt,
                Body = JsonSerializer.SerializeToElement(new { transferId }),
                PayloadSize = artBytes.Length,
                PayloadPort = port,
                PayloadChecksum = checksum
            });
        }

        private void HandlePhoneMediaState(DeviceConnection connection, Packet packet)
        {
            try
            {
                var body = packet.Body;
                string title = body.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                string artist = body.TryGetProperty("artist", out var a) ? a.GetString() ?? "" : "";
                string album = body.TryGetProperty("album", out var al) ? al.GetString() ?? "" : "";
                string app = body.TryGetProperty("app", out var ap) ? ap.GetString() ?? "" : "";
                long pos = body.TryGetProperty("position", out var po) && po.TryGetInt64(out var pVal) ? pVal : 0;
                long dur = body.TryGetProperty("duration", out var du) && du.TryGetInt64(out var dVal) ? dVal : 0;
                bool playing = body.TryGetProperty("playing", out var pl) && pl.GetBoolean();
                bool hasArt = body.TryGetProperty("albumArtAvailable", out var aa) && aa.GetBoolean();

                var snapshot = new MediaStateSnapshot(
                    Title: title,
                    Artist: artist,
                    Album: album,
                    AppName: app,
                    PositionMs: pos,
                    DurationMs: dur,
                    IsPlaying: playing,
                    Shuffle: null,
                    Repeat: null,
                    PlaybackSpeed: 1.0,
                    Players: new System.Collections.Generic.List<PlayerInfo>(),
                    ActivePlayerId: app,
                    AlbumArtAvailable: hasArt
                );

                _phoneStates.AddOrUpdate(connection, snapshot);
                PhoneMediaStateChanged?.Invoke(connection, snapshot);
            }
            catch (Exception ex)
            {
                FileLogger.Warning("MediaPlugin", $"Error parsing phone media state: {ex.Message}");
            }
        }

        // --- Commands sent from PC to Phone Media Player ---

        public void SendCommandToPhone(string deviceId, string action, object? value = null)
        {
            var body = JsonSerializer.SerializeToElement(new { action, value });
            _connectionManager.Send(deviceId, new Packet { Type = PacketTypes.MediaCommand, Body = body });
        }

        public Task ShutdownAsync()
        {
            _mediaSessionManager.StateChanged -= OnPcMediaStateChanged;
            return Task.CompletedTask;
        }
    }
}
