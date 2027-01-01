using System;
using System.Collections.Generic;
using System.Linq;
using LinkDeck.Core.Config;

namespace LinkDeck.Core.Protocol;

public static class DevicePrivacy
{
    public static IReadOnlyList<string> Features { get; } = Array.AsReadOnly(FeatureAccess.LegacyDefaults);

    public static (int Receive, int Send) Effective(PairedDevice device, IEnumerable<string> global)
    {
        int Count(bool sending) => Features.Count(feature =>
            FeatureAccess.Allows(device, global, $"linkdeck.{feature}.access", sending));
        return (Count(false), Count(true));
    }
}
