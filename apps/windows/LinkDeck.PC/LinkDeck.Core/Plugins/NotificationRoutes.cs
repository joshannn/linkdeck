using System;
using System.Collections.Generic;
using System.Linq;

namespace LinkDeck.Core.Plugins;

// The OS sees only a short local tag. A phone's key never identifies another phone's toast.
internal sealed class NotificationRoutes<T> where T : class
{
    internal sealed record Entry(T Owner, MirroredNotification Notification, string Tag, string ActionId);
    private readonly Dictionary<(T, string), Entry> _entries = new();
    private readonly int _capacity;
    internal NotificationRoutes(int capacity = 128) => _capacity = capacity;

    internal Entry? Post(T peer, MirroredNotification notification, Action<string> remove)
    {
        var key = (peer, notification.Id);
        _entries.TryGetValue(key, out var old);
        if (old != null && (old.Notification with { Timestamp = notification.Timestamp }) == notification)
            return null;
        if (old == null && _entries.Count >= _capacity)
        {
            var oldest = _entries.MinBy(pair => pair.Value.Notification.Timestamp);
            _entries.Remove(oldest.Key);
            remove(oldest.Value.Tag);
        }
        // Keep one toast per key but never let an old button act on an updated notification.
        var current = new Entry(peer, notification, old?.Tag ?? Guid.NewGuid().ToString("N")[..16],
            Guid.NewGuid().ToString("N"));
        _entries[key] = current;
        return current;
    }

    internal Entry? Resolve(string actionId, bool reply, Func<T, bool> permitted)
    {
        var entry = _entries.Values.FirstOrDefault(item => item.ActionId == actionId);
        return entry != null && (!reply || entry.Notification.IsRepliable) && permitted(entry.Owner) ? entry : null;
    }

    internal void Dismiss(T peer, string key, Action<string> remove)
    {
        if (_entries.Remove((peer, key), out var entry)) remove(entry.Tag);
    }

    internal void Prune(Func<T, bool> keep, Action<string> remove)
    {
        foreach (var (peer, key) in _entries.Keys.ToArray())
            if (!keep(peer)) Dismiss(peer, key, remove);
    }
}
