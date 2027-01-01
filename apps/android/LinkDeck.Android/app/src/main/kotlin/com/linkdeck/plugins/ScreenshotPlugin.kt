package com.linkdeck.plugins

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import com.linkdeck.protocol.ConnectionManager
import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.FileTransferManager
import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import com.linkdeck.util.Logger
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.serialization.json.jsonPrimitive

/**
 * Handles requesting and receiving high-resolution PC desktop screenshots over TLS.
 */
class ScreenshotPlugin(
    private val connectionManager: ConnectionManager,
    private val fileTransferManager: FileTransferManager
) : Plugin {
    override val name: String = "screenshot"
    override val packetTypePrefix: String = "linkdeck.screenshot."

    private val _latestScreenshotFlow = MutableStateFlow<Bitmap?>(null)
    val latestScreenshotFlow: StateFlow<Bitmap?> = _latestScreenshotFlow.asStateFlow()

    private val _isLoadingFlow = MutableStateFlow(false)
    val isLoadingFlow: StateFlow<Boolean> = _isLoadingFlow.asStateFlow()

    override suspend fun initialize() {
        Logger.d("ScreenshotPlugin", "Screenshot plugin initialized")
    }

    override suspend fun handlePacket(connection: DeviceConnection, packet: Packet) {
        if (packet.type == PacketType.SCREENSHOT_RESULT) {
            receiveScreenshotPayload(connection, packet)
        }
    }

    fun requestScreenshot(deviceId: String) {
        _isLoadingFlow.value = true
        connectionManager.send(deviceId, Packet(type = PacketType.SCREENSHOT_REQUEST))
        Logger.i("ScreenshotPlugin", "Requested PC screenshot from $deviceId")
    }

    private fun receiveScreenshotPayload(connection: DeviceConnection, packet: Packet) {
        if (packet.payloadPort <= 0 || packet.payloadSize <= 0) {
            _isLoadingFlow.value = false
            return
        }

        val host = connection.socket.inetAddress.hostAddress ?: return
        val transferId = packet.body["transferId"]?.jsonPrimitive?.content ?: "ss_${System.currentTimeMillis()}"

        fileTransferManager.receivePayload(
            transferId = transferId,
            host = host,
            port = packet.payloadPort,
            fileName = "screenshot_$transferId.jpg",
            expectedBytes = packet.payloadSize,
            expectedChecksum = packet.payloadChecksum,
            peer = connection, packetType = PacketType.SCREENSHOT_RESULT,
            onProgress = {},
            onComplete = { file ->
                _isLoadingFlow.value = false
                if (file != null && file.exists()) {
                    try {
                        val bmp = BitmapFactory.decodeFile(file.absolutePath)
                        _latestScreenshotFlow.value = bmp
                        file.delete()
                        Logger.i("ScreenshotPlugin", "Decoded PC screenshot bitmap successfully")
                    } catch (e: Exception) {
                        Logger.e("ScreenshotPlugin", "Failed to decode screenshot: ${e.message}", e)
                    }
                }
            }
        )
    }

    override suspend fun shutdown() {
        _latestScreenshotFlow.value = null
        _isLoadingFlow.value = false
    }
}
