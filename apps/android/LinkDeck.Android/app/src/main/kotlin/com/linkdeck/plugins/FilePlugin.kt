package com.linkdeck.plugins

import android.content.ContentValues
import android.content.Context
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.DocumentsContract
import android.provider.MediaStore
import com.linkdeck.protocol.ConnectionManager
import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.FileTransferManager
import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import com.linkdeck.protocol.TransferProgress
import com.linkdeck.util.AppPreferences
import com.linkdeck.util.Logger
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.longOrNull
import kotlinx.serialization.json.put
import java.io.File
import java.io.FileInputStream

data class PcFileEntry(val name: String, val isDirectory: Boolean, val size: Long, val modifiedMs: Long, val relativePath: String)

/**
 * Handles file transfers between phone and PC, Android MediaStore persistence,
 * and bi-directional remote folder browsing.
 */
class FilePlugin(
    private val context: Context,
    private val scope: CoroutineScope,
    private val preferences: AppPreferences,
    private val connectionManager: ConnectionManager,
    private val fileTransferManager: FileTransferManager
) : Plugin {
    override val name: String = "file"
    override val packetTypePrefix: String = "linkdeck.file."

    private val _browseEntriesFlow = MutableStateFlow<List<PcFileEntry>>(emptyList())
    val browseEntriesFlow: StateFlow<List<PcFileEntry>> = _browseEntriesFlow.asStateFlow()
    private val _browseErrorFlow = MutableStateFlow<String?>(null)
    val browseErrorFlow: StateFlow<String?> = _browseErrorFlow.asStateFlow()

    private val _transferProgressFlow = MutableSharedFlow<TransferProgress>(extraBufferCapacity = 16)
    val transferProgressFlow: SharedFlow<TransferProgress> = _transferProgressFlow.asSharedFlow()

    override suspend fun initialize() {
        Logger.d("FilePlugin", "File plugin initialized")
    }

    override suspend fun handlePacket(connection: DeviceConnection, packet: Packet) {
        when (packet.type) {
            PacketType.FILE_SEND -> {
                receiveIncomingFile(connection, packet)
            }
            PacketType.FILE_BROWSE_REQUEST -> {
                handleIncomingBrowseRequest(connection, packet)
            }
            PacketType.FILE_BROWSE_DOWNLOAD -> {
                handleIncomingBrowseDownload(connection, packet)
            }
            PacketType.FILE_BROWSE_LIST -> {
                parseBrowseList(packet)
            }
            PacketType.FILE_RECEIVED -> {
                val fileName = packet.body["filename"]?.jsonPrimitive?.content ?: "File"
                Logger.i("FilePlugin", "PC confirmed receipt of: $fileName")
            }
        }
    }

    private fun receiveIncomingFile(connection: DeviceConnection, packet: Packet) {
        val body = packet.body
        val fileName = body["filename"]?.jsonPrimitive?.content ?: "download.bin"
        val size = packet.payloadSize
        val host = connection.socket.inetAddress.hostAddress ?: return

        Logger.i("FilePlugin", "Receiving incoming file from PC: $fileName ($size bytes)")

        val transferId = "dl_${System.currentTimeMillis()}"
        fileTransferManager.receivePayload(
            transferId = transferId,
            host = host,
            port = packet.payloadPort,
            fileName = fileName,
            expectedBytes = size,
            expectedChecksum = packet.payloadChecksum,
            expectedPeerFingerprint = connection.remoteFingerprint,
            onProgress = { progress ->
                _transferProgressFlow.tryEmit(progress)
            },
            onComplete = { file ->
                if (file != null) {
                    val finalPath = saveReceivedFileToTarget(file, fileName)
                    Logger.i("FilePlugin", "File successfully received: $finalPath")
                    connection.send(Packet(
                        type = PacketType.FILE_RECEIVED,
                        body = buildJsonObject {
                            put("filename", fileName)
                            put("path", finalPath)
                            put("status", "ok")
                        }
                    ))
                }
            }
        )
    }

    private fun saveReceivedFileToTarget(tempFile: File, fileName: String): String {
        try {
            val customUriStr = kotlinx.coroutines.runBlocking { preferences.receiveFolderUriFlow.first() }
            if (!customUriStr.isNullOrEmpty()) {
                val treeUri = Uri.parse(customUriStr)
                val parentDocId = DocumentsContract.getTreeDocumentId(treeUri)
                val parentDocUri = DocumentsContract.buildDocumentUriUsingTree(treeUri, parentDocId)
                val newDocUri = DocumentsContract.createDocument(
                    context.contentResolver,
                    parentDocUri,
                    "application/octet-stream",
                    fileName
                )
                if (newDocUri != null) {
                    context.contentResolver.openOutputStream(newDocUri)?.use { out ->
                        FileInputStream(tempFile).use { input -> input.copyTo(out) }
                    }
                    tempFile.delete()
                    return newDocUri.toString()
                }
            }

            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                val values = ContentValues().apply {
                    put(MediaStore.Downloads.DISPLAY_NAME, fileName)
                    put(MediaStore.Downloads.RELATIVE_PATH, "${Environment.DIRECTORY_DOWNLOADS}/LinkDeck")
                    put(MediaStore.Downloads.IS_PENDING, 1)
                }
                val resolver = context.contentResolver
                val itemUri = resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values)
                if (itemUri != null) {
                    resolver.openOutputStream(itemUri)?.use { out ->
                        FileInputStream(tempFile).use { input -> input.copyTo(out) }
                    }
                    values.clear()
                    values.put(MediaStore.Downloads.IS_PENDING, 0)
                    resolver.update(itemUri, values, null, null)
                    tempFile.delete()
                    return itemUri.toString()
                }
            }
        } catch (e: Exception) {
            Logger.w("FilePlugin", "MediaStore/SAF save fallback to local file: ${e.message}")
        }
        return tempFile.absolutePath
    }

    private fun handleIncomingBrowseRequest(connection: DeviceConnection, packet: Packet) {
        scope.launch {
            val entries = mutableListOf<JsonObject>()
            val sharedUriStr = preferences.sharedFolderUriFlow.first()
            if (!sharedUriStr.isNullOrEmpty()) {
                try {
                    val treeUri = Uri.parse(sharedUriStr)
                    val reqPath = packet.body["path"]?.jsonPrimitive?.content ?: "/"
                    val docId = if (reqPath == "/" || reqPath.isEmpty()) {
                        DocumentsContract.getTreeDocumentId(treeUri)
                    } else {
                        reqPath
                    }
                    val childrenUri = DocumentsContract.buildChildDocumentsUriUsingTree(treeUri, docId)
                    val projection = arrayOf(
                        DocumentsContract.Document.COLUMN_DOCUMENT_ID,
                        DocumentsContract.Document.COLUMN_DISPLAY_NAME,
                        DocumentsContract.Document.COLUMN_MIME_TYPE,
                        DocumentsContract.Document.COLUMN_SIZE,
                        DocumentsContract.Document.COLUMN_LAST_MODIFIED
                    )
                    context.contentResolver.query(childrenUri, projection, null, null, null)?.use { cursor ->
                        while (cursor.moveToNext()) {
                            val childId = cursor.getString(0)
                            val displayName = cursor.getString(1) ?: "item"
                            val mime = cursor.getString(2) ?: ""
                            val size = cursor.getLong(3)
                            val mod = cursor.getLong(4)
                            val isDir = mime == DocumentsContract.Document.MIME_TYPE_DIR
                            entries.add(buildJsonObject {
                                put("name", displayName)
                                put("isDirectory", isDir)
                                put("size", size)
                                put("modifiedMs", mod)
                                put("relativePath", childId)
                            })
                        }
                    }
                } catch (e: Exception) {
                    Logger.e("FilePlugin", "Error browsing Android shared folder: ${e.message}", e)
                }
            }
            connection.send(Packet(
                type = PacketType.FILE_BROWSE_LIST,
                body = buildJsonObject { put("entries", JsonArray(entries)) }
            ))
        }
    }

    private fun handleIncomingBrowseDownload(connection: DeviceConnection, packet: Packet) {
        scope.launch {
            val sharedUriStr = preferences.sharedFolderUriFlow.first() ?: return@launch
            val docId = packet.body["path"]?.jsonPrimitive?.content ?: return@launch
            try {
                val treeUri = Uri.parse(sharedUriStr)
                val docUri = DocumentsContract.buildDocumentUriUsingTree(treeUri, docId)
                val fileName = getFileName(docUri) ?: "download.bin"
                val fileSize = context.contentResolver.openFileDescriptor(docUri, "r")?.use { it.statSize } ?: 0L
                val sha256 = computeSha256(docUri)
                val inputStream = context.contentResolver.openInputStream(docUri) ?: return@launch
                val transferId = "up_${System.currentTimeMillis()}"
                val (port, checksum) = fileTransferManager.startSendSession(
                    transferId = transferId,
                    sourceStream = inputStream,
                    totalBytes = fileSize,
                    fileName = fileName,
                    expectedPeerFingerprint = connection.remoteFingerprint,
                    precomputedChecksum = sha256,
                    onProgress = { _transferProgressFlow.tryEmit(it) }
                )
                connection.send(Packet(
                    type = PacketType.FILE_SEND,
                    body = buildJsonObject {
                        put("filename", fileName)
                        put("size", fileSize)
                        put("mimeType", context.contentResolver.getType(docUri) ?: "application/octet-stream")
                    },
                    payloadSize = fileSize,
                    payloadPort = port,
                    payloadChecksum = checksum
                ))
            } catch (e: Exception) {
                Logger.e("FilePlugin", "Error serving shared phone file: ${e.message}", e)
            }
        }
    }

    private fun parseBrowseList(packet: Packet) {
        try {
            val list = mutableListOf<PcFileEntry>()
            packet.body["entries"]?.jsonArray?.forEach { el ->
                if (el is JsonObject) {
                    val name = el["name"]?.jsonPrimitive?.content ?: ""
                    val isDir = el["isDirectory"]?.jsonPrimitive?.booleanOrNull ?: false
                    val size = el["size"]?.jsonPrimitive?.longOrNull ?: 0L
                    val mod = el["modifiedMs"]?.jsonPrimitive?.longOrNull ?: 0L
                    val rel = el["relativePath"]?.jsonPrimitive?.content ?: name
                    list.add(PcFileEntry(name, isDir, size, mod, rel))
                }
            }
            _browseEntriesFlow.value = list
            _browseErrorFlow.value = packet.body["error"]?.jsonPrimitive?.content?.takeIf { it.isNotBlank() }
        } catch (e: Exception) {
            Logger.e("FilePlugin", "Error parsing browse list: ${e.message}", e)
            _browseErrorFlow.value = "The PC returned an unreadable folder listing."
        }
    }

    // --- Outgoing Actions ---

    fun requestBrowse(deviceId: String, path: String = "/") {
        _browseEntriesFlow.value = emptyList()
        _browseErrorFlow.value = null
        val body = buildJsonObject { put("path", path) }
        connectionManager.send(deviceId, Packet(type = PacketType.FILE_BROWSE_REQUEST, body = body))
    }

    fun requestDownload(deviceId: String, relativePath: String) {
        val body = buildJsonObject { put("path", relativePath) }
        connectionManager.send(deviceId, Packet(type = PacketType.FILE_BROWSE_DOWNLOAD, body = body))
    }

    private fun computeSha256(uri: Uri): String {
        return try {
            val digest = java.security.MessageDigest.getInstance("SHA-256")
            val buf = ByteArray(32768)
            context.contentResolver.openInputStream(uri)?.use { stream ->
                while (true) {
                    val read = stream.read(buf)
                    if (read == -1) break
                    digest.update(buf, 0, read)
                }
            } ?: return ""
            digest.digest().joinToString("") { "%02x".format(it) }
        } catch (_: Exception) {
            ""
        }
    }

    fun sendFileToPc(deviceId: String, uri: Uri) {
        scope.launch {
            try {
                val contentResolver = context.contentResolver
                val fileName = getFileName(uri) ?: "upload.bin"
                val fileSize = contentResolver.openFileDescriptor(uri, "r")?.use { it.statSize } ?: 0L
                val sha256 = computeSha256(uri)
                val inputStream = contentResolver.openInputStream(uri) ?: return@launch

                val conn = connectionManager.activeConnections.value[deviceId] ?: run {
                    inputStream.close()
                    return@launch
                }
                val transferId = "up_${System.currentTimeMillis()}"

                val (port, checksum) = fileTransferManager.startSendSession(
                    transferId = transferId,
                    sourceStream = inputStream,
                    totalBytes = fileSize,
                    fileName = fileName,
                    expectedPeerFingerprint = conn.remoteFingerprint,
                    precomputedChecksum = sha256,
                    onProgress = { progress ->
                        _transferProgressFlow.tryEmit(progress)
                    }
                )

                val body = buildJsonObject {
                    put("filename", fileName)
                    put("size", fileSize)
                    put("mimeType", contentResolver.getType(uri) ?: "application/octet-stream")
                }

                conn.send(Packet(
                    type = PacketType.FILE_SEND,
                    body = body,
                    payloadSize = fileSize,
                    payloadPort = port,
                    payloadChecksum = checksum
                ))

                Logger.i("FilePlugin", "Dispatched file send to PC: $fileName ($fileSize bytes)")
            } catch (e: Exception) {
                Logger.e("FilePlugin", "Failed to send file: ${e.message}", e)
            }
        }
    }

    private fun getFileName(uri: Uri): String? {
        var name: String? = null
        if (uri.scheme == "content") {
            val cursor = context.contentResolver.query(uri, null, null, null, null)
            cursor?.use {
                if (it.moveToFirst()) {
                    val idx = it.getColumnIndex(android.provider.OpenableColumns.DISPLAY_NAME)
                    if (idx >= 0) name = it.getString(idx)
                }
            }
        }
        if (name == null) {
            name = uri.path?.substringAfterLast('/')
        }
        return name
    }

    override suspend fun shutdown() {
        _browseEntriesFlow.value = emptyList()
    }
}
