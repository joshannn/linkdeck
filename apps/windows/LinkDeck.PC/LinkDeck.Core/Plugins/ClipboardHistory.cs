using System;
using System.Collections.Generic;
using System.Linq;

namespace LinkDeck.Core.Plugins;

internal sealed class ClipboardHistory(TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);
    private sealed record Entry(ClipboardHistoryItem Item, long Added, object? Session, string? Receipt);
    private readonly Dictionary<(string, string), List<Entry>> _items = new();

    internal void Record(string id, string fingerprint, string text, bool fromRemote, Func<bool> current,
        object? session = null, string? receipt = null)
    {
        lock (_items)
        {
            if (id.Length == 0 || fingerprint.Length == 0 || text.Length == 0 || !current()) return;
            var key = (id, fingerprint.ToUpperInvariant());
            if (!_items.TryGetValue(key, out var list)) _items[key] = list = new();
            list.Insert(0, new(new(text, _clock.GetLocalNow().LocalDateTime, fromRemote), _clock.GetTimestamp(), session, receipt));
            if (list.Count > 30) list.RemoveAt(30);
        }
    }

    internal void Confirm(string id, string fingerprint, object session, string receipt)
    {
        lock (_items)
        {
            Expire();
            if (!_items.TryGetValue((id, fingerprint.ToUpperInvariant()), out var list)) return;
            int i = list.FindIndex(entry => !entry.Item.IsFromRemote && ReferenceEquals(session, entry.Session) &&
                entry.Receipt == receipt);
            if (i >= 0) list[i] = list[i] with { Item = list[i].Item with { Delivered = true } };
        }
    }

    internal IReadOnlyList<ClipboardHistoryItem> Read(string id, string fingerprint)
    {
        lock (_items)
        {
            Expire();
            return _items.TryGetValue((id, fingerprint.ToUpperInvariant()), out var list)
                ? list.Select(entry => entry.Item).ToArray() : [];
        }
    }

    internal void Expire()
    {
        lock (_items)
        {
            var now = _clock.GetTimestamp();
            foreach (var (key, list) in _items)
            {
                list.RemoveAll(e => _clock.GetElapsedTime(e.Added, now) >= Lifetime);
                if (list.Count == 0) _items.Remove(key);
            }
        }
    }

    internal void Clear(string id, string fingerprint)
    {
        lock (_items) _items.Remove((id, fingerprint.ToUpperInvariant()));
    }

    internal void ClearAll()
    {
        lock (_items) _items.Clear();
    }
}
