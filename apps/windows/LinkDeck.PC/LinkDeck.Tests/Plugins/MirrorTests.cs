using System.Drawing;
using LinkDeck.Core.Config;
using LinkDeck.Core.Plugins;
using LinkDeck.Core.Protocol;
using NAudio.Wave;
using Xunit;

namespace LinkDeck.Tests.Plugins;

public class MirrorTests
{
    private static string Fixture(string name)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "docs", "fixtures", name)))
            root = root.Parent;
        return Path.Combine(root!.FullName, "docs", "fixtures", name);
    }

    [Fact]
    public void LetterboxIsInertAndDragCanReachEdge()
    {
        Size box = new(1000, 800), image = new(400, 800);
        Assert.Null(MirrorGeometry.Normalize(box, image, new Point(80, 50), false));
        Assert.Equal(new PointF(.5f, .25f), MirrorGeometry.Normalize(box, image, new Point(500, 200), false));
        Assert.Equal(new PointF(1, 1), MirrorGeometry.Normalize(box, image, new Point(990, 820), true));
        var all = Enumerable.Range(0, 600).Select(i => new PointF(i, i)).ToArray();
        var path = MirrorGeometry.Sample(all);
        Assert.Equal(80, path.Length);
        Assert.Equal(all[0], path[0]);
        Assert.Equal(all[^1], path[^1]);
    }

    [Fact]
    public void FinalPixelIsReachableButAdjacentMarginIsNot()
    {
        Size box = new(1001, 800), image = new(400, 800);
        Assert.Equal(PointF.Empty, MirrorGeometry.Normalize(box, image, new Point(300, 0), false));
        Assert.Equal(new PointF(1, 1), MirrorGeometry.Normalize(box, image, new Point(699, 799), false));
        Assert.Null(MirrorGeometry.Normalize(box, image, new Point(700, 799), false));
        Assert.Equal(new Size(1280, 720), DesktopCapture.FrameSize(new Size(1920, 1080)));
        Assert.Equal(new Size(720, 1280), DesktopCapture.FrameSize(new Size(1080, 1920)));
    }

    [Fact]
    public void StaticDesktopStillRefreshesAndChangedBytesSendImmediately()
    {
        var changes = new DesktopChanges();
        byte[] buffer = [1, 2, 3];
        Assert.True(changes.ShouldSend(buffer, 0));
        Assert.False(changes.ShouldSend(buffer, 999));
        Assert.True(changes.ShouldSend(buffer, 1000));
        buffer[0] = 3;
        Assert.True(changes.ShouldSend(buffer, 1001));
        Assert.True(changes.ShouldSend(buffer.AsSpan(0, 2), 1002));
    }

    [Fact]
    public void SlowDecoderReceivesLatestWaitingFrameOnly()
    {
        var queue = ScreenSharePlugin.LatestFrames();
        for (int i = 0; i < 100; i++) Assert.True(queue.Writer.TryWrite(([(byte)i], 800, 600)));
        Assert.True(queue.Reader.TryRead(out var next));
        Assert.Equal(99, next.Jpeg[0]);
        Assert.False(queue.Reader.TryRead(out _));
    }

    [Fact]
    public void PacingSkipsExtraWaitUnderLoadAndRecoversSlowly()
    {
        var pace = new MirrorPacing();
        Assert.Equal(10, pace.AfterFrame(6, 1000));
        Assert.Equal(0, pace.AfterFrame(25, 1000));
        Assert.Equal(58, pace.Quality);
        for (int i = 0; i < 30; i++) pace.AfterFrame(8, 180000);
        Assert.Equal(40, pace.Quality);
        for (int i = 0; i < 44; i++) pace.AfterFrame(10, 50000);
        Assert.Equal(40, pace.Quality);
        pace.AfterFrame(10, 50000);
        Assert.Equal(43, pace.Quality);
        for (int i = 0; i < 500; i++) pace.AfterFrame(10, 50000);
        Assert.Equal(58, pace.Quality);
    }

    [Fact]
    public void OnlyOwnerCanMoveAndWatchdogReleasesLostUp()
    {
        object first = new(), second = new();
        int presses = 0, releases = 0, x = 0;
        var pointer = new MirrorPointer((a, _) => x = a, () => presses++, () => releases++);
        pointer.Apply(first, "down", new Point(1, 2), 0, () => true);
        pointer.Apply(second, "down", new Point(9, 2), 1, () => true);
        pointer.Apply(second, "up", new Point(9, 2), 2, () => true);
        Assert.Equal(1, x);
        Assert.Equal(1, presses);
        pointer.Apply(first, "move", new Point(3, 2), 300, () => true);
        pointer.Check(first, 1600, true);
        Assert.Equal(0, releases);
        pointer.Check(first, 1900, true);
        pointer.Apply(first, "move", new Point(4, 2), 2000, () => true);
        Assert.Equal(3, x);
        Assert.Equal(1, releases);
    }

    [Theory]
    [InlineData("up", true)]
    [InlineData("cancel", true)]
    [InlineData("move", false)]
    public void CancelReleaseAndPermissionLossEndDragOnce(string phase, bool allowed)
    {
        int releases = 0;
        var pointer = new MirrorPointer((_, _) => { }, () => { }, () => releases++);
        pointer.Apply(this, "down", Point.Empty, 0, () => true);
        pointer.Apply(this, phase, Point.Empty, 1, () => allowed);
        pointer.Release(this);
        Assert.Equal(1, releases);
    }

    [Fact]
    public async Task RevokedPhoneAudioDoesNotSendProofOrOpenPlayer()
    {
        using var stream = new MemoryStream();
        await ScreenAudio.PlayPhoneAsync(stream, new string('a', 32), () => false,
            _ => Assert.Fail("Unexpected playback"), CancellationToken.None);
        Assert.Equal(0, stream.Length);
    }

    [Fact]
    public async Task RecheckPhoneAccessAfterHeaderBeforeOpeningOutput()
    {
        var fixture = Convert.FromHexString(File.ReadAllText(Fixture("mirror-audio.hex")).Trim());
        using var stream = new MemoryStream(new byte[32].Concat(fixture).ToArray());
        int checks = 0;
        await ScreenAudio.PlayPhoneAsync(stream, new string('b', 32), () => ++checks == 1,
            _ => Assert.Fail("Unexpected playback"), CancellationToken.None);
        Assert.Equal(2, checks);
        Assert.Equal(40, stream.Position);
        Assert.Equal(new string('b', 32), System.Text.Encoding.ASCII.GetString(stream.ToArray(), 0, 32));
    }

    [Fact]
    public void PhoneAudioUsesSharedWireFormat()
    {
        var frame = Convert.FromHexString(File.ReadAllText(Fixture("mirror-audio.hex")).Trim());
        ScreenAudio.CheckPhoneHeader(frame.AsSpan(0, 8));
        Assert.Equal(frame.Length - 20, ScreenAudio.PhoneBlockSize(frame.AsSpan(8, 12)));
        frame[7] = 0;
        Assert.Throws<InvalidDataException>(() => ScreenAudio.CheckPhoneHeader(frame.AsSpan(0, 8)));
        frame[19] = 7;
        Assert.Throws<InvalidDataException>(() => ScreenAudio.PhoneBlockSize(frame.AsSpan(8, 12)));
        frame[16] = 1;
        frame[19] = 0;
        Assert.Throws<InvalidDataException>(() => ScreenAudio.PhoneBlockSize(frame.AsSpan(8, 12)));
    }

    [Fact]
    public void FloatStereoClipsToSharedPcmFixture()
    {
        var input = new float[] { -2f, 2f, 0f, .5f }.SelectMany(BitConverter.GetBytes).ToArray();
        var expected = Convert.FromHexString(File.ReadAllText(Fixture("mirror-audio.hex")).Trim());
        Assert.Equal(expected[8..], ScreenAudio.Encode(input, WaveFormat.CreateIeeeFloatWaveFormat(48000, 2), 1000000));
        Assert.Equal(new byte[] { 1, 0, 1, 0 }, ScreenAudio.Encode([1, 0], new WaveFormat(44100,16,1), 1)[12..]);
        Assert.Throws<InvalidDataException>(() => ScreenAudio.Encode([1], new WaveFormat(44100,16,1), 1));
    }

    [Fact]
    public void AudioIsOptionalAndUsesSeparatePort()
    {
        var packets = File.ReadAllLines(Fixture("mirror.ndjson")).Select(line => Packet.FromJson(line)!.Body).ToArray();
        Assert.False(packets[0].TryGetProperty("audioPort", out _));
        var offer = packets[1];
        var ticket = offer.GetProperty("audioTicket").GetString()!;
        Assert.NotNull(ScreenAudioOffer.Parse(17251, offer.GetProperty("audioPort").GetInt32(), ticket));
        Assert.Null(ScreenAudioOffer.Parse(17251, 17251, ticket));
        Assert.Null(ScreenAudioOffer.Parse(17251, 17160, ticket));
        Assert.Null(ScreenAudioOffer.Parse(17251, 17252, ""));
        Assert.Equal(packets[2].GetProperty("pointerSession").GetString(), packets[3].GetProperty("session").GetString());
        Assert.Equal(600, packets[4].GetProperty("durationMs").GetInt32());
    }

    [Fact]
    public void TrustIsPairSpecificRevocableAndNeverImplicit()
    {
        var path = Path.Combine(Path.GetTempPath(), "LinkDeckTest-" + Guid.NewGuid().ToString("N"));
        var store = new DeviceStore(path);
        var peer = new PairedDevice { DeviceId = "a", CertFingerprint = "pin", SendPlugins = ["screen"], EnabledPlugins = ["screen"] };
        store.SaveDevice(peer);
        Assert.False(peer.TrustedScreen);
        Assert.True(store.UpdatePermissions(peer, "a", ["screen"], ["screen"], true, true));
        var saved = new DeviceStore(path).Get("a")!;
        Assert.True(saved.TrustedScreen && saved.TrustedAudio);
        Assert.False(store.UpdatePermissions(peer, "a", ["screen"], ["screen"], true, true));
        Assert.True(store.UpdatePermissions(saved, "a", [], ["screen"], true, true));
        Assert.False(store.Get("a")!.TrustedScreen);
        Assert.False(store.Get("a")!.TrustedAudio);
        File.Delete(Path.Combine(path, "devices.json"));
        Directory.Delete(path);
    }
}
