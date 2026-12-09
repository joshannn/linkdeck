using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media;
using Windows.Media.Control;
using Windows.Storage.Streams;
using LinkDeck.Core.Logging;

namespace LinkDeck.Core.Helpers
{
    public record PlayerInfo(
        string Id,
        string Name,
        bool IsActive,
        string Title = "",
        string Artist = "",
        string Album = "",
        long PositionMs = 0,
        long DurationMs = 0,
        bool IsPlaying = false,
        bool AlbumArtAvailable = false);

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
        private string? _currentBrowserSourceId;
        private string? _selectedPlayerId;
        private bool _hasManualSelection;
        private long _nextSourceNumber;
        private readonly Dictionary<GlobalSystemMediaTransportControlsSession, string> _sourceIds = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<GlobalSystemMediaTransportControlsSession> _subscribedSessions = new(ReferenceEqualityComparer.Instance);
        private readonly BrowserMediaBridge? _browserMediaBridge;
        private byte[]? _cachedAlbumArtBytes;
        private readonly object _lock = new();

        public event Action<MediaStateSnapshot>? StateChanged;

        public MediaSessionManager(BrowserMediaBridge? browserMediaBridge = null)
        {
            _browserMediaBridge = browserMediaBridge;
            if (_browserMediaBridge is not null)
                _browserMediaBridge.SourcesChanged += OnBrowserSourcesChanged;
        }

