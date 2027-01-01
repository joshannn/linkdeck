using System;
using System.Collections.Generic;

namespace LinkDeck.Core.Protocol;

// Called on the tray UI thread with the current active set, even for delayed events.
public sealed class ConnectionAlerts(TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Dictionary<string, long?> _lastOffline = new();
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(20);

    public IReadOnlyList<string> Refresh(IEnumerable<string> deviceIds)
    {
        var now = _clock.GetTimestamp();
        var active = new HashSet<string>(deviceIds);
        var arrivals = new List<string>();
        foreach (var (id, offline) in _lastOffline)
        {
            if (offline is long since && _clock.GetElapsedTime(since, now) >= Grace)
                _lastOffline.Remove(id);
            else if (!active.Contains(id) && offline == null)
                _lastOffline[id] = now;
        }
        foreach (var id in active)
        {
            if (!_lastOffline.ContainsKey(id)) arrivals.Add(id);
            _lastOffline[id] = null;
        }
        return arrivals;
    }
}
