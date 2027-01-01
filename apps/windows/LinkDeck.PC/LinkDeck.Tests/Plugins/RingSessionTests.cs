using LinkDeck.Core.Plugins;
using Xunit;

namespace LinkDeck.Tests.Plugins;

public class RingSessionTests
{
    [Fact]
    public void OnlyAuthorizedOwnerCanRingBeforeDeadline()
    {
        var owner = new object();
        var alarm = new RingSession(owner, 500);
        Assert.True(alarm.Active(owner, 30499, true));
        Assert.False(alarm.Active(owner, 30500, true));
        Assert.False(alarm.Active(owner, 501, false));
        Assert.False(alarm.Active(new object(), 501, true));
        Assert.False(alarm.OwnedBy(new object()));
    }
}
