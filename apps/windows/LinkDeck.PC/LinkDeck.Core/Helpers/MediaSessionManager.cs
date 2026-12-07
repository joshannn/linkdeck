using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.Media;
using Windows.Media.Control;
using Windows.Storage.Streams;
using LinkDeck.Core.Logging;

namespace LinkDeck.Core.Helpers
{
    public record PlayerInfo(string Id, string Name, bool IsActive);

    public record MediaStateSnapshot(
        string Title,
        string Artist,
        string Album,
        string AppName,
        long PositionMs,
        long DurationMs,
        bool IsPlaying,
        bool? Shuffle,
        string? Repeat,
        double? PlaybackSpeed,
        List<PlayerInfo> Players,
        string ActivePlayerId,
        bool AlbumArtAvailable
    );

    /// <summary>
    /// Wraps Windows System Media Transport Controls (SMTC) using WinRT GlobalSystemMediaTransportControlsSessionManager.
    /// Provides full bi-directional control, multi-player switching, timeline updates, and thumbnail extraction.
    /// </summary>
    public class MediaSessionManager : IDisposable
    {
        private GlobalSystemMediaTransportControlsSessionManager? _sessionManager;
        private GlobalSystemMediaTransportControlsSession? _currentSession;
        private string? _selectedPlayerId;
        private byte[]? _cachedAlbumArtBytes;
        private readonly object _lock = new();

        public event Action<MediaStateSnapshot>? StateChanged;

        public async Task InitializeAsync()
        {
            try
            {
                _sessionManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                if (_sessionManager != null)
                {
                    _sessionManager.CurrentSessionChanged += OnCurrentSessionChanged;
                    _sessionManager.SessionsChanged += OnSessionsChanged;
                    UpdateCurrentSession();
                    FileLogger.Info("MediaSessionManager", "Windows SMTC session manager initialized successfully");
                }
            }
            catch (Exception ex)
            {
                FileLogger.Warning("MediaSessionManager", "Failed to initialize Windows SMTC session manager", ex);
            }
        }

        private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
        {
            lock (_lock)
            {
                if (string.IsNullOrEmpty(_selectedPlayerId))
                {
                    UpdateCurrentSession();
                }
            }
        }

        private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
        {
            lock (_lock)
            {
                UpdateCurrentSession();
            }
        }

        private void UpdateCurrentSession()
        {
            if (_sessionManager == null) return;

            try
            {
                var sessions = _sessionManager.GetSessions();
                GlobalSystemMediaTransportControlsSession? target = null;

                if (!string.IsNullOrEmpty(_selectedPlayerId))
                {
                    target = sessions.FirstOrDefault(s => s.SourceAppUserModelId == _selectedPlayerId);
                }

                target ??= _sessionManager.GetCurrentSession() ?? sessions.FirstOrDefault();

                if (_currentSession != target)
                {
                    UnsubscribeFromSession(_currentSession);
                    _currentSession = target;
                    SubscribeToSession(_currentSession);
                }

                _ = NotifyStateAsync();
            }
            catch (Exception ex)
            {
                FileLogger.Warning("MediaSessionManager", "Error updating current session", ex);
            }
        }

        private void SubscribeToSession(GlobalSystemMediaTransportControlsSession? session)
        {
            if (session == null) return;
            try
            {
                session.PlaybackInfoChanged += OnPlaybackInfoChanged;
                session.MediaPropertiesChanged += OnMediaPropertiesChanged;
                session.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
            }
            catch (Exception ex)
            {
                FileLogger.Warning("MediaSessionManager", "Error subscribing to session events", ex);
            }
        }

        private void UnsubscribeFromSession(GlobalSystemMediaTransportControlsSession? session)
        {
            if (session == null) return;
            try
            {
                session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
                session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                session.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
            }
            catch
            {
            }
        }

