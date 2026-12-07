using System;
using System.Threading.Tasks;
using LinkDeck.Core.Protocol;

namespace LinkDeck.Core.Plugins
{
    /// <summary>
    /// Common interface for all LinkDeck feature plugins.
    /// </summary>
    public interface IPlugin
    {
        /// <summary>
        /// Unique plugin name identifier, e.g. "media", "clipboard", "power".
        /// </summary>
        string Name { get; }

        /// <summary>
        /// Prefix of packet types this plugin handles, e.g. "linkdeck.media."
        /// </summary>
        string PacketTypePrefix { get; }

        /// <summary>
        /// Initializes the plugin with references to the connection manager and other dependencies.
        /// </summary>
        Task InitializeAsync();

        /// <summary>
        /// Processes an incoming packet destined for this plugin from a paired device.
        /// </summary>
        Task HandlePacketAsync(DeviceConnection connection, Packet packet);

        /// <summary>
        /// Cleans up any resources, timers, or hooks held by the plugin.
        /// </summary>
        Task ShutdownAsync();
    }
}
