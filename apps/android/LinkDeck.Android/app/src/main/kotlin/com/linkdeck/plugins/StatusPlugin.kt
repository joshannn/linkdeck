package com.linkdeck.plugins

import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.BatteryManager
import android.os.Environment
import android.os.StatFs
import com.linkdeck.protocol.ConnectionManager
import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import com.linkdeck.util.Logger
import com.linkdeck.util.NetworkUtil
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.longOrNull
import kotlinx.serialization.json.put

data class PcRamStatus(val totalMb: Long, val usedMb: Long, val percent: Int)
data class PcBatteryStatus(val level: Int, val isCharging: Boolean, val hasBattery: Boolean)

data class PcStatus(
    val name: String = "",
    val ip: String = "",
    val user: String = "",
    val uptimeSeconds: Long = 0L,
    val cpuPercent: Int = 0,
    val ram: PcRamStatus = PcRamStatus(0, 0, 0),
    val battery: PcBatteryStatus = PcBatteryStatus(100, true, false),
    val osVersion: String = ""
)

/**
 * Handles PC system diagnostic monitoring on Android and reports Android battery/storage/network to PC.
 */
class StatusPlugin(
    private val context: Context,
    private val connectionManager: ConnectionManager
) : Plugin {
    override val name: String = "status"
    override val packetTypePrefix: String = "linkdeck.status."

    private val _pcStatusFlow = MutableStateFlow(PcStatus())
    val pcStatusFlow: StateFlow<PcStatus> = _pcStatusFlow.asStateFlow()

    override suspend fun initialize() {
        Logger.d("StatusPlugin", "Status plugin initialized")
    }

    override suspend fun handlePacket(connection: DeviceConnection, packet: Packet) {
        when (packet.type) {
            PacketType.STATUS_PC -> {
                parsePcStatus(packet)
            }
            PacketType.STATUS_REQUEST -> {
                sendPhoneStatus(connection)
            }
        }
    }

    private fun parsePcStatus(packet: Packet) {
        try {
            val body = packet.body
            val name = body["name"]?.jsonPrimitive?.content ?: "PC"
            val ip = body["ip"]?.jsonPrimitive?.content ?: ""
            val user = body["user"]?.jsonPrimitive?.content ?: ""
            val uptime = body["uptime"]?.jsonPrimitive?.longOrNull ?: 0L
            val cpu = body["cpu"]?.jsonPrimitive?.intOrNull ?: 0
            val os = body["os"]?.jsonPrimitive?.content ?: ""

            var ram = PcRamStatus(0, 0, 0)
            if (body.containsKey("ram")) {
                val rObj = body["ram"]?.jsonObject
                val total = rObj?.get("totalMb")?.jsonPrimitive?.longOrNull ?: 0L
                val used = rObj?.get("usedMb")?.jsonPrimitive?.longOrNull ?: 0L
                val pct = rObj?.get("percent")?.jsonPrimitive?.intOrNull ?: 0
                ram = PcRamStatus(total, used, pct)
            }

            var battery = PcBatteryStatus(100, true, false)
            if (body.containsKey("battery")) {
                val bObj = body["battery"]?.jsonObject
                val lvl = bObj?.get("level")?.jsonPrimitive?.intOrNull ?: 100
                val chg = bObj?.get("charging")?.jsonPrimitive?.booleanOrNull ?: true
                val hasB = bObj?.get("hasBattery")?.jsonPrimitive?.booleanOrNull ?: false
                battery = PcBatteryStatus(lvl, chg, hasB)
            }

            _pcStatusFlow.value = PcStatus(name, ip, user, uptime, cpu, ram, battery, os)
        } catch (e: Exception) {
            Logger.e("StatusPlugin", "Error parsing PC status: ${e.message}", e)
        }
    }

    fun requestPcStatus(deviceId: String) {
        connectionManager.send(deviceId, Packet(type = PacketType.STATUS_REQUEST))
    }

    fun sendPhoneStatus(connection: DeviceConnection) {
        try {
            // Battery
            val batteryIntent = context.registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
            val level = batteryIntent?.getIntExtra(BatteryManager.EXTRA_LEVEL, -1) ?: -1
            val scale = batteryIntent?.getIntExtra(BatteryManager.EXTRA_SCALE, -1) ?: -1
            val batteryPct = if (level >= 0 && scale > 0) (level * 100) / scale else 50
            val status = batteryIntent?.getIntExtra(BatteryManager.EXTRA_STATUS, -1) ?: -1
            val isCharging = status == BatteryManager.BATTERY_STATUS_CHARGING || status == BatteryManager.BATTERY_STATUS_FULL

            // Network
            val netType = NetworkUtil.getNetworkType(context)
            val wifiName = NetworkUtil.getWifiSsid(context)

            // Storage
            val stat = StatFs(Environment.getDataDirectory().path)
            val blockSize = stat.blockSizeLong
            val totalBytes = stat.blockCountLong * blockSize
            val freeBytes = stat.availableBlocksLong * blockSize

            val body = buildJsonObject {
                put("name", android.os.Build.MODEL)
                put("battery", buildJsonObject {
                    put("level", batteryPct)
                    put("charging", isCharging)
                })
                put("network", buildJsonObject {
                    put("type", netType)
                    put("signalStrength", 4)
                    put("wifiName", wifiName)
                })
                put("storageFree", freeBytes)
                put("storageTotal", totalBytes)
            }

            connection.send(Packet(type = PacketType.STATUS_PHONE, body = body))
        } catch (e: Exception) {
            Logger.w("StatusPlugin", "Error sending phone status: ${e.message}")
        }
    }

    override suspend fun shutdown() {
        _pcStatusFlow.value = PcStatus()
    }
}
