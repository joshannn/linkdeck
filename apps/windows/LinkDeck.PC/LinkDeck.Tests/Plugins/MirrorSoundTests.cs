using System.Buffers.Binary;
using LinkDeck.Core.Plugins;
using Xunit;

namespace LinkDeck.Tests.Plugins;

public class MirrorSoundTests
{
    [Fact]
    public void DesktopMuteNeedsVolumePermissionAndDelayIsPhoneSourceOnly()
    {
        Assert.Null(MirrorRoute.Parse("PHONE", 0, false, false));
        Assert.NotNull(MirrorRoute.Parse("PHONE", 0, false, true));
        Assert.NotNull(MirrorRoute.Parse("PHONE", 0, true, false));
        Assert.Null(MirrorRoute.Parse("BAD", 0, true, true));
        Assert.Null(MirrorRoute.Parse("BOTH", -1, true, true));
        Assert.Null(MirrorRoute.Parse("BOTH", 501, true, true));
        Assert.Equal(0, MirrorRoute.Parse("PC", 120, true, true)!.DelayMs);
        Assert.Equal(0, MirrorRoute.Parse("BOTH", 120, false, true)!.DelayMs);
    }

    [Fact]
    public void DelayTracksSamplesAndClearsAcrossRoutes()
    {
        var delay = new PhonePlaybackDelay();
        var route = new MirrorRoute("BOTH", 10);
        var block = new byte[1920];
        block[12] = 42;
        Assert.True(delay.Process(block, route));
        Assert.All(block, b => Assert.Equal(0, b));
        delay.Process(block, route);
        Assert.Equal(42, block[12]);
        delay.Process(block, route);
        Assert.False(delay.Process(block, new("PHONE")));
        delay.Process(block, route);
        Assert.Equal(0, block[12]);
        block[0] = 100;
        Assert.True(delay.Process(block, new("PC")));
        Assert.Equal(100, block[0]);
    }

    [Fact]
    public void StoppedSessionCannotChangeAudio()
    {
        var sound = new MirrorSound();
        Assert.True(sound.Change(new("PC")));
        sound.Detach(true);
        Assert.False(sound.Change(new("PHONE")));
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    public void EndpointFormatsKeepOneWireRate(int hz)
    {
        var capture = new DesktopRate(hz);
        var block = new byte[12 + hz / 50 * 4];
        BinaryPrimitives.WriteInt64BigEndian(block, 123);
        BinaryPrimitives.WriteInt32BigEndian(block.AsSpan(8), block.Length - 12);
        block.AsSpan(12).Fill(16);
        int frames = 0;
        for (int i = 0; i < 50; i++)
        {
            var data = capture.Normalize(block)!;
            Assert.Equal(123, BinaryPrimitives.ReadInt64BigEndian(data));
            Assert.Equal(data.Length - 12, ScreenAudio.PhoneBlockSize(data));
            Assert.Contains(data.Skip(12), value => value != 0);
            frames += (data.Length - 12) / 4;
        }
        Assert.InRange(frames, 47900, 48100);
    }
}
