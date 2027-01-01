using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace LinkDeck.Core.Protocol;

public record FeatureEvent(string Feature, bool Sending, bool Allowed, DateTime Timestamp, int Count);

/// <summary>Bounded, connection-local metadata. Never retain packet bodies or arbitrary action strings.</summary>
public sealed class SessionActivity
{
    private readonly LinkedList<FeatureEvent> _events = new();

    internal void Record(string type, bool sending, bool allowed)
    {
        if (FeatureAccess.Feature(type) is not string feature) return;
        lock (_events)
        {
            var count = 1;
            if (_events.First?.Value is { } last && last.Feature == feature && last.Sending == sending && last.Allowed == allowed)
            {
                count += last.Count;
                _events.RemoveFirst();
            }
            _events.AddFirst(new FeatureEvent(feature, sending, allowed, DateTime.Now, count));
            if (_events.Count > 24) _events.RemoveLast();
        }
    }

    public FeatureEvent[] Snapshot() { lock (_events) return _events.ToArray(); }
    public void Clear() { lock (_events) _events.Clear(); }

    internal static IReadOnlySet<string>? Capabilities(JsonElement body)
    {
        if (!body.TryGetProperty("plugins", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        return list.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String)
            .Select(v => v.GetString()!).Where(FeatureAccess.LegacyDefaults.Contains).ToHashSet();
    }
}
