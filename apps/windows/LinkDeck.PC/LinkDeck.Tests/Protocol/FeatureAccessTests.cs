using System;
using System.IO;
using System.Linq;
using LinkDeck.Core.Config;
using LinkDeck.Core.Protocol;
using Xunit;

namespace LinkDeck.Tests.Protocol;

public sealed class FeatureAccessTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("LinkDeck-Permissions-");
    private DeviceStore Load() => new(_folder.FullName);
    private DeviceStore Legacy()
    {
        File.WriteAllText(Path.Combine(_folder.FullName, "devices.json"), """
            [
              {"deviceId":"a","deviceName":"A","certFingerprint":"AA","enabledPlugins":["clipboard"]},
              {"deviceId":"b","deviceName":"B","certFingerprint":"BB","enabledPlugins":[]}
            ]
            """);
        return Load();
    }

    [Fact]
    public void MigrationPreservesLegacyWithoutExpandingRestrictedLists()
    {
        var store = Legacy();
        var a = store.Get("a")!;
        Assert.Equal(new[] { "clipboard" }, a.EnabledPlugins);
        Assert.Equal(a.EnabledPlugins, a.SendPlugins);
        Assert.Equal(17, store.Get("b")!.EnabledPlugins.Count);
        Assert.Equal(17, store.Get("b")!.SendPlugins.Count);
    }

    [Fact]
    public void LastToggleStaysOffAcrossRestartsAndStaleEditsFail()
    {
        var store = Legacy();
        var a = store.Get("a")!;
        Assert.True(store.UpdatePermissions(a, "A", [], ["clipboard"]));
        Assert.False(store.UpdatePermissions(a, "A", ["screen"], ["screen"]));
        var updated = Load().Get("a")!;
        Assert.False(FeatureAccess.Allows(updated, ["clipboard"], "linkdeck.clipboard.sync", false));
        Assert.True(FeatureAccess.Allows(updated, ["clipboard"], "linkdeck.clipboard.sync", true));
        Assert.True(store.UpdatePermissions(updated, "A", [], []));
        store.UpdateLastSeen("a");
        var restarted = Load();
        Assert.Empty(restarted.Get("a")!.EnabledPlugins);
        Assert.Empty(restarted.Get("a")!.SendPlugins);
        Assert.Equal(17, restarted.Get("b")!.SendPlugins.Count);
        restarted.RemoveDevice("a");
        Assert.False(restarted.UpdatePermissions(updated, "A", ["media"], []));
        Assert.Null(Load().Get("a"));
    }

    [Fact]
    public void OwnerMustBeSameConnectionAndPin()
    {
        var device = Legacy().Get("a");
        var peer = new object();
        Assert.True(FeatureAccess.Owns(peer, peer, device, "aa"));
        Assert.False(FeatureAccess.Owns(peer, new object(), device, "aa"));
        Assert.False(FeatureAccess.Owns(peer, peer, device, "bb"));
        Assert.False(FeatureAccess.Owns(peer, peer, null, "aa"));
    }

    [Fact]
    public void ScreenInputNeedsBothPermissionsIncludingGlobalSettings()
    {
        var device = new PairedDevice { EnabledPlugins = ["screen"], SendPlugins = ["input", "screen"] };
        var all = FeatureAccess.LegacyDefaults;
        Assert.True(FeatureAccess.Allows(device, all, PacketTypes.ScreenShareStop, false));
        Assert.False(FeatureAccess.Allows(device, all, PacketTypes.ScreenShareInput, false));
        Assert.True(FeatureAccess.Allows(device, all, PacketTypes.ScreenShareInput, true));
        Assert.False(FeatureAccess.Allows(device, ["screen"], PacketTypes.ScreenShareInput, true));
        Assert.False(FeatureAccess.Allows(null, all, PacketTypes.ScreenShareInput, true));
        Assert.False(FeatureAccess.Allows(device, all, "linkdeck.screenX.input", true));
        Assert.False(FeatureAccess.Transport("linkdeck.pair.other"));
        Assert.True(FeatureAccess.Transport(PacketTypes.HeartbeatPing));
    }

    [Fact]
    public void TwoRecipientsRecheckRevocationAndReplacementBeforeDelivery()
    {
        var store = Legacy();
        var sessions = new System.Collections.Generic.Dictionary<string, object> { ["a"] = new(), ["b"] = new() };
        var queued = sessions.ToArray();
        string[] Recipients(string type) => queued.Where(entry =>
        {
            var record = store.Get(entry.Key);
            return FeatureAccess.Owns(entry.Value, sessions[entry.Key], record, entry.Key + entry.Key) &&
                FeatureAccess.Allows(record, FeatureAccess.LegacyDefaults, type, true);
        }).Select(entry => entry.Key).Order().ToArray();

        Assert.Equal(new[] { "a", "b" }, Recipients(PacketTypes.ClipboardContent));
        Assert.True(store.UpdatePermissions(store.Get("a")!, "A", ["clipboard"], []));
        Assert.Equal(new[] { "b" }, Recipients(PacketTypes.ClipboardContent));
        Assert.Equal(new[] { "b" }, Recipients(PacketTypes.ScreenShareInput));
        sessions["b"] = new object();
        Assert.Empty(Recipients(PacketTypes.ScreenShareInput));
        Assert.Empty(Recipients(PacketTypes.ClipboardContent));
    }

    [Fact]
    public void EveryKnownPluginHonorsDirectionAndGlobalRevocation()
    {
        var all = FeatureAccess.LegacyDefaults;
        var granted = Legacy().Get("b")!;
        foreach (var name in all)
        {
            var type = $"linkdeck.{name}.test";
            var restricted = granted with { SendPlugins = all.Where(p => p != name).ToList() };
            Assert.True(FeatureAccess.Allows(restricted, all, type, false));
            Assert.False(FeatureAccess.Allows(restricted, all, type, true));
            Assert.False(FeatureAccess.Allows(granted, restricted.SendPlugins, type, false));
        }
    }

    [Fact]
    public void FailedSaveLeavesOriginalPermissionsIntact()
    {
        var store = Legacy();
        var a = store.Get("a")!;
        Directory.CreateDirectory(Path.Combine(_folder.FullName, "devices.json.tmp"));
        var failure = Record.Exception(() => store.UpdatePermissions(a, "A", ["media"], ["media"]));
        Assert.True(failure is IOException or UnauthorizedAccessException);
        Assert.Equal(new[] { "clipboard" }, store.Get("a")!.SendPlugins);
        Assert.Equal(new[] { "clipboard" }, Load().Get("a")!.SendPlugins);
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
