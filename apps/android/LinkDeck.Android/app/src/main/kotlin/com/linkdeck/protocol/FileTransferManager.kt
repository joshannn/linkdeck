package com.linkdeck.protocol

import com.linkdeck.util.Logger
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.io.File
import java.io.InputStream
import java.util.concurrent.ConcurrentHashMap
import javax.net.ssl.SSLServerSocket
import javax.net.ssl.SSLSocket

/**
 * Progress update for active file / payload transfer.
 */
data class TransferProgress(
    val transferId: String,
    val fileName: String,
    val bytesTransferred: Long,
    val totalBytes: Long,
    val isComplete: Boolean = false,
    val error: String? = null
)

/**
 * Manages separate TLS connections for high-volume payloads (files, screenshots, album art)
 * using dynamic ports (17161 - 17260) with SHA-256 integrity verification.
 */
class FileTransferManager(
    private val tlsSocketFactory: TlsSocketFactory,
    private val scope: CoroutineScope,
    private val downloadsDir: File
) {
    internal val resumeCache = ResumeCache(File(downloadsDir, "resume"))
    private val activeTransfers = ConcurrentHashMap<String, Job>()
    private val activeSockets = ConcurrentHashMap<String, Any>() // Socket or ServerSocket

    init {
        if (!downloadsDir.exists()) {
            downloadsDir.mkdirs()
        }
    }

    /**
     * Sends an InputStream as a payload on a dedicated ephemeral TLS server socket.
     * Returns the allocated port and payload checksum.
     */
    suspend fun startSendSession(
        transferId: String,
        sourceStream: InputStream,
        totalBytes: Long,
        fileName: String,
        peer: DeviceConnection,
        packetType: String,
        precomputedChecksum: String,
        onProgress: (TransferProgress) -> Unit
    ): Pair<Int, String> = withContext(Dispatchers.IO) {
        if (!peer.allows(packetType, true)) {
            sourceStream.close()
            error("Payload sending is disabled or the device disconnected")
        }
        val checksum = precomputedChecksum
        try {
            VerifiedPayload.validate(totalBytes, checksum)
        } catch (ex: IllegalArgumentException) {
            sourceStream.close()
            throw ex
        }
        var serverSocket: SSLServerSocket? = null
        var chosenPort = 0

        // Find available port in range 17161-17260
        for (port in Packet.FILE_PORT_MIN..Packet.FILE_PORT_MAX) {
            try {
                serverSocket = tlsSocketFactory.createServerSocket(port, expectedFingerprint = peer.remoteFingerprint)
                chosenPort = port
                break
            } catch (ignored: Exception) {
            }
        }

        if (serverSocket == null) {
            try { sourceStream.close() } catch (_: Exception) {}
            throw IllegalStateException("No available port in range ${Packet.FILE_PORT_MIN}-${Packet.FILE_PORT_MAX}")
        }

        serverSocket.soTimeout = 30000 // 30 second accept timeout
        activeSockets[transferId] = serverSocket

        val job = scope.launch(Dispatchers.IO) {
            var clientSocket: SSLSocket? = null
            try {
                Logger.i("FileTransferManager", "Waiting for peer to connect on port $chosenPort for transfer $transferId")
                clientSocket = serverSocket.accept() as SSLSocket
                activeSockets[transferId] = clientSocket

                val offset = if (packetType == PacketType.FILE_SEND && peer.supportsResume) {
                    clientSocket.soTimeout = 30000
                    java.io.DataInputStream(clientSocket.inputStream).readLong()
                } else 0L
                sourceStream.use { input ->
                    BufferedOutputStream(clientSocket.outputStream, 32768).use { output ->
                        VerifiedPayload.copy(input, output, totalBytes, checksum,
                            { isActive && peer.allows(packetType, true) },
                            { onProgress(TransferProgress(transferId, fileName, it, totalBytes)) }, offset)
                    }
                }
                onProgress(TransferProgress(transferId, fileName, totalBytes, totalBytes, isComplete = true))
            } catch (e: Exception) {
                if (e !is CancellationException) {
                    Logger.e("FileTransferManager", "Send error for $transferId: ${e.message}", e)
                    onProgress(TransferProgress(transferId, fileName, 0, totalBytes, error = e.message))
                }
            } finally {
                try {
                    sourceStream.close()
                } catch (ignored: Exception) {
                }
                try {
                    clientSocket?.close()
                } catch (ignored: Exception) {
                }
                try {
                    serverSocket.close()
                } catch (ignored: Exception) {
                }
                activeSockets.remove(transferId)
                activeTransfers.remove(transferId)
            }
        }

        activeTransfers[transferId] = job
        Pair(chosenPort, checksum)
    }

    /**
     * Connects to a remote sender's payload server socket, downloads the file,
     * verifies its SHA-256 checksum, and saves it to [downloadsDir].
     */
    fun receivePayload(
        transferId: String,
        host: String,
        port: Int,
        fileName: String,
        expectedBytes: Long,
        expectedChecksum: String,
        peer: DeviceConnection,
        packetType: String,
        onProgress: (TransferProgress) -> Unit,
        onComplete: (File?) -> Unit
    ) {
        val sanitizedName = File(fileName).name.replace("[^a-zA-Z0-9._-]".toRegex(), "_")
        val destFile = File(downloadsDir, "${java.util.UUID.randomUUID()}-${sanitizedName.takeLast(160)}")

        val job = scope.launch(Dispatchers.IO) {
            var socket: SSLSocket? = null
            try {
                Logger.i("FileTransferManager", "Connecting to $host:$port to receive $sanitizedName ($expectedBytes bytes)")
                require(port in Packet.FILE_PORT_MIN..Packet.FILE_PORT_MAX) { "Invalid payload port" }
                VerifiedPayload.validate(expectedBytes, expectedChecksum)
                val resume = packetType == PacketType.FILE_SEND && peer.supportsResume
                val required = if (resume && expectedBytes <= ResumeCache.MAX_SIZE) expectedBytes * 2 else expectedBytes
                check(required <= downloadsDir.usableSpace) { "Insufficient space for transfer" }
                check(peer.allows(packetType, false)) { "Transfer access ended" }
                socket = tlsSocketFactory.createClientSocket(host, port, peer.remoteFingerprint, timeoutMs = 15000)
                activeSockets[transferId] = socket

                BufferedInputStream(socket.inputStream, 32768).use { input ->
                    val allowed = { isActive && peer.allows(packetType, false) }
                    val progress = { n: Long -> onProgress(TransferProgress(transferId, sanitizedName, n, expectedBytes)) }
                    socket.soTimeout = 120000
                    if (resume) {
                        resumeCache.receive(input, socket.outputStream, destFile, checkNotNull(peer.remoteDeviceId),
                            checkNotNull(peer.remoteFingerprint), fileName, expectedBytes, expectedChecksum,
                            allowed, { !isActive || peer.state.value is ConnectionState.Paired && !allowed() }, progress)
                    } else VerifiedPayload.receive(input, destFile, expectedBytes, expectedChecksum, allowed, progress)
                }
                onProgress(TransferProgress(transferId, sanitizedName, expectedBytes, expectedBytes, isComplete = true))
                onComplete(destFile)
            } catch (e: Exception) {
                Logger.e("FileTransferManager", "Error receiving payload $transferId: ${e.message}", e)
                onProgress(TransferProgress(transferId, sanitizedName, 0, expectedBytes, error = e.message))
                onComplete(null)
            } finally {
                try {
                    socket?.close()
                } catch (ignored: Exception) {
                }
                activeSockets.remove(transferId)
                activeTransfers.remove(transferId)
            }
        }

        activeTransfers[transferId] = job
    }

    /**
     * Cancels an active file transfer, closes its network socket, and deletes partial files.
     */
    fun cancelTransfer(transferId: String) {
        activeTransfers[transferId]?.cancel()
        val socket = activeSockets.remove(transferId)
        if (socket is SSLSocket) {
            try {
                socket.close()
            } catch (ignored: Exception) {
            }
        } else if (socket is SSLServerSocket) {
            try {
                socket.close()
            } catch (ignored: Exception) {
            }
        }
    }
}
