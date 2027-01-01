package com.linkdeck.plugins

import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PairingManager
import com.linkdeck.util.Logger
import java.util.concurrent.ConcurrentHashMap

/**
 * Registry and packet dispatcher for Android feature plugins.
 */
class PluginManager(
    private val pairingManager: PairingManager
) {
    private val plugins = ConcurrentHashMap<String, Plugin>()

    fun registerPlugin(plugin: Plugin) {
        plugins[plugin.name] = plugin
        Logger.d("PluginManager", "Registered plugin: ${plugin.name} (${plugin.packetTypePrefix})")
    }

    fun getPlugin(name: String): Plugin? = plugins[name]

    fun getAllPlugins(): List<Plugin> = plugins.values.toList()

    suspend fun initializeAll() {
        for (plugin in plugins.values) {
            try {
                plugin.initialize()
                Logger.i("PluginManager", "Initialized plugin: ${plugin.name}")
            } catch (e: Exception) {
                Logger.e("PluginManager", "Failed to initialize plugin ${plugin.name}: ${e.message}", e)
            }
        }
    }

    suspend fun routePacket(connection: DeviceConnection, packet: Packet) {
        val devId = connection.remoteDeviceId ?: return

        val matchingPlugin = plugins.values.firstOrNull {
            packet.type.startsWith(it.packetTypePrefix, ignoreCase = true)
        }

        if (matchingPlugin == null) {
            Logger.d("PluginManager", "No plugin registered for packet type: ${packet.type}")
            return
        }

        // The service dispatches asynchronously. Recheck after the coroutine handoff.
        if (!pairingManager.isDevicePaired(devId) || !connection.allows(packet.type, sending = false)) return

        try {
            matchingPlugin.handlePacket(connection, packet)
        } catch (e: Exception) {
            Logger.e("PluginManager", "Unhandled error in plugin ${matchingPlugin.name} handling ${packet.type}: ${e.message}", e)
        }
    }

    suspend fun shutdownAll() {
        for (plugin in plugins.values) {
            try {
                plugin.shutdown()
            } catch (e: Exception) {
                Logger.w("PluginManager", "Error shutting down plugin ${plugin.name}: ${e.message}")
            }
        }
    }
}
