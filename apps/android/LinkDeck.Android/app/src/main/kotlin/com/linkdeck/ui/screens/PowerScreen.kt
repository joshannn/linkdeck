package com.linkdeck.ui.screens

import android.widget.Toast
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.automirrored.filled.ExitToApp
import androidx.compose.material.icons.filled.ArrowDropDown
import androidx.compose.material.icons.filled.Bedtime
import androidx.compose.material.icons.filled.Cancel
import androidx.compose.material.icons.filled.Lock
import androidx.compose.material.icons.filled.PowerSettingsNew
import androidx.compose.material.icons.filled.RestartAlt
import androidx.compose.material.icons.filled.Save
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Checkbox
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import com.linkdeck.plugins.PowerPlugin
import com.linkdeck.service.LinkDeckService
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.launch

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun PowerScreen(
    service: LinkDeckService?,
    deviceId: String,
    onBack: () -> Unit
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val powerPlugin = remember(service) { service?.pluginManager?.getPlugin("power") as? PowerPlugin }
    val confirmDanger by service?.preferences?.confirmPowerFlow?.collectAsState(initial = true)
        ?: remember { mutableStateOf(true) }

    var selectedDelaySec by remember { mutableIntStateOf(0) }
    var showDelayMenu by remember { mutableStateOf(false) }
    var pendingConfirmAction by remember { mutableStateOf<Pair<String, String>?>(null) }
    var dontAskAgain by remember { mutableStateOf(false) }

    val delayOptions = listOf(
        0 to "Immediate (0s)",
        300 to "In 5 minutes",
        900 to "In 15 minutes",
        1800 to "In 30 minutes",
        3600 to "In 1 hour"
    )

    LaunchedEffect(powerPlugin) {
        powerPlugin?.powerAckFlow?.collectLatest { ack ->
            val msg = if (ack.message.isNotEmpty()) ack.message else "${ack.action}: ${ack.status}"
            Toast.makeText(context, msg, Toast.LENGTH_SHORT).show()
        }
    }

    fun triggerAction(action: String, label: String, dangerous: Boolean) {
        if (dangerous && confirmDanger) {
            dontAskAgain = false
            pendingConfirmAction = action to label
        } else {
            powerPlugin?.sendPowerCommand(deviceId, action, selectedDelaySec)
        }
    }

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text("PC Power Control") },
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
                .padding(16.dp)
                .verticalScroll(rememberScrollState()),
            verticalArrangement = Arrangement.spacedBy(12.dp)
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Text("Execution Delay:", style = MaterialTheme.typography.titleSmall)
                Box {
                    OutlinedButton(onClick = { showDelayMenu = true }) {
                        Text(delayOptions.first { it.first == selectedDelaySec }.second)
                        Icon(Icons.Default.ArrowDropDown, null)
                    }
                    DropdownMenu(expanded = showDelayMenu, onDismissRequest = { showDelayMenu = false }) {
                        delayOptions.forEach { (sec, title) ->
                            DropdownMenuItem(
                                text = { Text(title) },
                                onClick = {
                                    selectedDelaySec = sec
                                    showDelayMenu = false
                                }
                            )
                        }
                    }
                }
            }

            PowerActionButton("Lock PC", Icons.Default.Lock) {
                triggerAction("lock", "Lock PC", dangerous = false)
            }
            PowerActionButton("Sleep", Icons.Default.Bedtime) {
                triggerAction("sleep", "Sleep PC", dangerous = false)
            }
            PowerActionButton("Hibernate", Icons.Default.Save) {
                triggerAction("hibernate", "Hibernate PC", dangerous = false)
            }
            PowerActionButton("Sign Out", Icons.AutoMirrored.Filled.ExitToApp, isDanger = true) {
                triggerAction("signout", "Sign Out", dangerous = true)
            }
            PowerActionButton("Restart", Icons.Default.RestartAlt, isDanger = true) {
                triggerAction("restart", "Restart PC", dangerous = true)
            }
            PowerActionButton("Shutdown", Icons.Default.PowerSettingsNew, isDanger = true) {
                triggerAction("shutdown", "Shutdown PC", dangerous = true)
            }

            Spacer(Modifier.height(8.dp))

            OutlinedButton(
                onClick = { powerPlugin?.cancelScheduledPower(deviceId) },
                modifier = Modifier.fillMaxWidth().height(54.dp)
            ) {
                Icon(Icons.Default.Cancel, contentDescription = null)
                Spacer(Modifier.width(8.dp))
                Text("Cancel Scheduled Shutdown / Power Action")
            }
        }
    }

    pendingConfirmAction?.let { (action, label) ->
        AlertDialog(
            onDismissRequest = { pendingConfirmAction = null },
            title = { Text("Confirm $label?") },
            text = {
                Column {
                    val delayNote = if (selectedDelaySec > 0) " after ${selectedDelaySec / 60} min" else " immediately"
                    Text("Your PC will execute '$label'$delayNote.")
                    Spacer(Modifier.height(8.dp))
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Checkbox(checked = dontAskAgain, onCheckedChange = { dontAskAgain = it })
                        Text("Don't ask confirmation again")
                    }
                }
            },
            confirmButton = {
                Button(
                    onClick = {
                        if (dontAskAgain) {
                            scope.launch { service?.preferences?.setConfirmPower(false) }
                        }
                        powerPlugin?.sendPowerCommand(deviceId, action, selectedDelaySec)
                        pendingConfirmAction = null
                    },
                    colors = ButtonDefaults.buttonColors(containerColor = MaterialTheme.colorScheme.error)
                ) { Text("Proceed") }
            },
            dismissButton = {
                TextButton(onClick = { pendingConfirmAction = null }) { Text("Cancel") }
            }
        )
    }
}

@Composable
private fun PowerActionButton(
    label: String,
    icon: ImageVector,
    isDanger: Boolean = false,
    onClick: () -> Unit
) {
    Button(
        onClick = onClick,
        modifier = Modifier.fillMaxWidth().height(54.dp),
        colors = if (isDanger) {
            ButtonDefaults.buttonColors(
                containerColor = MaterialTheme.colorScheme.errorContainer,
                contentColor = MaterialTheme.colorScheme.onErrorContainer
            )
        } else {
            ButtonDefaults.buttonColors()
        }
    ) {
        Icon(icon, contentDescription = null)
        Spacer(Modifier.width(10.dp))
        Text(label)
    }
}
