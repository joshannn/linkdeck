using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Config
{
    public record PairedDevice
    {
        [JsonPropertyName("deviceId")]
        public string DeviceId { get; init; } = "";

        [JsonPropertyName("deviceName")]
        public string DeviceName { get; init; } = "";

        [JsonPropertyName("certFingerprint")]
        public string CertFingerprint { get; init; } = "";

        [JsonPropertyName("macAddress")]
        public string? MacAddress { get; init; }

        [JsonPropertyName("lastSeen")]
        public long LastSeen { get; init; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        [JsonPropertyName("enabledPlugins")]
        public List<string> EnabledPlugins { get; init; } = new();

        [JsonPropertyName("connectionPaused")]
        public bool ConnectionPaused { get; init; }

        public bool TrustedScreen { get; init; }
        public bool TrustedAudio { get; init; }

        [JsonPropertyName("sendPlugins")]
        public List<string> SendPlugins { get; init; } = new();
    }

    /// <summary>
    /// Thread-safe persistence store for paired devices stored in %APPDATA%/LinkDeck/devices.json.
    /// </summary>
    public class DeviceStore
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        private readonly string _filePath;
        private readonly ConcurrentDictionary<string, PairedDevice> _devices = new(StringComparer.Ordinal);
        private readonly object _saveLock = new();

        public event Action? DevicesChanged;

        public DeviceStore(string? customConfigDir = null)
        {
            var configDir = customConfigDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LinkDeck");
            if (!Directory.Exists(configDir))
            {
                Directory.CreateDirectory(configDir);
            }
            _filePath = Path.Combine(configDir, "devices.json");
            Load();
        }

        public IReadOnlyList<PairedDevice> GetAll() => _devices.Values.ToList();

        public PairedDevice? Get(string deviceId)
        {
            _devices.TryGetValue(deviceId, out var dev);
            return dev;
        }

        public PairedDevice? GetByFingerprint(string fingerprint)
        {
            var normalized = fingerprint.Trim();
            return _devices.Values.FirstOrDefault(d => string.Equals(d.CertFingerprint, normalized, StringComparison.OrdinalIgnoreCase));
        }

        public bool IsPaired(string deviceId) => _devices.ContainsKey(deviceId);

        public void SaveDevice(PairedDevice device)
        {
            lock (_saveLock)
            {
                Save(_devices.Values.Where(d => d.DeviceId != device.DeviceId).Append(device));
                _devices[device.DeviceId] = device;
            }
            DevicesChanged?.Invoke();
        }

        public bool UpdatePermissions(PairedDevice original, string name, List<string> receive, List<string> send,
            bool trustedScreen = false, bool trustedAudio = false)
        {
            lock (_saveLock)
            {
                if (!_devices.TryGetValue(original.DeviceId, out var current) ||
                    current.CertFingerprint != original.CertFingerprint ||
                    current.TrustedScreen != original.TrustedScreen || current.TrustedAudio != original.TrustedAudio ||
                    !current.EnabledPlugins.SequenceEqual(original.EnabledPlugins) ||
                    !current.SendPlugins.SequenceEqual(original.SendPlugins)) return false;
                bool trust = trustedScreen && receive.Contains("screen") && send.Contains("screen");
                var updated = current with
                {
                    DeviceName = name, EnabledPlugins = receive.ToList(), SendPlugins = send.ToList(),
                    TrustedScreen = trust, TrustedAudio = trust && trustedAudio
                };
                Save(_devices.Values.Where(d => d.DeviceId != current.DeviceId).Append(updated));
                _devices[current.DeviceId] = updated;
            }
            DevicesChanged?.Invoke();
            return true;
        }

        internal bool SetPaused(PairedDevice expected, bool paused)
        {
            lock (_saveLock)
            {
                if (!_devices.TryGetValue(expected.DeviceId, out var current) ||
                    current.CertFingerprint != expected.CertFingerprint ||
                    current.ConnectionPaused != expected.ConnectionPaused) return false;
                var updated = current with { ConnectionPaused = paused };
                Save(_devices.Values.Where(d => d.DeviceId != current.DeviceId).Append(updated));
                _devices[current.DeviceId] = updated;
            }
            DevicesChanged?.Invoke();
            return true;
        }

        public bool RemoveDevice(string deviceId, string? expectedFingerprint = null)
        {
            lock (_saveLock)
            {
                if (!_devices.TryGetValue(deviceId, out var current) ||
                    (expectedFingerprint != null && current.CertFingerprint != expectedFingerprint)) return false;
                Save(_devices.Values.Where(d => d.DeviceId != deviceId));
                _devices.TryRemove(deviceId, out _);
            }
            DevicesChanged?.Invoke();
            return true;
        }

        public void UpdateLastSeen(string deviceId)
        {
            lock (_saveLock)
            {
                if (!_devices.TryGetValue(deviceId, out var existing)) return;
                var updated = existing with { LastSeen = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
                Save(_devices.Values.Where(d => d.DeviceId != deviceId).Append(updated));
                _devices[deviceId] = updated;
            }
        }

        private void Load()
        {
            lock (_saveLock)
            {
                _devices.Clear();
                if (!File.Exists(_filePath)) return;

                try
                {
                    var json = File.ReadAllText(_filePath);
                    using var document = JsonDocument.Parse(json);
                    foreach (var entry in document.RootElement.EnumerateArray())
                    {
                        var device = entry.Deserialize<PairedDevice>(JsonOptions);
                        if (device?.EnabledPlugins == null || device.SendPlugins == null) continue;
                        // Prior versions had a single list and treated an empty list as all features.
                        if (!entry.EnumerateObject().Any(p => p.Name.Equals("sendPlugins", StringComparison.OrdinalIgnoreCase)))
                        {
                            var legacy = device.EnabledPlugins.Count == 0 ? FeatureAccess.LegacyDefaults.ToList() : device.EnabledPlugins;
                            device = device with { EnabledPlugins = legacy, SendPlugins = legacy.ToList() };
                        }
                        _devices[device.DeviceId] = device;
                    }
                }
                catch (Exception ex)
                {
                    FileLogger.Error("DeviceStore", "Failed to load paired devices file", ex);
                }
            }
        }

        private void Save(IEnumerable<PairedDevice> devices)
        {
            var temp = _filePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(devices, JsonOptions));
            File.Move(temp, _filePath, overwrite: true);
        }
    }
}
