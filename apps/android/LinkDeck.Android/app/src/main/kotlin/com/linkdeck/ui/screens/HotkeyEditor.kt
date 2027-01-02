package com.linkdeck.ui.screens

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.unit.dp

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun HotkeyEditor(
    initial: Hotkey, existing: Boolean, favorite: Boolean,
    onSave: (Hotkey, Boolean) -> Unit, onRemove: () -> Unit, onDismiss: () -> Unit
) {
    var key by remember(initial) { mutableStateOf(initial) }
    var pin by remember(initial) { mutableStateOf(favorite) }
    var confirmDelete by remember { mutableStateOf(false) }
    var expanded by remember { mutableStateOf(false) }
    val focus = LocalFocusManager.current
    if (confirmDelete) {
        AlertDialog(
            onDismissRequest = { confirmDelete = false },
            title = { Text("Delete ${initial.label}?") },
            text = { Text("This removes the key from My keys and Favorites on this PC.") },
            confirmButton = { TextButton(onClick = onRemove) { Text("Delete") } },
            dismissButton = { TextButton(onClick = { confirmDelete = false }) { Text("Cancel") } }
        )
        return
    }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(if (existing) "Edit hotkey" else "New hotkey") },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedTextField(value = key.label, singleLine = true, label = { Text("Button name") },
                    placeholder = { Text("e.g. Mute meeting") },
                    onValueChange = { if (it.length <= 24) key = key.copy(label = it) })
                FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    Hotkey.choices.forEach { mod ->
                        FilterChip(selected = mod in key.modifiers, label = { Text(mod) }, onClick = {
                            focus.clearFocus()
                            val selected = if (mod in key.modifiers) key.modifiers - mod else key.modifiers + mod
                            key = key.copy(modifiers = Hotkey.choices.filter { it in selected })
                        })
                    }
                }
                Box {
                    OutlinedButton(onClick = { focus.clearFocus(); expanded = true }, modifier = Modifier.fillMaxWidth()) {
                        Text(if (key.key.isEmpty()) "Choose a key" else key.shortcut().chord)
                    }
                    DropdownMenu(expanded = expanded, onDismissRequest = { expanded = false },
                        modifier = Modifier.heightIn(max = 280.dp)) {
                        Hotkey.keys.chunked(3).forEach { row ->
                            Row {
                                row.forEach { name ->
                                    TextButton(onClick = { key = key.copy(key = name); expanded = false },
                                        modifier = Modifier.width(84.dp), contentPadding = PaddingValues(2.dp)) { Text(name) }
                                }
                            }
                        }
                    }
                }
                val hint = when {
                    key.modifiers.isEmpty() && key.key in Hotkey.letters -> "Choose a modifier for letters and numbers."
                    key.key == "Del" && "Ctrl" in key.modifiers && "Alt" in key.modifiers -> "Windows reserves Ctrl+Alt+Del."
                    else -> "Use a shortcut the focused Windows app already understands."
                }
                Text(hint, style = MaterialTheme.typography.bodySmall)
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Checkbox(checked = pin, onCheckedChange = { pin = it })
                    Text("Pin to favorites")
                }
                if (existing) TextButton(onClick = { confirmDelete = true }) {
                    Text("Delete hotkey", color = MaterialTheme.colorScheme.error)
                }
            }
        },
        confirmButton = {
            Button(enabled = key.valid(), onClick = { onSave(key.copy(label = key.label.trim()), pin) }) { Text("Save key") }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Cancel") } }
    )
}
