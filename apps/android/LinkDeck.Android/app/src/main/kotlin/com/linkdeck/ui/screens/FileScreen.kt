package com.linkdeck.ui.screens

import android.content.Intent
import android.net.Uri
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Folder
import androidx.compose.material.icons.filled.FolderOpen
import androidx.compose.material.icons.filled.UploadFile
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.linkdeck.plugins.FilePlugin
import com.linkdeck.protocol.TransferProgress
import com.linkdeck.service.LinkDeckService
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.launch

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun FileScreen(
    service: LinkDeckService?,
    deviceId: String,
    onBack: () -> Unit,
    onOpenBrowsePc: () -> Unit
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val filePlugin = remember(service) { service?.pluginManager?.getPlugin("file") as? FilePlugin }
    val sharedFolderUri by service?.preferences?.sharedFolderUriFlow?.collectAsState(initial = null)
        ?: remember { mutableStateOf(null) }
    val receiveFolderUri by service?.preferences?.receiveFolderUriFlow?.collectAsState(initial = null)
        ?: remember { mutableStateOf(null) }

    var activeTransfer by remember { mutableStateOf<TransferProgress?>(null) }

    LaunchedEffect(filePlugin) {
        filePlugin?.transferProgressFlow?.collectLatest { prog ->
            activeTransfer = prog
        }
    }

    val pickFilesLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.GetMultipleContents()
    ) { uris: List<Uri> ->
        uris.forEach { uri -> filePlugin?.sendFileToPc(deviceId, uri) }
        if (uris.isNotEmpty()) {
            Toast.makeText(context, "Sending ${uris.size} file(s) to PC...", Toast.LENGTH_SHORT).show()
        }
    }

    val pickSharedFolderLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.OpenDocumentTree()
    ) { uri: Uri? ->
        if (uri != null) {
            try {
                context.contentResolver.takePersistableUriPermission(
                    uri,
                    Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION
                )
            } catch (_: Exception) {
            }
            scope.launch { service?.preferences?.setSharedFolderUri(uri.toString()) }
        }
    }

    val pickReceiveFolderLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.OpenDocumentTree()
    ) { uri: Uri? ->
        if (uri != null) {
            try {
                context.contentResolver.takePersistableUriPermission(
                    uri,
                    Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION
                )
            } catch (_: Exception) {
            }
            scope.launch { service?.preferences?.setReceiveFolderUri(uri.toString()) }
        }
    }

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text("Files & Transfers") },
                navigationIcon = {
                    IconButton(onClick = onBack) {
                        Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "Back")
                    }
                }
            )
        }
    ) { padding ->
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(padding)
                .verticalScroll(rememberScrollState())
                .padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp)
        ) {
            Button(
                onClick = { pickFilesLauncher.launch("*/*") },
                modifier = Modifier.fillMaxWidth().heightIn(min = 54.dp)
            ) {
                Icon(Icons.Default.UploadFile, null)
                Spacer(Modifier.width(8.dp))
                Text("Select Files to Send to PC")
            }

            OutlinedButton(
                onClick = onOpenBrowsePc,
                modifier = Modifier.fillMaxWidth().heightIn(min = 54.dp)
            ) {
                Icon(Icons.Default.FolderOpen, null)
                Spacer(Modifier.width(8.dp))
                Text("Browse Shared PC Folders")
            }

            Text("Interrupted? Send the same file again within 24 hours to resume on compatible devices (up to 512 MiB).",
                style = MaterialTheme.typography.bodySmall)
            activeTransfer?.let { prog ->
                Card(modifier = Modifier.fillMaxWidth()) {
                    Column(modifier = Modifier.padding(14.dp)) {
                        Text(prog.fileName, fontWeight = FontWeight.Bold)
                        Spacer(Modifier.height(6.dp))
                        val pct = if (prog.totalBytes > 0) prog.bytesTransferred.toFloat() / prog.totalBytes.toFloat() else 0f
                        LinearProgressIndicator(progress = { pct.coerceIn(0f, 1f) }, modifier = Modifier.fillMaxWidth())
                        Spacer(Modifier.height(4.dp))
                        Text(
                            text = "${prog.bytesTransferred / 1024} KB / ${prog.totalBytes / 1024} KB" +
                                    (if (prog.isComplete) " • Done" else "") +
                                    (prog.error?.let { " • Error: $it" } ?: ""),
                            style = MaterialTheme.typography.bodySmall
                        )
                    }
                }
            }

            HorizontalDivider()

            Text("Phone Storage Folders", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)

            OutlinedButton(
                onClick = { pickReceiveFolderLauncher.launch(null) },
                modifier = Modifier.fillMaxWidth()
            ) {
                Icon(Icons.Default.Folder, null)
                Spacer(Modifier.width(8.dp))
                Text(if (receiveFolderUri == null) "Receive Folder: Downloads/LinkDeck (Default)" else "Receive Folder: Custom SAF Set")
            }

            OutlinedButton(
                onClick = { pickSharedFolderLauncher.launch(null) },
                modifier = Modifier.fillMaxWidth()
            ) {
                Icon(Icons.Default.FolderOpen, null)
                Spacer(Modifier.width(8.dp))
                Text(if (sharedFolderUri == null) "Share a Phone Folder with PC (None)" else "Shared Phone Folder Configured")
            }
        }
    }
}