        private void OnBrowserSourcesChanged() => _ = NotifyStateAsync();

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
                if (_hasManualSelection) return;
            }
            UpdateCurrentSession();
        }

        private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
        {
            UpdateCurrentSession();
        }

        private void UpdateCurrentSession()
        {
            if (_sessionManager == null) return;

            try
            {
                var sessions = _sessionManager.GetSessions().ToList();
                GlobalSystemMediaTransportControlsSession? target = null;

                lock (_lock)
                {
                    ReconcileNativeSessions(sessions);
                    bool browserSelectionAvailable = false;

                    if (_hasManualSelection && !string.IsNullOrEmpty(_selectedPlayerId))
                    {
                        if (_selectedPlayerId.StartsWith("browser:", StringComparison.Ordinal))
                        {
                            browserSelectionAvailable = _browserMediaBridge?.GetSources().Any(source => source.Id == _selectedPlayerId) == true;
                            if (browserSelectionAvailable)
                            {
                                _currentBrowserSourceId = _selectedPlayerId;
                                target = null;
                            }
                            else
                            {
                                _hasManualSelection = false;
                                _selectedPlayerId = null;
                                _currentBrowserSourceId = null;
                            }
                        }
                        else
                        {
                            target = sessions.FirstOrDefault(s => GetSourceId(s) == _selectedPlayerId);
                            if (target == null)
                            {
                                _hasManualSelection = false;
                                _selectedPlayerId = null;
                            }
                        }
                    }

                    if (!browserSelectionAvailable)
                    {
                        target ??= _sessionManager.GetCurrentSession();
                        target ??= sessions.FirstOrDefault(IsSessionPlaying);
                        target ??= sessions.FirstOrDefault(IsSessionPaused);
                        target ??= sessions.FirstOrDefault();
                        _currentBrowserSourceId = null;
                    }

                    if (!ReferenceEquals(_currentSession, target))
                    {
                        _currentSession = target;
                        _cachedAlbumArtBytes = null;
                    }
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
            lock (_lock)
            {
                GetSourceId(session);
                if (!_subscribedSessions.Add(session)) return;
            }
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
            lock (_lock)
            {
                _subscribedSessions.Remove(session);
                if (_sourceIds.TryGetValue(session, out var sourceId))
                {
                    _sourceIds.Remove(session);
                    if (_selectedPlayerId == sourceId)
                    {
                        _selectedPlayerId = null;
                        _hasManualSelection = false;
                    }
                }
            }
        }

        private void ReconcileNativeSessions(IReadOnlyCollection<GlobalSystemMediaTransportControlsSession> sessions)
        {
            var live = new HashSet<GlobalSystemMediaTransportControlsSession>(sessions, ReferenceEqualityComparer.Instance);
            foreach (var removed in _subscribedSessions.Where(session => !live.Contains(session)).ToList())
            {
                UnsubscribeFromSession(removed);
            }

            foreach (var session in sessions)
            {
                GetSourceId(session);
                SubscribeToSession(session);
            }
        }

        private string GetSourceId(GlobalSystemMediaTransportControlsSession session)
        {
            lock (_lock)
            {
                if (!_sourceIds.TryGetValue(session, out var sourceId))
                {
                    sourceId = $"smtc:{Interlocked.Increment(ref _nextSourceNumber)}:{session.SourceAppUserModelId}";
                    _sourceIds[session] = sourceId;
                }
                return sourceId;
            }
        }

        private static bool IsSessionPlaying(GlobalSystemMediaTransportControlsSession session)
        {
            try { return session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; }
            catch { return false; }
        }

        private static bool IsSessionPaused(GlobalSystemMediaTransportControlsSession session)
        {
            try { return session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused; }
            catch { return false; }
        }

        private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) => _ = NotifyStateAsync();
        private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) => _ = NotifyStateAsync();
        private void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args) => _ = NotifyStateAsync();

        public async Task<MediaStateSnapshot> GetCurrentStateAsync()
        {
            var sessions = new List<GlobalSystemMediaTransportControlsSession>();
            var browserSources = _browserMediaBridge?.GetSources() ?? Array.Empty<BrowserMediaSource>();
            GlobalSystemMediaTransportControlsSession? selectedSession = null;
            BrowserMediaSource? selectedBrowser = null;
            string activeId = "";
            try
            {
                if (_sessionManager != null) sessions = _sessionManager.GetSessions().ToList();
                lock (_lock)
                {
                    ReconcileNativeSessions(sessions);
                    if (_hasManualSelection && !string.IsNullOrEmpty(_selectedPlayerId))
                    {
                        if (_selectedPlayerId.StartsWith("browser:", StringComparison.Ordinal))
                        {
                            selectedBrowser = browserSources.FirstOrDefault(source => source.Id == _selectedPlayerId);
                        }
                        else
                        {
                            selectedSession = sessions.FirstOrDefault(session => GetSourceId(session) == _selectedPlayerId);
                        }

                        if (selectedSession is null && selectedBrowser is null)
                        {
                            _hasManualSelection = false;
                            _selectedPlayerId = null;
                        }
                    }

                    if (selectedSession is null && selectedBrowser is null)
                    {
                        selectedSession = _sessionManager?.GetCurrentSession();
                        selectedSession ??= sessions.FirstOrDefault(IsSessionPlaying);
                        selectedSession ??= sessions.FirstOrDefault(IsSessionPaused);
                        selectedSession ??= sessions.FirstOrDefault();
                        if (selectedSession is null)
                            selectedBrowser = browserSources.FirstOrDefault(source => source.IsPlaying) ?? browserSources.FirstOrDefault();
                    }

                    _currentSession = selectedSession;
                    if (_currentBrowserSourceId != selectedBrowser?.Id)
                        _cachedAlbumArtBytes = null;
                    _currentBrowserSourceId = selectedBrowser?.Id;
                    if (selectedSession != null)
                    {
                        activeId = GetSourceId(selectedSession);
                        if (!sessions.Contains(selectedSession)) sessions.Add(selectedSession);
                    }
                    else if (selectedBrowser is not null)
                    {
                        activeId = selectedBrowser.Id;
                    }
                }
            }
            catch (Exception ex)
            {
                FileLogger.Warning("MediaSessionManager", "Could not enumerate all native media sessions", ex);
            }

            var playerResults = await Task.WhenAll(sessions.Select(session => ReadPlayerInfoAsync(session, activeId)));
            var players = playerResults.Where(player => player != null).Cast<PlayerInfo>().ToList();
            players.AddRange(browserSources.Select(source => source.ToPlayerInfo(source.Id == activeId)));
            var selectedInfo = players.FirstOrDefault(player => player.IsActive);

            GlobalSystemMediaTransportControlsSessionPlaybackInfo? playback = null;
            bool hasAlbumArt = selectedInfo?.AlbumArtAvailable ?? false;
            if (selectedSession != null)
            {
                try
                {
                    playback = selectedSession.GetPlaybackInfo();
                    var selectedProperties = await selectedSession.TryGetMediaPropertiesAsync();
                    if (selectedProperties?.Thumbnail != null)
                    {
                        await CacheAlbumArtAsync(selectedProperties.Thumbnail, activeId);
                    }
                }
                catch (Exception ex)
                {
                    FileLogger.Debug("MediaSessionManager", $"Selected session details unavailable: {ex.Message}");
                }
            }

            return new MediaStateSnapshot(
                Title: selectedBrowser?.Title ?? selectedInfo?.Title ?? "No media playing",
                Artist: selectedBrowser?.Artist ?? selectedInfo?.Artist ?? "",
                Album: selectedBrowser?.Album ?? selectedInfo?.Album ?? "",
                AppName: selectedBrowser?.Name ?? selectedInfo?.Name ?? "",
                PositionMs: selectedBrowser?.PositionMs ?? selectedInfo?.PositionMs ?? 0,
                DurationMs: selectedBrowser?.DurationMs ?? selectedInfo?.DurationMs ?? 0,
                IsPlaying: selectedBrowser?.IsPlaying ?? selectedInfo?.IsPlaying ?? false,
                Shuffle: playback?.IsShuffleActive,
                Repeat: playback?.AutoRepeatMode?.ToString(),
                PlaybackSpeed: playback?.PlaybackRate ?? 1.0,
                Players: players,
                ActivePlayerId: activeId,
                AlbumArtAvailable: selectedBrowser is null && hasAlbumArt
            );
        }

        private async Task<PlayerInfo?> ReadPlayerInfoAsync(
            GlobalSystemMediaTransportControlsSession session,
            string activeId)
        {
            try
            {
                var playback = session.GetPlaybackInfo();
                var status = playback?.PlaybackStatus ?? GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed;
                if (status != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing &&
                    status != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)
                {
                    return null;
                }

                var properties = await session.TryGetMediaPropertiesAsync();
                var timeline = session.GetTimelineProperties();
                string sourceId = GetSourceId(session);
                string name = Path.GetFileNameWithoutExtension(session.SourceAppUserModelId);
                return new PlayerInfo(
                    Id: sourceId,
                    Name: string.IsNullOrWhiteSpace(name) ? "Windows media" : name,
                    IsActive: sourceId == activeId,
                    Title: properties?.Title ?? "",
                    Artist: properties?.Artist ?? "",
                    Album: properties?.AlbumTitle ?? "",
                    PositionMs: timeline == null ? 0 : (long)timeline.Position.TotalMilliseconds,
                    DurationMs: timeline == null ? 0 : (long)timeline.EndTime.TotalMilliseconds,
                    IsPlaying: status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                    AlbumArtAvailable: properties?.Thumbnail != null);
            }
            catch (Exception ex)
            {
                FileLogger.Debug("MediaSessionManager", $"Could not read one native media session: {ex.Message}");
                return null;
            }
        }

        private async Task CacheAlbumArtAsync(IRandomAccessStreamReference thumbRef, string sourceId)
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
                        if (_currentSession != null && GetSourceId(_currentSession) == sourceId)
                        {
                            _cachedAlbumArtBytes = bytes;
                        }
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
                _hasManualSelection = !string.IsNullOrWhiteSpace(playerId);
                _cachedAlbumArtBytes = null;
            }
            UpdateCurrentSession();
        }

        private async Task<bool> ExecuteSelectedAsync(
            string action,
            object? value,
            Func<GlobalSystemMediaTransportControlsSession, Task<bool>> nativeAction)
        {
            GlobalSystemMediaTransportControlsSession? nativeSession;
            string? browserSourceId;
            lock (_lock)
            {
                nativeSession = _currentSession;
                browserSourceId = _hasManualSelection && _selectedPlayerId?.StartsWith("browser:", StringComparison.Ordinal) == true
                    ? _selectedPlayerId
                    : nativeSession is null ? _currentBrowserSourceId : null;
            }

            if (browserSourceId is not null)
            {
                if (action is not ("play" or "pause" or "toggle" or "stop" or "next" or "previous" or "seek" or "seekby"))
                    return false;
                return _browserMediaBridge is not null && await _browserMediaBridge.SendCommandAsync(browserSourceId, action, value).ConfigureAwait(false);
            }
            if (nativeSession is null) return false;

            try { return await nativeAction(nativeSession).ConfigureAwait(false); }
            catch (Exception ex)
            {
                FileLogger.Warning("MediaSessionManager", $"Native media action '{action}' failed.", ex);
                return false;
            }
        }

        public Task<bool> PlayAsync() => ExecuteSelectedAsync("play", null, async session => await session.TryPlayAsync());
        public Task<bool> PauseAsync() => ExecuteSelectedAsync("pause", null, async session => await session.TryPauseAsync());
        public Task<bool> TogglePlayPauseAsync() => ExecuteSelectedAsync("toggle", null, async session => await session.TryTogglePlayPauseAsync());
        public Task<bool> StopAsync() => ExecuteSelectedAsync("stop", null, async session => await session.TryStopAsync());
        public Task<bool> NextAsync() => ExecuteSelectedAsync("next", null, async session => await session.TrySkipNextAsync());
        public Task<bool> PreviousAsync() => ExecuteSelectedAsync("previous", null, async session => await session.TrySkipPreviousAsync());

        public async Task<bool> SeekAsync(long positionMs)
        {
            var boundedPositionMs = Math.Max(0, positionMs);
            return await ExecuteSelectedAsync(
                "seek",
                boundedPositionMs,
                async session => await session.TryChangePlaybackPositionAsync(checked(boundedPositionMs * 10000L))).ConfigureAwait(false);
        }

        public async Task<bool> SeekByAsync(long deltaMs)
        {
            return await ExecuteSelectedAsync("seekby", deltaMs, session => SeekNativeByAsync(session, deltaMs)).ConfigureAwait(false);
        }

        private static async Task<bool> SeekNativeByAsync(GlobalSystemMediaTransportControlsSession session, long deltaMs)
        {
            var timeline = session.GetTimelineProperties();
            if (timeline == null) return false;

            long requestedTicks = timeline.Position.Ticks + TimeSpan.FromMilliseconds(deltaMs).Ticks;
            long minTicks = Math.Max(0, timeline.MinSeekTime.Ticks);
            long maxTicks = timeline.MaxSeekTime > timeline.MinSeekTime
                ? timeline.MaxSeekTime.Ticks
                : timeline.EndTime.Ticks;
            if (maxTicks > minTicks) requestedTicks = Math.Min(requestedTicks, maxTicks);
            requestedTicks = Math.Max(requestedTicks, minTicks);
            return await session.TryChangePlaybackPositionAsync(requestedTicks);
        }

        public async Task<bool> SetShuffleAsync(bool active)
        {
            return await ExecuteSelectedAsync("shuffle", active, async session => await session.TryChangeShuffleActiveAsync(active)).ConfigureAwait(false);
        }

        public async Task<bool> SetRepeatAsync(string mode)
        {
            if (Enum.TryParse<MediaPlaybackAutoRepeatMode>(mode, true, out var repeatMode))
            {
                return await ExecuteSelectedAsync("repeat", mode, async session => await session.TryChangeAutoRepeatModeAsync(repeatMode)).ConfigureAwait(false);
            }
            return false;
        }

        public async Task<bool> SetPlaybackSpeedAsync(double speed)
        {
            return await ExecuteSelectedAsync("speed", speed, async session => await session.TryChangePlaybackRateAsync(speed)).ConfigureAwait(false);
        }

        public void Dispose()
        {
            lock (_lock)
            {
                foreach (var session in _subscribedSessions.ToList()) UnsubscribeFromSession(session);
                _currentSession = null;
                _currentBrowserSourceId = null;
                _sourceIds.Clear();
                if (_browserMediaBridge is not null)
                    _browserMediaBridge.SourcesChanged -= OnBrowserSourcesChanged;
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
