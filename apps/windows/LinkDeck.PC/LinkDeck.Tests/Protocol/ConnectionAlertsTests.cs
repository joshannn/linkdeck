using System;
using LinkDeck.Core.Protocol;
using Xunit;

namespace LinkDeck.Tests.Protocol;

public class ConnectionAlertsTests
{
    private sealed class Clock : TimeProvider
    {
        public long Seconds;
        public override long GetTimestamp() => Seconds * TimestampFrequency;
    }

    [Fact]
    public void ReplacementsAndReplayedCallbacksAreSilentEvenAfterGrace()
    {
        var clock = new Clock();
        var alerts = new ConnectionAlerts(clock);
        Assert.Equal("A", Assert.Single(alerts.Refresh(["A"])));
        for (int i = 0; i < 5; i++)
        {
            clock.Seconds += 60;
            Assert.Empty(alerts.Refresh(["A"]));
        }
        Assert.Equal("B", Assert.Single(alerts.Refresh(["A", "B"])));
    }

    [Fact]
    public void OnlyContinuousAbsenceRearmsThePhone()
    {
        var clock = new Clock();
        var alerts = new ConnectionAlerts(clock);
        alerts.Refresh(["A", "B"]);
        for (int i = 0; i < 5; i++)
        {
            alerts.Refresh(["B"]);
            clock.Seconds += 19;
            Assert.Empty(alerts.Refresh(["A", "B"]));
        }
        alerts.Refresh(["B"]);
        clock.Seconds += 20;
        Assert.Equal("A", Assert.Single(alerts.Refresh(["A", "B"])));
        Assert.Empty(alerts.Refresh(["B", "A"]));
    }

    [Fact]
    public void BothArrivalOrdersSelectTheSameDialerThenNewestAttempt()
    {
        var fromPc = new ConnectionPriority(false, 99999, 5000);
        var phone = new ConnectionPriority(true, 1, 4000);
        var newer = new ConnectionPriority(true, 2, 3000);
        var tie = new ConnectionPriority(true, 2, 3001);
        foreach (var (winner, loser) in new[] { (phone, fromPc), (newer, phone), (tie, newer) })
        {
            Assert.True(winner.WinsOver(loser));
            Assert.False(loser.WinsOver(winner));
            Assert.False(winner.WinsOver(winner));
        }
    }
}
