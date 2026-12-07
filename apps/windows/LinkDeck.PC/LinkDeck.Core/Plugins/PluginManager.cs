using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LinkDeck.Core.Config;
using LinkDeck.Core.Logging;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Plugins
{
    /// <summary>
    /// Central manager for LinkDeck plugins:
    /// - Registers feature plugins
    /// - Routes incoming packets to the matching plugin by type prefix
    /// - Enforces per-device and global plugin enable/disable settings
    /// - Prevents plugin exceptions from affecting the connection or other plugins
    /// </summary>
    public class PluginManager
    {
        private readonly ConcurrentDictionary<string, IPlugin> _plugins = new(StringComparer.OrdinalIgnoreCase);
        private readonly AppSettings _appSettings;
        private readonly DeviceStore _deviceStore;

        public PluginManager(AppSettings appSettings, DeviceStore deviceStore)
        {
            _appSettings = appSettings ?? throw new ArgumentNullException(nameof(appSettings));
            _deviceStore = deviceStore ?? throw new ArgumentNullException(nameof(deviceStore));
        }

        public void RegisterPlugin(IPlugin plugin)
        {
            if (plugin == null) throw new ArgumentNullException(nameof(plugin));
            _plugins[plugin.Name] = plugin;
            FileLogger.Debug("PluginManager", $"Registered plugin: {plugin.Name} (prefix: {plugin.PacketTypePrefix})");
        }

        public IPlugin? GetPlugin(string name)
        {
            _plugins.TryGetValue(name, out var plugin);
            return plugin;
        }

        public IReadOnlyCollection<IPlugin> GetAllPlugins() => _plugins.Values.ToList();

        public async Task InitializeAllAsync()
        {
            foreach (var plugin in _plugins.Values)
            {
                try
                {
                    await plugin.InitializeAsync().ConfigureAwait(false);
                    FileLogger.Info("PluginManager", $"Initialized plugin: {plugin.Name}");
                }
                catch (Exception ex)
                {
                    FileLogger.Error("PluginManager", $"Failed to initialize plugin {plugin.Name}", ex);
                }
            }
        }

        public async Task RoutePacketAsync(DeviceConnection connection, Packet packet)
        {
            var deviceId = connection.RemoteDeviceId;
            if (string.IsNullOrEmpty(deviceId)) return;

            var matchingPlugin = _plugins.Values.FirstOrDefault(p =>
                packet.Type.StartsWith(p.PacketTypePrefix, StringComparison.OrdinalIgnoreCase));

            if (matchingPlugin == null)
            {
                FileLogger.Debug("PluginManager", $"No plugin registered for packet type: {packet.Type}");
                return;
            }

            // Check if plugin is enabled globally in settings
            if (!_appSettings.Data.EnabledPlugins.Contains(matchingPlugin.Name, StringComparer.OrdinalIgnoreCase))
            {
                FileLogger.Debug("PluginManager", $"Plugin {matchingPlugin.Name} is disabled globally in settings. Dropping packet.");
                return;
            }

            // Check if plugin is enabled for this specific paired device
            var paired = _deviceStore.Get(deviceId);
            if (paired != null && paired.EnabledPlugins.Count > 0 &&
                !paired.EnabledPlugins.Contains(matchingPlugin.Name, StringComparer.OrdinalIgnoreCase))
            {
                FileLogger.Debug("PluginManager", $"Plugin {matchingPlugin.Name} is disabled for device {deviceId}. Dropping packet.");
                return;
            }

            try
            {
                await matchingPlugin.HandlePacketAsync(connection, packet).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                FileLogger.Error("PluginManager", $"Unhandled exception in plugin {matchingPlugin.Name} handling {packet.Type}", ex);
            }
        }

        public async Task ShutdownAllAsync()
        {
            foreach (var plugin in _plugins.Values)
            {
                try
                {
                    await plugin.ShutdownAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    FileLogger.Warning("PluginManager", $"Error shutting down plugin {plugin.Name}: {ex.Message}");
                }
            }
        }
    }
}
