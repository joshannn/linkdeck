package com.linkdeck.ui.screens

import android.widget.Toast
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Download
import androidx.compose.material.icons.filled.Folder
import androidx.compose.material.icons.filled.InsertDriveFile
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material3.Card
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import com.linkdeck.plugins.FilePlugin
import com.linkdeck.service.LinkDeckService

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun FileBrowserScreen(
    service: LinkDeckService?,
    deviceId: String,
    onBack: () -> Unit
) {
    val context = LocalContext.current
    val filePlugin = remember(service) { service?.pluginManager?.getPlugin("file") as? FilePlugin }
    val entries by filePlugin?.browseEntriesFlow?.collectAsState() ?: remember { mutableStateOf(emptyList()) }
    val browseError by filePlugin?.browseErrorFlow?.collectAsState() ?: remember { mutableStateOf<String?>(null) }
    val pathStack = remember { mutableStateListOf("/") }

    val currentPath = pathStack.lastOrNull() ?: "/"

    LaunchedEffect(deviceId, currentPath) {
        filePlugin?.requestBrowse(deviceId, currentPath)
    }

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text("PC Files: $currentPath") },
                navigationIcon = {
                    IconButton(onClick = {
                        if (pathStack.size > 1) {
                            pathStack.removeAt(pathStack.lastIndex)
                        } else {
                            onBack()
                        }
                    }) {
                        Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "Up")
                    }
                },
                actions = {
                    IconButton(onClick = { filePlugin?.requestBrowse(deviceId, currentPath) }) {
                        Icon(Icons.Default.Refresh, contentDescription = "Refresh")
                    }
                }
            )
        }
    ) { padding ->
        if (entries.isEmpty()) {
            Column(
                modifier = Modifier
                    .fillMaxSize()
                    .padding(padding)
                    .padding(24.dp),
                verticalArrangement = Arrangement.Center,
                horizontalAlignment = Alignment.CenterHorizontally
            ) {
                Text(
                    browseError ?: if (currentPath == "/") {
                        "No shared folders are available. Add folders in LinkDeck PC Settings."
                    } else {
                        "This shared folder is empty."
                    },
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
            }
        } else {
            LazyColumn(
                modifier = Modifier
                    .fillMaxSize()
                    .padding(padding)
                    .padding(12.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                items(entries, key = { it.relativePath }) { entry ->
                    Card(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clickable {
                                if (entry.isDirectory) {
                                    pathStack.add(entry.relativePath)
                                } else {
                                    filePlugin?.requestDownload(deviceId, entry.relativePath)
                                    Toast.makeText(context, "Downloading ${entry.name}...", Toast.LENGTH_SHORT).show()
                                }
                            }
                    ) {
                        Row(
                            modifier = Modifier.padding(14.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Icon(
                                imageVector = if (entry.isDirectory) Icons.Default.Folder else Icons.Default.InsertDriveFile,
                                contentDescription = null,
                                tint = if (entry.isDirectory) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant
                            )
                            Spacer(Modifier.width(12.dp))
                            Column(modifier = Modifier.weight(1f)) {
                                Text(entry.name, style = MaterialTheme.typography.titleSmall)
                                if (!entry.isDirectory) {
                                    Text(
                                        "${entry.size / 1024} KB",
                                        style = MaterialTheme.typography.bodySmall,
                                        color = MaterialTheme.colorScheme.onSurfaceVariant
                                    )
                                }
                            }
                            if (!entry.isDirectory) {
                                IconButton(onClick = {
                                    filePlugin?.requestDownload(deviceId, entry.relativePath)
                                    Toast.makeText(context, "Downloading ${entry.name}...", Toast.LENGTH_SHORT).show()
                                }) {
                                    Icon(Icons.Default.Download, contentDescription = "Download")
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}
