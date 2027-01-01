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
import java.io.FileInputStream
import java.io.FileOutputStream
import java.io.InputStream
import java.io.OutputStream
import java.security.DigestInputStream
import java.security.DigestOutputStream
import java.security.MessageDigest
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicBoolean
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
        precomputedChecksum: String = "",
        onProgress: (TransferProgress) -> Unit
    ): Pair<Int, String> = withContext(Dispatchers.IO) {
        if (!peer.allows(packetType, true)) {
            sourceStream.close()
            error("Payload sending is disabled or the device disconnected")
        }
        var checksum = precomputedChecksum
        if (checksum.isEmpty() && sourceStream is FileInputStream) {
            try {
                val digest = MessageDigest.getInstance("SHA-256")
                val buf = ByteArray(32768)
                val channel = sourceStream.channel
                val origPos = channel.position()
                while (true) {
                    val r = sourceStream.read(buf)
                    if (r == -1) break
                    digest.update(buf, 0, r)
                }
                channel.position(origPos)
                checksum = digest.digest().joinToString("") { "%02x".format(it) }
            } catch (e: Exception) {
                Logger.w("FileTransferManager", "Could not precompute FileInputStream SHA-256: ${e.message}")
            }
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

                val digest = MessageDigest.getInstance("SHA-256")
                val digestOut = DigestOutputStream(BufferedOutputStream(clientSocket.outputStream, 32768), digest)

                val buffer = ByteArray(32768)
                var bytesSent = 0L

                sourceStream.use { input ->
                    digestOut.use { output ->
                        while (isActive) {
                            val read = input.read(buffer)
                            if (read == -1) break
                            check(peer.allows(packetType, true)) { "Transfer access ended" }
                            output.write(buffer, 0, read)
                            bytesSent += read
                            onProgress(TransferProgress(transferId, fileName, bytesSent, totalBytes))
                        }
                        output.flush()
                    }
                }

                val finalHash = digest.digest().joinToString("") { "%02x".format(it) }
                Logger.i("FileTransferManager", "Send complete for $transferId. SHA256: $finalHash")
                onProgress(TransferProgress(transferId, fileName, bytesSent, totalBytes, isComplete = true))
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
        val destFile = File(downloadsDir, sanitizedName)
        val partFile = File(downloadsDir, "$sanitizedName.part_${System.currentTimeMillis()}")

        val job = scope.launch(Dispatchers.IO) {
            var socket: SSLSocket? = null
            var success = false
            try {
                Logger.i("FileTransferManager", "Connecting to $host:$port to receive $sanitizedName ($expectedBytes bytes)")
                check(peer.allows(packetType, false)) { "Transfer access ended" }
                socket = tlsSocketFactory.createClientSocket(host, port, peer.remoteFingerprint, timeoutMs = 15000)
                activeSockets[transferId] = socket

                val digest = MessageDigest.getInstance("SHA-256")
                val digestIn = DigestInputStream(BufferedInputStream(socket.inputStream, 32768), digest)

                var bytesRead = 0L
                val buffer = ByteArray(32768)

                FileOutputStream(partFile).use { fileOut ->
                    digestIn.use { input ->
                        while (isActive) {
                            val read = input.read(buffer)
                            if (read == -1) break
                            check(peer.allows(packetType, false)) { "Transfer access ended" }
                            fileOut.write(buffer, 0, read)
                            bytesRead += read
                            onProgress(TransferProgress(transferId, sanitizedName, bytesRead, expectedBytes))
                        }
                    }
                }

                val calculatedChecksum = digest.digest().joinToString("") { "%02x".format(it) }

                if (expectedChecksum.isNotEmpty() && !calculatedChecksum.equals(expectedChecksum, ignoreCase = true)) {
                    Logger.e("FileTransferManager", "Checksum mismatch for $sanitizedName! Expected $expectedChecksum, got $calculatedChecksum")
                    partFile.delete()
                    onProgress(TransferProgress(transferId, sanitizedName, bytesRead, expectedBytes, error = "Checksum verification failed"))
                    onComplete(null)
                    return@launch
                }

                check(isActive && peer.allows(packetType, false)) { "Transfer access ended" }
                // Rename temporary file to target name
                if (destFile.exists()) {
                    destFile.delete()
                }
                if (partFile.renameTo(destFile)) {
                    success = true
                    Logger.i("FileTransferManager", "File successfully received and verified: ${destFile.absolutePath}")
                    onProgress(TransferProgress(transferId, sanitizedName, bytesRead, expectedBytes, isComplete = true))
                    onComplete(destFile)
                } else {
                    partFile.delete()
                    onProgress(TransferProgress(transferId, sanitizedName, bytesRead, expectedBytes, error = "Failed to rename partial file"))
                    onComplete(null)
                }
            } catch (e: Exception) {
                Logger.e("FileTransferManager", "Error receiving payload $transferId: ${e.message}", e)
                partFile.delete()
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
