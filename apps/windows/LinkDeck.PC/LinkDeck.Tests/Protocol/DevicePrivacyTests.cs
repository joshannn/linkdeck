using System;
using System.IO;
using System.Text.Json;
using LinkDeck.Core.Config;
using LinkDeck.Core.Protocol;
using Xunit;

namespace LinkDeck.Tests.Protocol;

public sealed class DevicePrivacyTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("LinkDeck-Privacy-");
    private DeviceStore Load() => new(_folder.FullName);

    private DeviceStore Paired()
    {
        File.WriteAllText(Path.Combine(_folder.FullName, "devices.json"), """
            [
              {"deviceId":"a","deviceName":"A","certFingerprint":"aa","enabledPlugins":["media"],"sendPlugins":["file"]},
              {"deviceId":"b","deviceName":"B","certFingerprint":"bb","enabledPlugins":["input"]}
            ]
            """);
        return Load();
    }

    [Fact]
    public void PauseSurvivesRestartAndOnlyResumeRestoresAccess()
    {
        var store = Paired();
        var original = store.Get("a")!;
        Assert.False(original.ConnectionPaused);
        Assert.True(store.SetPaused(original, true));
        var restarted = Load();
        var paused = restarted.Get("a")!;
        Assert.True(paused.ConnectionPaused);
        Assert.False(restarted.Get("b")!.ConnectionPaused);
        var peer = new object();
        Assert.False(FeatureAccess.Owns(peer, peer, paused, "aa"));
        Assert.Equal((0, 0), DevicePrivacy.Effective(paused, DevicePrivacy.Features));
        Assert.False(restarted.SetPaused(original, false));
        Assert.True(restarted.SetPaused(paused, false));
        Assert.Equal((1, 1), DevicePrivacy.Effective(Load().Get("a")!, DevicePrivacy.Features));
    }

    [Fact]
    public void StaleIdentityCannotPauseRevokeOrForget()
    {
        var store = Paired();
        var stale = store.Get("a")! with { CertFingerprint = "other" };
        Assert.False(store.SetPaused(stale, true));
        Assert.False(store.UpdatePermissions(stale, "A", [], []));
        Assert.False(store.RemoveDevice(stale.DeviceId, stale.CertFingerprint));
        Assert.Equal((1, 1), DevicePrivacy.Effective(Load().Get("a")!, DevicePrivacy.Features));
    }

    [Fact]
    public void RevokeAndForgetAffectOnlySelectedDevice()
    {
        var store = Paired();
        Assert.True(store.UpdatePermissions(store.Get("a")!, "A", [], []));
        var restored = Load();
        Assert.Equal((0, 0), DevicePrivacy.Effective(restored.Get("a")!, DevicePrivacy.Features));
        Assert.True(restored.RemoveDevice("a", "aa"));
        Assert.Null(Load().Get("a"));
        Assert.Equal((1, 1), DevicePrivacy.Effective(Load().Get("b")!, DevicePrivacy.Features));
    }

    [Fact]
    public void SaveFailureDoesNotChangeTrustOrPauseState()
    {
        var store = Paired();
        var device = store.Get("a")!;
        Directory.CreateDirectory(Path.Combine(_folder.FullName, "devices.json.tmp"));
        var failure = Record.Exception(() => store.SetPaused(device, true));
        Assert.True(failure is IOException or UnauthorizedAccessException);
        Assert.False(store.Get("a")!.ConnectionPaused);
        Assert.False(Load().Get("a")!.ConnectionPaused);
    }

    [Fact]
    public void ActivityIsBoundedGroupedIsolatedAndContentFree()
    {
        var activity = new SessionActivity();
        activity.Record("linkdeck.unknown.private", true, true);
        activity.Record(PacketTypes.HeartbeatPing, true, true);
        activity.Record("linkdeck.media.private", false, false);
        activity.Record("linkdeck.media.private", false, false);
        var entry = Assert.Single(activity.Snapshot());
        Assert.Equal(2, entry.Count);
        Assert.Equal("media", entry.Feature);
        Assert.False(entry.Allowed || entry.Sending);
        Assert.DoesNotContain("private", entry.ToString());
        for (int i = 0; i < 30; i++) activity.Record(PacketTypes.FileSend, i % 2 == 0, true);
        Assert.Equal(24, activity.Snapshot().Length);
        Assert.Empty(new SessionActivity().Snapshot());
        activity.Clear();
        Assert.Empty(activity.Snapshot());
    }

    [Fact]
    public void ReportedCapabilitiesAreFilteredAndGlobalPermissionsWin()
    {
        var report = JsonSerializer.SerializeToElement(new { plugins = new object[] { "file", "file", "private", 42 } });
        Assert.Equal("file", Assert.Single(SessionActivity.Capabilities(report)!));
        Assert.Null(SessionActivity.Capabilities(JsonSerializer.SerializeToElement(new { })));
        var device = Paired().Get("a")!;
        Assert.Equal((1, 0), DevicePrivacy.Effective(device, ["media"]));
        Assert.Equal((0, 1), DevicePrivacy.Effective(device, ["file"]));
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
