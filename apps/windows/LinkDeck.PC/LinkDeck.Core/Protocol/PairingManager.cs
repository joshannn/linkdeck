using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using LinkDeck.Core.Config;

namespace LinkDeck.Core.Protocol
{
    // Windows is the responder. Only a local decision can authorize a new peer.
    public sealed class PairingRequest
    {
        internal PairingRequest(IPairingPeer peer, string id, string fingerprint, string localFingerprint, TimeProvider clock)
        {
            Peer = peer;
            DeviceId = id;
            DeviceName = peer.RemoteDeviceName ?? "Phone";
            Fingerprint = fingerprint;
            Code = PairingManager.ComputePairingCode(localFingerprint, fingerprint);
            _clock = clock;
            _started = clock.GetTimestamp();
        }

        private readonly TimeProvider _clock;
        private readonly long _started;
        internal IPairingPeer Peer { get; }
        internal string Fingerprint { get; }
        public string DeviceId { get; }
        public string DeviceName { get; }
        public string Code { get; }
        public TimeSpan Remaining => TimeSpan.FromMilliseconds(Packet.PairingTimeoutMs) - _clock.GetElapsedTime(_started);
    }

    internal interface IPairingPeer
    {
        string? RemoteDeviceId { get; }
        string? RemoteDeviceName { get; }
        string? RemoteFingerprint { get; }
        DeviceConnectionState State { get; }
    }

    // The connection manager serializes these transitions with pending connection changes.
    internal sealed class PairingConsent(TimeProvider clock)
    {
        private PairingRequest? _current;

        internal PairingRequest? Receive(string packetType, IPairingPeer peer, string localFingerprint)
        {
            if (packetType != PacketTypes.PairRequest) return null;
            var id = peer.RemoteDeviceId;
            var fingerprint = peer.RemoteFingerprint;
            if (peer.State != DeviceConnectionState.Connected || string.IsNullOrWhiteSpace(id) ||
                string.IsNullOrWhiteSpace(fingerprint)) return null;

            if (_current != null && _current.Remaining > TimeSpan.Zero) return null;
            return _current = new PairingRequest(peer, id, fingerprint, localFingerprint, clock);
        }

        internal bool IsCurrent(PairingRequest request) => ReferenceEquals(request, _current) &&
            request.Remaining > TimeSpan.Zero && request.Peer.State == DeviceConnectionState.Connected;

        internal bool TryApprove(PairingRequest request, IPairingPeer peer)
        {
            if (!IsCurrent(request) || !ReferenceEquals(peer, request.Peer) ||
                request.DeviceId != peer.RemoteDeviceId ||
                !string.Equals(request.Fingerprint, peer.RemoteFingerprint, StringComparison.OrdinalIgnoreCase))
                return false;

            _current = null;
            return true;
        }

        internal bool Reject(PairingRequest request)
        {
            if (!ReferenceEquals(request, _current)) return false;
            _current = null;
            return true;
        }

        internal void Disconnect(IPairingPeer peer)
        {
            if (ReferenceEquals(_current?.Peer, peer)) _current = null;
        }
    }

    public class PairingManager
    {
        private readonly DeviceStore _deviceStore;

        public PairingManager(DeviceStore deviceStore)
        {
            _deviceStore = deviceStore ?? throw new ArgumentNullException(nameof(deviceStore));
        }

        /// <summary>
        /// Computes a 6-digit confirmation code deterministically from two certificate fingerprints.
        /// Identical algorithm across Android and PC:
        /// 1. Lowercase both fingerprints
        /// 2. Sort lexicographically and join with ":"
        /// 3. Compute SHA-256 of the UTF-8 joined string
        /// 4. Take first 6 hex characters -> parse hex as long -> modulo 1,000,000 -> 6-digit zero-padded string
        /// </summary>
        public static string ComputePairingCode(string fingerprintA, string fingerprintB)
        {
            var list = new List<string> { fingerprintA.Trim().ToLowerInvariant(), fingerprintB.Trim().ToLowerInvariant() };
            list.Sort(StringComparer.Ordinal);
            var joined = string.Join(":", list);

            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(joined));
            var hex = Convert.ToHexString(hash.AsSpan(0, 3)).ToLowerInvariant(); // 3 bytes = 6 hex characters
            long num = Convert.ToInt64(hex, 16) % 1_000_000L;
            return num.ToString("D6");
        }

        public bool IsPaired(string deviceId) => _deviceStore.IsPaired(deviceId);

        public PairedDevice? GetPairedDevice(string deviceId) => _deviceStore.Get(deviceId);

        public IReadOnlyList<PairedDevice> GetAllPairedDevices() => _deviceStore.GetAll();

        internal void SaveApprovedDevice(PairingRequest request, bool trustedScreen = false)
        {
            _deviceStore.SaveDevice(new PairedDevice
            {
                DeviceId = request.DeviceId,
                TrustedScreen = trustedScreen,
                DeviceName = request.DeviceName,
                CertFingerprint = request.Fingerprint.Trim().ToLowerInvariant(),
                EnabledPlugins = FeatureAccess.LegacyDefaults.ToList(),
                SendPlugins = FeatureAccess.LegacyDefaults.ToList()
            });
        }

        internal void MarkSeen(string deviceId)
        {
            try { _deviceStore.UpdateLastSeen(deviceId); }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                Logging.FileLogger.Warning("PairingManager", "Could not update device last seen time");
            }
        }

        internal bool SetPaused(PairedDevice device, bool paused) => _deviceStore.SetPaused(device, paused);
        internal bool Forget(PairedDevice device) => _deviceStore.RemoveDevice(device.DeviceId, device.CertFingerprint);

        public void Unpair(string deviceId) => _deviceStore.RemoveDevice(deviceId);
    }
}
