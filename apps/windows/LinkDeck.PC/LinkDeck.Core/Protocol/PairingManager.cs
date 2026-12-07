using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LinkDeck.Core.Config;
using LinkDeck.Core.Logging;

namespace LinkDeck.Core.Protocol
{
    public enum PairingStatus
    {
        Idle,
        IncomingRequest,
        OutgoingRequest,
        Paired,
        Failed
    }

    /// <summary>
    /// Handles pairing negotiation, confirmation code derivation, 60s timeout,
    /// and paired device persistence.
    /// </summary>
    public class PairingManager
    {
        private readonly DeviceStore _deviceStore;
        private CancellationTokenSource? _timeoutCts;
        private readonly object _lock = new();

        public PairingStatus Status { get; private set; } = PairingStatus.Idle;
        public string? ActiveDeviceId { get; private set; }
        public string? ActiveDeviceName { get; private set; }
        public string? ActiveCode { get; private set; }

        public event Action<string, string, string>? PairingRequested; // deviceId, deviceName, 6-digit code
        public event Action<PairedDevice>? PairingCompleted;
        public event Action<string>? PairingFailed;
        public event Action<string>? DeviceUnpaired;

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

        public void HandleIncomingPairRequest(string deviceId, string deviceName, string localFingerprint, string remoteFingerprint)
        {
            lock (_lock)
            {
                var code = ComputePairingCode(localFingerprint, remoteFingerprint);
                Status = PairingStatus.IncomingRequest;
                ActiveDeviceId = deviceId;
                ActiveDeviceName = deviceName;
                ActiveCode = code;

                StartTimeoutTimer("Incoming pairing request timed out after 60 seconds");

                FileLogger.Info("PairingManager", $"Incoming pair request from {deviceName} ({deviceId}), code: {code}");
                PairingRequested?.Invoke(deviceId, deviceName, code);
            }
        }

        public void StartOutgoingPairing(string deviceId, string deviceName, string localFingerprint, string remoteFingerprint)
        {
            lock (_lock)
            {
                var code = ComputePairingCode(localFingerprint, remoteFingerprint);
                Status = PairingStatus.OutgoingRequest;
                ActiveDeviceId = deviceId;
                ActiveDeviceName = deviceName;
                ActiveCode = code;

                StartTimeoutTimer("Outgoing pairing request timed out after 60 seconds");

                FileLogger.Info("PairingManager", $"Outgoing pair request to {deviceName} ({deviceId}), code: {code}");
                PairingRequested?.Invoke(deviceId, deviceName, code);
            }
        }

        public void ConfirmPairing(string deviceId, string deviceName, string remoteFingerprint, string? macAddress = null, IEnumerable<string>? plugins = null)
        {
            lock (_lock)
            {
                CancelTimeout();

                var device = new PairedDevice
                {
                    DeviceId = deviceId,
                    DeviceName = deviceName,
                    CertFingerprint = remoteFingerprint.Trim().ToLowerInvariant(),
                    MacAddress = macAddress,
                    LastSeen = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    EnabledPlugins = plugins?.ToList() ?? new List<string>()
                };

                _deviceStore.SaveDevice(device);
                Status = PairingStatus.Paired;
                FileLogger.Info("PairingManager", $"Pairing confirmed and stored for {deviceName} ({deviceId})");
                PairingCompleted?.Invoke(device);
            }
        }

        public void RejectPairing(string reason = "User rejected pairing")
        {
            lock (_lock)
            {
                CancelTimeout();
                Status = PairingStatus.Failed;
                FileLogger.Info("PairingManager", $"Pairing rejected: {reason}");
                PairingFailed?.Invoke(reason);
            }
        }

        public void Unpair(string deviceId)
        {
            lock (_lock)
            {
                _deviceStore.RemoveDevice(deviceId);
                DeviceUnpaired?.Invoke(deviceId);
            }
        }

        public void Reset()
        {
            lock (_lock)
            {
                CancelTimeout();
                Status = PairingStatus.Idle;
                ActiveDeviceId = null;
                ActiveDeviceName = null;
                ActiveCode = null;
            }
        }

        private void StartTimeoutTimer(string timeoutMessage)
        {
            CancelTimeout();
            _timeoutCts = new CancellationTokenSource();
            var token = _timeoutCts.Token;

            Task.Delay(Packet.PairingTimeoutMs, token).ContinueWith(t =>
            {
                if (!t.IsCanceled)
                {
                    lock (_lock)
                    {
                        if (Status == PairingStatus.IncomingRequest || Status == PairingStatus.OutgoingRequest)
                        {
                            Status = PairingStatus.Failed;
                            FileLogger.Warning("PairingManager", timeoutMessage);
                            PairingFailed?.Invoke(timeoutMessage);
                        }
                    }
                }
            }, TaskScheduler.Default);
        }

        private void CancelTimeout()
        {
            _timeoutCts?.Cancel();
            _timeoutCts?.Dispose();
            _timeoutCts = null;
        }
    }
}
