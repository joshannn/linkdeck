using System;
using FluentAssertions;
using LinkDeck.Core.Protocol;
using Xunit;

namespace LinkDeck.Tests.Protocol
{
    public class ReconnectBackoffTests
    {
        [Fact]
        public void InitialDelay_IsOneSecond()
        {
            var delay = ConnectionManager.GetNextBackoffDelay(0);
            delay.Should().Be(1000L);
        }

        [Fact]
        public void ExponentialProgression_DoublesUntilCappedAtThirtySeconds()
        {
            long delay = ConnectionManager.GetNextBackoffDelay(0);
            delay.Should().Be(1000L);

            delay = ConnectionManager.GetNextBackoffDelay(delay);
            delay.Should().Be(2000L);

            delay = ConnectionManager.GetNextBackoffDelay(delay);
            delay.Should().Be(4000L);

            delay = ConnectionManager.GetNextBackoffDelay(delay);
            delay.Should().Be(8000L);

            delay = ConnectionManager.GetNextBackoffDelay(delay);
            delay.Should().Be(16000L);

            delay = ConnectionManager.GetNextBackoffDelay(delay);
            delay.Should().Be(30000L); // Capped at 30,000ms

            // Stays at 30,000ms
            delay = ConnectionManager.GetNextBackoffDelay(delay);
            delay.Should().Be(30000L);
        }

        [Fact]
        public void LargeDelay_CapsAtThirtySeconds()
        {
            var delay = ConnectionManager.GetNextBackoffDelay(25000L);
            delay.Should().Be(30000L);
        }
    }
}
