using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LinkDeck.Core.Protocol;
using Xunit;

namespace LinkDeck.Tests.Protocol;

public class PeerRetriesTests
{
    [Fact]
    public void RepeatsWithBackoffUntilActive()
    {
        List<int> waits = [];
        var retries = new PeerRetries((ms, _) => { waits.Add(ms); return Task.CompletedTask; });
        int calls = 0;
        retries.Schedule("a", () => calls < 4, _ => { calls++; return Task.CompletedTask; });
        Assert.Equal(new[] { 1000, 2000, 4000, 8000 }, waits);
        Assert.False(retries.Pending("a"));
    }

    [Fact]
    public void OnlyOneOwnerPerPeerAndCancellationIsIndependent()
    {
        List<CancellationToken> tokens = [];
        var retries = new PeerRetries((_, token) =>
        {
            tokens.Add(token);
            return Task.Delay(Timeout.Infinite, token);
        });
        void Start(string id) => retries.Schedule(id, () => true, _ => Task.CompletedTask);
        Start("a");
        Start("a");
        Start("b");
        Assert.Equal(2, tokens.Count);
        retries.Reset("a");
        Start("a");
        Assert.True(tokens[0].IsCancellationRequested);
        Assert.False(tokens[1].IsCancellationRequested);
        Assert.True(retries.Pending("a"));
        retries.Stop();
        Assert.All(tokens, token => Assert.True(token.IsCancellationRequested));
        Assert.False(retries.Pending("b"));
    }
}
