using System;
using System.Net;
using FluentAssertions;
using LinkDeck.Core.Protocol;
using Xunit;

namespace LinkDeck.Tests.Protocol
{
    public class SubnetValidatorTests
    {
        [Fact]
        public void IsInSameSubnet_SameSlash24_ReturnsTrue()
        {
            var ipA = IPAddress.Parse("192.168.1.50");
            var ipB = IPAddress.Parse("192.168.1.200");
            var mask = IPAddress.Parse("255.255.255.0");

            SubnetValidator.IsInSameSubnet(ipA, ipB, mask).Should().BeTrue();
        }

        [Fact]
        public void IsInSameSubnet_DifferentSlash24_ReturnsFalse()
        {
            var ipA = IPAddress.Parse("192.168.1.50");
            var ipB = IPAddress.Parse("192.168.2.50");
            var mask = IPAddress.Parse("255.255.255.0");

            SubnetValidator.IsInSameSubnet(ipA, ipB, mask).Should().BeFalse();
        }

        [Fact]
        public void IsInSameSubnet_SameSlash16_ReturnsTrue()
        {
            var ipA = IPAddress.Parse("172.16.5.10");
            var ipB = IPAddress.Parse("172.16.20.100");
            var mask = IPAddress.Parse("255.255.0.0");

            SubnetValidator.IsInSameSubnet(ipA, ipB, mask).Should().BeTrue();
        }

        [Fact]
        public void IsInSameSubnet_DifferentSlash16_ReturnsFalse()
        {
            var ipA = IPAddress.Parse("172.16.5.10");
            var ipB = IPAddress.Parse("172.17.5.10");
            var mask = IPAddress.Parse("255.255.0.0");

            SubnetValidator.IsInSameSubnet(ipA, ipB, mask).Should().BeFalse();
        }

        [Fact]
        public void IsLocalSubnet_LoopbackExcludedByDefault()
        {
            var loopback = IPAddress.Parse("127.0.0.1");
            SubnetValidator.IsLocalSubnet(loopback, allowLoopback: false).Should().BeFalse();
            SubnetValidator.IsLocalSubnet(loopback, allowLoopback: true).Should().BeTrue();
        }
    }
}
