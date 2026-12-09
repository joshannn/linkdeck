package com.linkdeck.ui.screens

import android.Manifest
import android.os.Build
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.linkdeck.service.LinkDeckService
import com.linkdeck.util.PermissionHelper
import kotlinx.coroutines.launch

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SettingsScreen(
    service: LinkDeckService?,
    onBack: () -> Unit
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val prefs = service?.preferences ?: return

    val deviceName by prefs.deviceNameFlow.collectAsState(initial = android.os.Build.MODEL)
    val startOnBoot by prefs.startOnBootFlow.collectAsState(initial = false)
    val autoClipboard by prefs.autoClipboardFlow.collectAsState(initial = true)
    val confirmPower by prefs.confirmPowerFlow.collectAsState(initial = true)
    val volKeysControlPc by prefs.volumeKeysControlPcFlow.collectAsState(initial = true)
    val hapticFeedback by prefs.hapticFeedbackFlow.collectAsState(initial = true)
    val dndMode by prefs.dndModeFlow.collectAsState(initial = false)
    val doubleTapRight by prefs.gestureDoubleTapRightFlow.collectAsState(initial = "next")
    val doubleTapLeft by prefs.gestureDoubleTapLeftFlow.collectAsState(initial = "previous")

    var nameInput by remember(deviceName) { mutableStateOf(deviceName) }
    var refreshTick by remember { mutableIntStateOf(0) }

    val runtimePermLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.RequestMultiplePermissions()
    ) {
        refreshTick++
    }

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text("Settings & Permissions") },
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
            Text("Device Identity", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)

            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedTextField(
                    value = nameInput,
                    onValueChange = { nameInput = it },
                    label = { Text("Phone Display Name") },
                    modifier = Modifier.weight(1f),
                    singleLine = true
                )
                Button(onClick = {
                    scope.launch {
                        prefs.setDeviceName(nameInput.trim().ifEmpty { android.os.Build.MODEL })
                        Toast.makeText(context, "Saved device name", Toast.LENGTH_SHORT).show()
                    }
                }) { Text("Save") }
            }

            HorizontalDivider()
            Text("Behavior", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)

            ToggleRow("Do Not Disturb (Stop notification mirroring)", dndMode) {
                scope.launch { prefs.setDndMode(it) }
            }
            ToggleRow("Start background service on boot", startOnBoot) {
                scope.launch { prefs.setStartOnBoot(it) }
            }
            ToggleRow("Volume keys control PC volume on Media screen", volKeysControlPc) {
                scope.launch { prefs.setVolumeKeysControlPc(it) }
            }
            ToggleRow("Haptic feedback on gestures", hapticFeedback) {
                scope.launch { prefs.setHapticFeedback(it) }
            }
            ToggleRow("Confirm Shutdown / Restart / Sign out", confirmPower) {
                scope.launch { prefs.setConfirmPower(it) }
            }
            ToggleRow("Auto-sync foreground clipboard", autoClipboard) {
                scope.launch { prefs.setAutoClipboard(it) }
            }

            HorizontalDivider()
            Text("Media Gesture Actions", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)

            ToggleRow("Double-tap RIGHT seeks +10s (Off = Next Track)", doubleTapRight == "seek_forward") {
                scope.launch { prefs.setGestureDoubleTapRight(if (it) "seek_forward" else "next") }
            }
            ToggleRow("Double-tap LEFT seeks -10s (Off = Previous Track)", doubleTapLeft == "seek_backward") {
                scope.launch { prefs.setGestureDoubleTapLeft(if (it) "seek_backward" else "previous") }
            }

            HorizontalDivider()
            Text("Reliability & Permissions", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)

            keyForRefresh(refreshTick) {
                val batteryOk = PermissionHelper.isIgnoringBatteryOptimizations(context)
                PermissionCard(
                    title = "Battery Optimization (Doze Exemption)",
                    status = if (batteryOk) "Unrestricted (Recommended)" else "Optimized (May disconnect in background)",
                    actionLabel = if (batteryOk) "Check Settings" else "Allow Unrestricted",
                    onClick = { PermissionHelper.requestIgnoreBatteryOptimizations(context) }
                )

                val listenerOk = PermissionHelper.isNotificationListenerEnabled(context)
                PermissionCard(
                    title = "Notification & Media Session Access",
                    status = if (listenerOk) "Granted" else "Not granted (Needed for Notification Mirror & Phone Media Control)",
                    actionLabel = "Open Access Settings",
                    onClick = { PermissionHelper.openNotificationListenerSettings(context) }
                )

                val notifOk = PermissionHelper.hasNotificationPermission(context)
                val nearbyOk = PermissionHelper.hasNearbyWifiPermission(context)
                val smsOk = PermissionHelper.hasSmsPermissions(context)
                val callLogOk = PermissionHelper.hasCallLogPermission(context)
                val phoneOk = PermissionHelper.hasPhoneStatePermission(context)

                PermissionCard(
                    title = "Runtime Permissions (Calls, SMS, Notifications, Wi-Fi)",
                    status = "Notifications: ${okStr(notifOk)} • Nearby Wi-Fi: ${okStr(nearbyOk)} • SMS: ${okStr(smsOk)} • Call history: ${okStr(callLogOk)} • Phone: ${okStr(phoneOk)}",
                    actionLabel = "Grant Permissions",
                    onClick = {
                        val list = buildList {
                            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                                add(Manifest.permission.POST_NOTIFICATIONS)
                                add(Manifest.permission.NEARBY_WIFI_DEVICES)
                            } else {
                                add(Manifest.permission.ACCESS_FINE_LOCATION)
                            }
                            add(Manifest.permission.READ_SMS)
                            add(Manifest.permission.SEND_SMS)
                            add(Manifest.permission.READ_PHONE_STATE)
                            add(Manifest.permission.READ_CALL_LOG)
                            add(Manifest.permission.READ_CONTACTS)
                        }.toTypedArray()
                        runtimePermLauncher.launch(list)
                    }
                )

                val adminOk = PermissionHelper.isDeviceAdminActive(context)
                PermissionCard(
                    title = "Remote Lock Phone (Device Admin — Optional)",
                    status = if (adminOk) "Enabled" else "Disabled (Opt-in to allow PC to lock your screen)",
                    actionLabel = if (adminOk) "Manage in Settings" else "Enable Device Admin",
                    onClick = { PermissionHelper.requestDeviceAdmin(context) }
                )
            }
            Spacer(Modifier.height(12.dp))
        }
    }
}

@Composable
private fun keyForRefresh(tick: Int, content: @Composable () -> Unit) {
    if (tick >= 0) content()
}

private fun okStr(ok: Boolean) = if (ok) "OK" else "Denied"

@Composable
private fun ToggleRow(label: String, checked: Boolean, onCheckedChange: (Boolean) -> Unit) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically
    ) {
        Text(label, modifier = Modifier.weight(1f).padding(end = 12.dp), style = MaterialTheme.typography.bodyMedium)
        Switch(checked = checked, onCheckedChange = onCheckedChange)
    }
}

@Composable
private fun PermissionCard(title: String, status: String, actionLabel: String, onClick: () -> Unit) {
    Card(modifier = Modifier.fillMaxWidth()) {
        Column(modifier = Modifier.padding(14.dp)) {
            Text(title, style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.Bold)
            Spacer(Modifier.height(4.dp))
            Text(status, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            Spacer(Modifier.height(8.dp))
            OutlinedButton(onClick = onClick) { Text(actionLabel) }
        }
    }
}
