using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using LinkDeck.Core.Logging;

namespace LinkDeck.Core.Config
{
    public record UserCommand
    {
        [JsonPropertyName("id")]
        public string Id { get; init; } = Guid.NewGuid().ToString("N");

        [JsonPropertyName("name")]
        public string Name { get; init; } = "";

        [JsonPropertyName("command")]
        public string Command { get; init; } = "";
    }

    public record HotkeyBinding
    {
        [JsonPropertyName("action")]
        public string Action { get; init; } = ""; // e.g. "play_pause", "next", "prev", "volume_up", "volume_down"

        [JsonPropertyName("modifiers")]
        public int Modifiers { get; init; } = 0; // Win32 MOD_ALT, MOD_CONTROL, MOD_SHIFT, MOD_WIN

        [JsonPropertyName("key")]
        public int Key { get; init; } = 0; // Win32 virtual key code
    }

    public class AppSettingsData
    {
        [JsonPropertyName("deviceId")]
        public string DeviceId { get; set; } = Guid.NewGuid().ToString();

        [JsonPropertyName("deviceName")]
        public string DeviceName { get; set; } = Environment.MachineName;

        [JsonPropertyName("startWithWindows")]
        public bool StartWithWindows { get; set; } = false;

        [JsonPropertyName("receiveFolder")]
        public string ReceiveFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "LinkDeck");

        [JsonPropertyName("sharedFolders")]
        public List<string> SharedFolders { get; set; } = new();

        [JsonPropertyName("maxFileSizeBytes")]
        public long MaxFileSizeBytes { get; set; } = 4294967296L; // 4 GB

        [JsonPropertyName("autoClipboardSync")]
        public bool AutoClipboardSync { get; set; } = true;

        [JsonPropertyName("screenShareCapabilityMigrationComplete")]
        public bool ScreenShareCapabilityMigrationComplete { get; set; }

        [JsonPropertyName("confirmPowerCommands")]
        public bool ConfirmPowerCommands { get; set; } = true;

        [JsonPropertyName("powerCommandNotifySeconds")]
        public int PowerCommandNotifySeconds { get; set; } = 5;

        [JsonPropertyName("enabledPlugins")]
        public List<string> EnabledPlugins { get; set; } = new()
        {
            "media", "volume", "clipboard", "power", "input", "notification",
            "file", "status", "command", "phone", "findphone", "screenshot",
            "wol", "mic", "lock", "ping", "screen"
        };

        [JsonPropertyName("userCommands")]
        public List<UserCommand> UserCommands { get; set; } = new()
        {
            new UserCommand { Name = "Open Notepad", Command = "notepad.exe" },
            new UserCommand { Name = "Open Calculator", Command = "calc.exe" }
        };

        [JsonPropertyName("hotkeys")]
        public List<HotkeyBinding> Hotkeys { get; set; } = new();
    }

    /// <summary>
    /// Thread-safe manager for application settings stored in %APPDATA%/LinkDeck/settings.json.
    /// </summary>
    public class AppSettings
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        private readonly string _filePath;
        private readonly object _lock = new();

        public AppSettingsData Data { get; private set; } = new();

        public event Action? SettingsSaved;

        public AppSettings(string? customConfigDir = null)
        {
            var configDir = customConfigDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LinkDeck");
            if (!Directory.Exists(configDir))
            {
                Directory.CreateDirectory(configDir);
            }
            _filePath = Path.Combine(configDir, "settings.json");
            Load();

            // Ensure receive folder exists
            try
            {
                if (!Directory.Exists(Data.ReceiveFolder))
                {
                    Directory.CreateDirectory(Data.ReceiveFolder);
                }
            }
            catch
            {
                // Ignore initial folder creation failure
            }
        }

        public void Save()
        {
            lock (_lock)
            {
                try
                {
                    var json = JsonSerializer.Serialize(Data, JsonOptions);
                    File.WriteAllText(_filePath, json);
                    SettingsSaved?.Invoke();
                    FileLogger.Info("AppSettings", "Settings saved successfully");
                }
                catch (Exception ex)
                {
                    FileLogger.Error("AppSettings", "Failed to save settings", ex);
                }
            }
        }

        private void Load()
        {
            lock (_lock)
            {
                if (!File.Exists(_filePath))
                {
                    Data = new AppSettingsData();
                    Save();
                    return;
                }

                try
                {
                    var json = File.ReadAllText(_filePath);
                    var loaded = JsonSerializer.Deserialize<AppSettingsData>(json, JsonOptions);
            Data = loaded ?? new AppSettingsData();
                }
                catch (Exception ex)
                {
                    FileLogger.Error("AppSettings", "Failed to parse settings.json, reverting to defaults", ex);
                    Data = new AppSettingsData();
                    Save();
                }
            }
        }
    }
}
