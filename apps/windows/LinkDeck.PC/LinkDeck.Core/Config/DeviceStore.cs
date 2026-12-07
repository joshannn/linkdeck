using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using LinkDeck.Core.Logging;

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
        private readonly ConcurrentDictionary<string, PairedDevice> _devices = new(StringComparer.OrdinalIgnoreCase);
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
            _devices[device.DeviceId] = device;
            Save();
            DevicesChanged?.Invoke();
            FileLogger.Info("DeviceStore", $"Saved paired device: {device.DeviceName} ({device.DeviceId})");
        }

        public void RemoveDevice(string deviceId)
        {
            if (_devices.TryRemove(deviceId, out var removed))
            {
                Save();
                DevicesChanged?.Invoke();
                FileLogger.Info("DeviceStore", $"Removed device: {removed.DeviceName} ({deviceId})");
            }
        }

        public void UpdateLastSeen(string deviceId)
        {
            if (_devices.TryGetValue(deviceId, out var existing))
            {
                _devices[deviceId] = existing with { LastSeen = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
                Save();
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
                    var list = JsonSerializer.Deserialize<List<PairedDevice>>(json, JsonOptions);
                    if (list != null)
                    {
                        foreach (var d in list)
                        {
                            _devices[d.DeviceId] = d;
                        }
                    }
                }
                catch (Exception ex)
                {
                    FileLogger.Error("DeviceStore", "Failed to load paired devices file", ex);
                }
            }
        }

        private void Save()
        {
            lock (_saveLock)
            {
                try
                {
                    var list = _devices.Values.ToList();
                    var json = JsonSerializer.Serialize(list, JsonOptions);
                    File.WriteAllText(_filePath, json);
                }
                catch (Exception ex)
                {
                    FileLogger.Error("DeviceStore", "Failed to save paired devices file", ex);
                }
            }
        }
    }
}
