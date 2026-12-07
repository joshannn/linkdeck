using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using LinkDeck.Core.Protocol;
using Xunit;

namespace LinkDeck.Tests.Protocol
{
    public class PacketFramerTests
    {
        [Fact]
        public async Task WritePacket_OutputsNewlineDelimitedJson()
        {
            using var stream = new MemoryStream();
            var framer = new PacketFramer(stream);

            var packet = Packet.Ping(999L);
            await framer.WritePacketAsync(packet);

            var written = Encoding.UTF8.GetString(stream.ToArray());
            written.Should().EndWith("\n");

            var parsed = Packet.FromJson(written.Trim());
            parsed.Should().NotBeNull();
            parsed!.Type.Should().Be(PacketTypes.HeartbeatPing);
        }

        [Fact]
        public async Task ReadPacket_SinglePacket_Succeeds()
        {
            var json = Packet.Ping(1234L).ToJson() + "\n";
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
            var framer = new PacketFramer(stream);

            var read = await framer.ReadPacketAsync();
            read.Should().NotBeNull();
            read!.Type.Should().Be(PacketTypes.HeartbeatPing);

            var eof = await framer.ReadPacketAsync();
            eof.Should().BeNull();
        }

        [Fact]
        public async Task ReadPacket_MultiplePackets_Succeeds()
        {
            var p1 = Packet.Ping(100L).ToJson() + "\n";
            var p2 = Packet.Pong(100L).ToJson() + "\n";
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(p1 + p2));
            var framer = new PacketFramer(stream);

            var r1 = await framer.ReadPacketAsync();
            var r2 = await framer.ReadPacketAsync();
            var r3 = await framer.ReadPacketAsync();

            r1.Should().NotBeNull();
            r1!.Type.Should().Be(PacketTypes.HeartbeatPing);
            r2.Should().NotBeNull();
            r2!.Type.Should().Be(PacketTypes.HeartbeatPong);
            r3.Should().BeNull();
        }

        [Fact]
        public async Task ReadPacket_SkipsMalformedLines_AndReturnsValidNext()
        {
            var input = "\n\n{invalid json}\n" + Packet.Ping(555L).ToJson() + "\n\n";
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input));
            var framer = new PacketFramer(stream);

            var read = await framer.ReadPacketAsync();
            read.Should().NotBeNull();
            read!.Type.Should().Be(PacketTypes.HeartbeatPing);

            var eof = await framer.ReadPacketAsync();
            eof.Should().BeNull();
        }
    }
}