        private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) => _ = NotifyStateAsync();
        private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) => _ = NotifyStateAsync();
        private void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args) => _ = NotifyStateAsync();

        public async Task<MediaStateSnapshot> GetCurrentStateAsync()
        {
            var players = new List<PlayerInfo>();
            string activeId = _selectedPlayerId ?? "";

            if (_sessionManager != null)
            {
                try
                {
                    var sessions = _sessionManager.GetSessions();
                    foreach (var s in sessions)
                    {
                        var name = Path.GetFileNameWithoutExtension(s.SourceAppUserModelId);
                        players.Add(new PlayerInfo(s.SourceAppUserModelId, name, s == _currentSession));
                    }
                }
                catch { }
            }

            if (_currentSession == null)
            {
                return new MediaStateSnapshot(
                    Title: "No media playing",
                    Artist: "",
                    Album: "",
                    AppName: "",
                    PositionMs: 0,
                    DurationMs: 0,
                    IsPlaying: false,
                    Shuffle: null,
                    Repeat: null,
                    PlaybackSpeed: 1.0,
                    Players: players,
                    ActivePlayerId: activeId,
                    AlbumArtAvailable: false
                );
            }

            string title = "";
            string artist = "";
            string album = "";
            string appName = Path.GetFileNameWithoutExtension(_currentSession.SourceAppUserModelId);
            bool hasAlbumArt = false;

            try
            {
                var mediaProps = await _currentSession.TryGetMediaPropertiesAsync();
                if (mediaProps != null)
                {
                    title = mediaProps.Title ?? "";
                    artist = mediaProps.Artist ?? "";
                    album = mediaProps.AlbumTitle ?? "";

                    if (mediaProps.Thumbnail != null)
                    {
                        hasAlbumArt = true;
                        _ = CacheAlbumArtAsync(mediaProps.Thumbnail);
                    }
                }
            }
            catch { }

            long posMs = 0;
            long durMs = 0;
            try
            {
                var timeline = _currentSession.GetTimelineProperties();
                if (timeline != null)
                {
                    posMs = (long)timeline.Position.TotalMilliseconds;
                    durMs = (long)timeline.EndTime.TotalMilliseconds;
                }
            }
            catch { }

            bool isPlaying = false;
            bool? shuffle = null;
            string? repeat = null;
            double? speed = 1.0;

            try
            {
                var pb = _currentSession.GetPlaybackInfo();
                if (pb != null)
                {
                    isPlaying = pb.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    shuffle = pb.IsShuffleActive;
                    repeat = pb.AutoRepeatMode?.ToString();
                    speed = pb.PlaybackRate;
                }
            }
            catch { }

            return new MediaStateSnapshot(
                Title: title,
                Artist: artist,
                Album: album,
                AppName: appName,
                PositionMs: posMs,
                DurationMs: durMs,
                IsPlaying: isPlaying,
                Shuffle: shuffle,
                Repeat: repeat,
                PlaybackSpeed: speed,
                Players: players,
                ActivePlayerId: _currentSession.SourceAppUserModelId,
                AlbumArtAvailable: hasAlbumArt
            );
        }

        private async Task CacheAlbumArtAsync(IRandomAccessStreamReference thumbRef)
        {
            try
            {
                using var stream = await thumbRef.OpenReadAsync();
                using var ms = new MemoryStream();
                using var winStream = stream.AsStreamForRead();
                await winStream.CopyToAsync(ms);
                var bytes = ms.ToArray();

                if (bytes.Length <= 524288) // 512 KB cap
                {
                    lock (_lock)
                    {
                        _cachedAlbumArtBytes = bytes;
                    }
                }
            }
            catch (Exception ex)
            {
                FileLogger.Debug("MediaSessionManager", $"Failed to read album art stream: {ex.Message}");
            }
        }

        public byte[]? GetCachedAlbumArt()
        {
            lock (_lock)
            {
                return _cachedAlbumArtBytes;
            }
        }

        public async Task NotifyStateAsync()
        {
            try
            {
                var state = await GetCurrentStateAsync();
                StateChanged?.Invoke(state);
            }
            catch (Exception ex)
            {
                FileLogger.Debug("MediaSessionManager", $"NotifyState error: {ex.Message}");
            }
        }

        public void SelectPlayer(string playerId)
        {
            lock (_lock)
            {
                _selectedPlayerId = playerId;
                UpdateCurrentSession();
            }
        }

        public async Task<bool> PlayAsync() => _currentSession != null && await _currentSession.TryPlayAsync();
        public async Task<bool> PauseAsync() => _currentSession != null && await _currentSession.TryPauseAsync();
        public async Task<bool> TogglePlayPauseAsync() => _currentSession != null && await _currentSession.TryTogglePlayPauseAsync();
        public async Task<bool> StopAsync() => _currentSession != null && await _currentSession.TryStopAsync();
        public async Task<bool> NextAsync() => _currentSession != null && await _currentSession.TrySkipNextAsync();
        public async Task<bool> PreviousAsync() => _currentSession != null && await _currentSession.TrySkipPreviousAsync();

        public async Task<bool> SeekAsync(long positionMs)
        {
            if (_currentSession == null) return false;
            try
            {
                long ticks = positionMs * 10000L; // 1 ms = 10,000 ticks (100ns units)
                return await _currentSession.TryChangePlaybackPositionAsync(ticks);
            }
            catch
            {
                return false;
            }
        }

        public async Task<bool> SeekByAsync(long deltaMs)
        {
            if (_currentSession == null) return false;
            try
            {
                var timeline = _currentSession.GetTimelineProperties();
                if (timeline == null) return false;

                long requestedTicks = timeline.Position.Ticks + TimeSpan.FromMilliseconds(deltaMs).Ticks;
                long minTicks = Math.Max(0, timeline.MinSeekTime.Ticks);
                long maxTicks = timeline.MaxSeekTime > timeline.MinSeekTime
                    ? timeline.MaxSeekTime.Ticks
                    : timeline.EndTime.Ticks;
                if (maxTicks > minTicks)
                    requestedTicks = Math.Min(requestedTicks, maxTicks);
                requestedTicks = Math.Max(requestedTicks, minTicks);

                return await _currentSession.TryChangePlaybackPositionAsync(requestedTicks);
            }
            catch (Exception ex)
            {
                FileLogger.Debug("MediaSessionManager", $"Relative seek failed: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> SetShuffleAsync(bool active)
        {
            return _currentSession != null && await _currentSession.TryChangeShuffleActiveAsync(active);
        }

        public async Task<bool> SetRepeatAsync(string mode)
        {
            if (_currentSession == null) return false;
            if (Enum.TryParse<MediaPlaybackAutoRepeatMode>(mode, true, out var repeatMode))
            {
                return await _currentSession.TryChangeAutoRepeatModeAsync(repeatMode);
            }
            return false;
        }

        public async Task<bool> SetPlaybackSpeedAsync(double speed)
        {
            return _currentSession != null && await _currentSession.TryChangePlaybackRateAsync(speed);
        }

        public void Dispose()
        {
            lock (_lock)
            {
                UnsubscribeFromSession(_currentSession);
                _currentSession = null;
                if (_sessionManager != null)
                {
                    try
                    {
                        _sessionManager.CurrentSessionChanged -= OnCurrentSessionChanged;
                        _sessionManager.SessionsChanged -= OnSessionsChanged;
                    }
                    catch { }
                    _sessionManager = null;
                }
            }
            GC.SuppressFinalize(this);
        }
    }
}
