using System;
using System.Collections.Generic;
using FluentAssertions;
using LinkDeck.Core.Protocol;
using Xunit;

namespace LinkDeck.Tests.Protocol
{
    public class PacketTests
    {
        [Fact]
        public void SerializationRoundTrip_Succeeds()
        {
            var packet = Packet.Identity(
                deviceId: "pc-test-123",
                deviceName: "My Windows PC",
                deviceType: "desktop",
                tcpPort: 17160,
                plugins: new List<string> { "media", "power", "clipboard" }
            );

            var json = packet.ToJson();
            json.Should().Contain("pc-test-123");
            json.Should().Contain("My Windows PC");
            json.Should().Contain(PacketTypes.Identity);

            var deserialized = Packet.FromJson(json);
            deserialized.Should().NotBeNull();
            deserialized!.Type.Should().Be(PacketTypes.Identity);
            deserialized.Body.GetProperty("deviceId").GetString().Should().Be("pc-test-123");
            deserialized.Body.GetProperty("deviceName").GetString().Should().Be("My Windows PC");
        }

        [Fact]
        public void HeartbeatFactories_CreateValidPackets()
        {
            long now = 1731672000000L;
            var ping = Packet.Ping(now);
            ping.Type.Should().Be(PacketTypes.HeartbeatPing);
            ping.Body.GetProperty("timestamp").GetInt64().Should().Be(now);

            var pong = Packet.Pong(now);
            pong.Type.Should().Be(PacketTypes.HeartbeatPong);
            pong.Body.GetProperty("timestamp").GetInt64().Should().Be(now);
        }

        [Fact]
        public void PairingFactories_CreateValidPackets()
        {
            var req = Packet.PairRequest();
            req.Type.Should().Be(PacketTypes.PairRequest);

            var accept = Packet.PairAccept();
            accept.Type.Should().Be(PacketTypes.PairAccept);

            var reject = Packet.PairReject("user_rejected");
            reject.Type.Should().Be(PacketTypes.PairReject);
            reject.Body.GetProperty("reason").GetString().Should().Be("user_rejected");

            var unpair = Packet.PairUnpair();
            unpair.Type.Should().Be(PacketTypes.PairUnpair);
        }

        [Fact]
        public void MalformedJson_ReturnsNull()
        {
            Packet.FromJson("{invalid-json").Should().BeNull();
            Packet.FromJson("").Should().BeNull();
            Packet.FromJson("   ").Should().BeNull();
        }

        [Fact]
        public void OversizedPacket_ReturnsNull()
        {
            var bigData = new string('a', Packet.MaxPacketSize + 100);
            Packet.FromJson(bigData).Should().BeNull();
        }

        [Fact]
        public void DefaultPayloadFields_AreCorrect()
        {
            var packet = new Packet { Type = "linkdeck.test" };
            packet.PayloadSize.Should().Be(0L);
            packet.PayloadPort.Should().Be(0);
            packet.PayloadChecksum.Should().BeEmpty();
        }
    }
}
