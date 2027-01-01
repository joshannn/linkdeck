using System;
using System.Linq;
using LinkDeck.Core.Plugins;
using LinkDeck.Core.Protocol;
using Xunit;

namespace LinkDeck.Tests.Plugins;

public class ClipboardHistoryTests
{
    private sealed class Clock : TimeProvider
    {
        public long Seconds;
        public override long GetTimestamp() => Seconds * TimestampFrequency;
    }

    [Fact]
    public void ReadAndClearAreBoundToOnePairing()
    {
        var history = new ClipboardHistory();
        history.Record("a", "ABC", "first", false, () => true);
        history.Record("b", "ABC", "second", true, () => true);
        history.Record("a", "DEF", "other pin", true, () => true);
        history.Record("a", "ABC", "expired session", false, () => false);
        Assert.Equal("first", Assert.Single(history.Read("a", "abc")).Text);
        history.Clear("a", "abc");
        Assert.Empty(history.Read("a", "ABC"));
        Assert.True(Assert.Single(history.Read("b", "abc")).IsFromRemote);
        Assert.Equal("other pin", Assert.Single(history.Read("a", "def")).Text);
        history.Record("a", "abc", "new", false, () => true);
        Assert.Equal("new", Assert.Single(history.Read("a", "ABC")).Text);
        history.ClearAll();
        Assert.Empty(history.Read("b", "ABC"));
    }

    [Fact]
    public void OnlyMatchingReceiptsWithinSendingSessionChangeStatus()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "docs", "fixtures", "clipboard.ndjson")))
            root = root.Parent;
        Assert.NotNull(root);
        var packets = File.ReadAllLines(Path.Combine(root.FullName, "docs", "fixtures", "clipboard.ndjson"))
            .Select(line => Packet.FromJson(line)!).ToArray();
        Assert.Null(ClipboardPlugin.ReceiptId(packets[0]));
        string receipt = ClipboardPlugin.ReceiptId(packets[1])!;
        Assert.NotNull(receipt);
        Assert.Equal(PacketTypes.ClipboardReceived, packets[2].Type);
        Assert.Equal(receipt, ClipboardPlugin.ReceiptId(packets[2]));
        var history = new ClipboardHistory();
        var session = new object();
        history.Record("a", "abc", "fixture", false, () => true, session, receipt);
        history.Confirm("a", "abc", new object(), receipt);
        history.Confirm("a", "other", session, receipt);
        history.Confirm("a", "abc", session, "wrong");
        Assert.False(Assert.Single(history.Read("a", "abc")).Delivered);
        history.Confirm("a", "abc", session, receipt);
        Assert.True(Assert.Single(history.Read("a", "abc")).Delivered);
    }

    [Fact]
    public void ValidatePngHeaderBeforeDecoding()
    {
        byte[] header = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82, 0, 0, 0, 1, 0, 0, 0, 1];
        Assert.True(ClipboardPlugin.ValidImageHeader(header));
        header[16] = 1;
        Assert.False(ClipboardPlugin.ValidImageHeader(header));
        Assert.False(ClipboardPlugin.ValidImageHeader([]));
    }

    [Fact]
    public void LimitIsIndependentAndNewestFirst()
    {
        var history = new ClipboardHistory();
        history.Record("b", "abc", "other", true, () => true);
        for (int i = 0; i < 33; i++) history.Record("a", "abc", i.ToString(), false, () => true);
        Assert.Equal(Enumerable.Range(3, 30).Reverse().Select(i => i.ToString()), history.Read("a", "abc").Select(i => i.Text));
        Assert.Single(history.Read("b", "abc"));
    }

    [Fact]
    public void ReadEnforcesExpiryEvenIfTimerHasNotFired()
    {
        var clock = new Clock();
        var history = new ClipboardHistory(clock);
        history.Record("a", "abc", "old", false, () => true);
        clock.Seconds = 3599;
        history.Record("a", "abc", "fresh", false, () => true);
        Assert.Equal(2, history.Read("a", "abc").Count);
        clock.Seconds++;
        Assert.Equal("fresh", Assert.Single(history.Read("a", "abc")).Text);
        clock.Seconds += 3600;
        history.Expire();
        Assert.Empty(history.Read("a", "abc"));
    }
}
