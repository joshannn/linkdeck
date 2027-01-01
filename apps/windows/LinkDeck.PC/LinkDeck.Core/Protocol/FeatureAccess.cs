using System;
using System.Collections.Generic;
using System.Linq;
using LinkDeck.Core.Config;

namespace LinkDeck.Core.Protocol;

internal static class FeatureAccess
{
    internal static readonly string[] LegacyDefaults =
    {
        "media", "volume", "clipboard", "power", "input", "notification",
        "file", "status", "command", "phone", "findphone", "screenshot",
        "wol", "mic", "lock", "ping", "screen"
    };

    internal static bool Transport(string type) => type is PacketTypes.Identity or
        PacketTypes.PairRequest or PacketTypes.PairAccept or PacketTypes.PairReject or PacketTypes.PairUnpair or
        PacketTypes.HeartbeatPing or PacketTypes.HeartbeatPong;

    internal static bool Owns(object source, object? current, PairedDevice? device, string? fingerprint) =>
        ReferenceEquals(source, current) && device != null && !device.ConnectionPaused && !string.IsNullOrWhiteSpace(fingerprint) &&
        string.Equals(device.CertFingerprint, fingerprint, StringComparison.OrdinalIgnoreCase);

    internal static string? Feature(string type)
    {
        const string prefix = "linkdeck.";
        if (string.IsNullOrEmpty(type) || !type.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var end = type.IndexOf('.', prefix.Length);
        if (end <= prefix.Length || end == type.Length - 1) return null;
        var plugin = type[prefix.Length..end];
        return LegacyDefaults.Contains(plugin) ? plugin : null;
    }

    internal static bool Allows(PairedDevice? device, IEnumerable<string> global, string type, bool sending)
    {
        if (device == null || device.ConnectionPaused || Feature(type) is not string plugin) return false;
        var allowed = sending ? device.SendPlugins : device.EnabledPlugins;
        bool Enabled(string name) => allowed.Contains(name, StringComparer.OrdinalIgnoreCase)
            && global.Contains(name, StringComparer.OrdinalIgnoreCase);
        return Enabled(plugin) &&
            (type != PacketTypes.ScreenShareInput || Enabled("input"));
    }
}
