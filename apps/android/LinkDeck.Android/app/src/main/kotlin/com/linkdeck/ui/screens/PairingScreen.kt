package com.linkdeck.ui.screens

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Security
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.linkdeck.protocol.PairingState
import com.linkdeck.service.LinkDeckService

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun PairingScreen(
    service: LinkDeckService?,
    deviceId: String,
    deviceName: String,
    code: String,
    onFinished: () -> Unit
) {
    val pairingState by service?.pairingManager?.pairingState?.collectAsState()
        ?: return

    LaunchedEffect(pairingState) {
        if (pairingState is PairingState.Paired || pairingState is PairingState.Idle) {
            onFinished()
        }
    }

    val prompt = pairingState as? PairingState.Request
    if (prompt != null && (prompt.deviceId != deviceId || prompt.code != code)) return
    BackHandler(enabled = prompt != null) {
        prompt?.let { service.connectionManager.rejectPairing(it) }
    }

    Scaffold(
        topBar = { TopAppBar(title = { Text("Pair Device") }) }
    ) { padding ->
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(padding)
                .padding(24.dp),
            verticalArrangement = Arrangement.Center,
            horizontalAlignment = Alignment.CenterHorizontally
        ) {
            Icon(
                imageVector = Icons.Default.Security,
                contentDescription = null,
                tint = MaterialTheme.colorScheme.primary,
                modifier = Modifier.size(64.dp)
            )

            Spacer(Modifier.height(16.dp))

            Text(
                text = prompt?.deviceName ?: deviceName,
                style = MaterialTheme.typography.headlineSmall,
                fontWeight = FontWeight.Bold
            )

            Spacer(Modifier.height(8.dp))

            Text(
                text = "Confirm that the exact same 6-digit security code appears on your PC:",
                style = MaterialTheme.typography.bodyMedium,
                textAlign = TextAlign.Center,
                color = MaterialTheme.colorScheme.onSurfaceVariant
            )

            Spacer(Modifier.height(24.dp))

            Card(
                colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.primaryContainer)
            ) {
                Text(
                    text = code.chunked(3).joinToString(" "),
                    fontSize = 38.sp,
                    fontFamily = FontFamily.Monospace,
                    fontWeight = FontWeight.Bold,
                    color = MaterialTheme.colorScheme.onPrimaryContainer,
                    modifier = Modifier.padding(horizontal = 28.dp, vertical = 16.dp)
                )
            }

            Spacer(Modifier.height(24.dp))

            when (val state = pairingState) {
                is PairingState.OutgoingRequest -> {
                    Text(
                        text = "Waiting for confirmation on your PC...",
                        style = MaterialTheme.typography.bodyMedium
                    )
                    Spacer(Modifier.height(24.dp))
                    OutlinedButton(onClick = {
                        service.connectionManager.rejectPairing(state)
                    }) {
                        Text("Cancel Pairing")
                    }
                }

                is PairingState.Failed -> {
                    Text(
                        text = state.reason,
                        color = MaterialTheme.colorScheme.error,
                        style = MaterialTheme.typography.bodyLarge
                    )
                    Spacer(Modifier.height(16.dp))
                    Button(onClick = {
                        service.pairingManager.dismissFailure(state)
                    }) {
                        Text("Back")
                    }
                }

                is PairingState.Paired, PairingState.Idle -> Unit

                is PairingState.IncomingRequest -> {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(16.dp)
                    ) {
                        OutlinedButton(
                            onClick = {
                                service.connectionManager.rejectPairing(state)
                            },
                            modifier = Modifier.weight(1f),
                            colors = ButtonDefaults.outlinedButtonColors(contentColor = MaterialTheme.colorScheme.error)
                        ) {
                            Text("Reject")
                        }

                        Button(
                            onClick = {
                                service.connectionManager.acceptPairing(state)
                            },
                            modifier = Modifier.weight(1f)
                        ) {
                            Text("Confirm & Pair")
                        }
                    }
                }
            }
        }
    }
}
