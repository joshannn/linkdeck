using LinkDeck.Core.Protocol;
using Xunit;

namespace LinkDeck.Tests.Protocol;

public sealed class PairingConsentTests
{
    private sealed class Clock : TimeProvider
    {
        public long Milliseconds { get; set; }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
    }

    private sealed class Peer : IPairingPeer
    {
        public string? RemoteDeviceId { get; set; } = "phone";
        public string? RemoteDeviceName => "Test phone";
        public string? RemoteFingerprint { get; set; } = "aa";
        public DeviceConnectionState State { get; set; } = DeviceConnectionState.Connected;
    }

    private readonly Clock _clock = new();
    private readonly Peer _peer = new();
    private readonly PairingConsent _consent;

    public PairingConsentTests() => _consent = new(_clock);

    private PairingRequest Begin() =>
        Assert.IsType<PairingRequest>(_consent.Receive(PacketTypes.PairRequest, _peer, "bb"));

    [Fact]
    public void RemoteAcceptCannotCreateOrCompleteARequest()
    {
        Assert.Null(_consent.Receive(PacketTypes.PairAccept, _peer, "bb"));
        var request = Begin();
        Assert.Null(_consent.Receive(PacketTypes.PairAccept, _peer, "bb"));
        Assert.True(_consent.IsCurrent(request));
        Assert.Equal(PairingManager.ComputePairingCode("aa", "bb"), request.Code);
        _clock.Milliseconds = 59_999;
        Assert.True(_consent.TryApprove(request, _peer));
        Assert.False(_consent.TryApprove(request, _peer));
    }

    [Fact]
    public void DuplicateRequestCannotExtendDeadline()
    {
        var request = Begin();
        _clock.Milliseconds = 59_999;
        Assert.Null(_consent.Receive(PacketTypes.PairRequest, _peer, "bb"));
        _clock.Milliseconds = 60_000;
        Assert.False(_consent.TryApprove(request, _peer));
        var next = Begin();
        Assert.False(_consent.Reject(request));
        Assert.False(_consent.TryApprove(request, _peer));
        Assert.True(_consent.TryApprove(next, _peer));
    }

    [Fact]
    public void SameIdentityOnAnotherSocketCannotUseOrCancelThePrompt()
    {
        var request = Begin();
        var other = new Peer();
        Assert.Null(_consent.Receive(PacketTypes.PairRequest, other, "bb"));
        Assert.False(_consent.TryApprove(request, other));
        _consent.Disconnect(other);
        Assert.True(_consent.IsCurrent(request));
        _consent.Disconnect(_peer);
        Assert.False(_consent.TryApprove(request, _peer));
    }

    [Fact]
    public void ExplicitRejectionConsumesTheRequest()
    {
        var request = Begin();
        Assert.True(_consent.Reject(request));
        Assert.False(_consent.TryApprove(request, _peer));
        Assert.False(_consent.Reject(request));
    }

    [Theory]
    [InlineData("other", "aa")]
    [InlineData("phone", "cc")]
    public void ChangedIdentityCannotUseApproval(string id, string fingerprint)
    {
        var request = Begin();
        _peer.RemoteDeviceId = id;
        _peer.RemoteFingerprint = fingerprint;
        Assert.False(_consent.TryApprove(request, _peer));
    }

    [Theory]
    [InlineData(DeviceConnectionState.Disconnected)]
    [InlineData(DeviceConnectionState.Paired)]
    public void OnlyAnUnpairedLiveConnectionIsEligible(DeviceConnectionState state)
    {
        var request = Begin();
        _peer.State = state;
        Assert.False(_consent.TryApprove(request, _peer));
        Assert.Null(new PairingConsent(_clock).Receive(PacketTypes.PairRequest, _peer, "bb"));
    }

    [Fact]
    public void MissingIdentityCannotOpenAPrompt()
    {
        _peer.RemoteFingerprint = null;
        Assert.Null(_consent.Receive(PacketTypes.PairRequest, _peer, "bb"));
        _peer.RemoteFingerprint = "aa";
        _peer.RemoteDeviceId = " ";
        Assert.Null(_consent.Receive(PacketTypes.PairRequest, _peer, "bb"));
    }
}
