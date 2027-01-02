package com.linkdeck.ui.screens

import android.content.Context
import androidx.activity.compose.BackHandler
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.runtime.saveable.rememberSaveable
import android.widget.Toast
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.grid.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.*
import androidx.compose.material.icons.filled.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.semantics.*
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.linkdeck.plugins.InputPlugin
import com.linkdeck.protocol.PacketType
import com.linkdeck.service.LinkDeckService
import kotlinx.coroutines.launch

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ControlScreen(service: LinkDeckService?, deviceId: String, onBack: () -> Unit, onOpenPresentation: () -> Unit) {
    val context = LocalContext.current
    val input = remember(service) { service?.pluginManager?.getPlugin("input") as? InputPlugin }
    val device = service?.pairingManager?.pairedDevices?.collectAsState()?.value?.find { it.deviceId == deviceId }
    val peer = service?.connectionManager?.activeConnections?.collectAsState()?.value?.get(deviceId)
    val problem = when {
        device == null || peer == null || input == null -> "PC offline"
        !peer.allows(PacketType.INPUT_KEYBOARD, true) -> "Check Input in Device privacy"
        else -> null
    }
    val prefs = remember { context.getSharedPreferences("keyboard_favorites", Context.MODE_PRIVATE) }
    val target = "$deviceId/${device?.certFingerprint}"
    val customKey = "hotkeys/$target"
    var custom by remember(target) { mutableStateOf(Hotkey.restore(prefs.getString(customKey, null))) }
    var editor by remember(target) { mutableStateOf<Hotkey?>(null) }
    var favorites by remember(target) { mutableStateOf(KeyboardShortcuts.favorites(prefs.getString(target, null), custom)) }
    var page by remember(deviceId) { mutableStateOf(KeyboardPage.Favorites) }
    var editing by remember(target) { mutableStateOf(false) }
    var expanded by rememberSaveable(target) { mutableStateOf(false) }
    var query by remember(target) { mutableStateOf("") }
    var typing by remember(target) { mutableStateOf(false) }
    val focus = LocalFocusManager.current
    val requester = remember { FocusRequester() }
    var draft by remember(target) { mutableStateOf("") }
    var modifiers by remember(peer, problem) { mutableStateOf(listOf<String>()) }
    val grid = rememberLazyGridState()
    val scope = rememberCoroutineScope()
    val ready = problem == null && !editing

    fun send(ok: Boolean?) {
        if (ok != true) Toast.makeText(context, "Could not send. Check your connection and Input permission.", Toast.LENGTH_SHORT).show()
    }
    fun persist() {
        prefs.edit().putString(target, favorites.joinToString("|") { it.id })
            .putString(customKey, Hotkey.save(custom)).apply()
    }
    fun favorite(shortcut: KeyboardShortcut) {
        favorites = if (shortcut in favorites) favorites - shortcut else listOf(shortcut) + favorites
        persist()
    }
    fun select(next: KeyboardPage) {
        modifiers = emptyList()
        query = ""
        page = next
        scope.launch { grid.scrollToItem(0) }
    }

    editor?.let { initial ->
        val exists = custom.any { it.id == initial.id }
        HotkeyEditor(initial, exists, !exists || favorites.any { it.id == initial.id },
            onSave = { saved, pin ->
                custom = if (exists) custom.map { if (it.id == saved.id) saved else it } else custom + saved
                val item = saved.shortcut()
                favorites = when {
                    !pin -> favorites.filterNot { it.id == saved.id }
                    favorites.any { it.id == saved.id } -> favorites.map { if (it.id == saved.id) item else it }
                    else -> listOf(item) + favorites
                }
                persist()
                editor = null
                expanded = true
                select(KeyboardPage.Custom)
            },
            onRemove = {
                custom = custom.filterNot { it.id == initial.id }
                favorites = favorites.filterNot { it.id == initial.id }
                persist()
                editor = null
            },
            onDismiss = { editor = null }
        )
    }

    fun runShortcut(shortcut: KeyboardShortcut) {
        send(when {
            shortcut.id == "Win+Left" -> input?.placeWindow(deviceId, true)
            shortcut.id == "Win+Right" -> input?.placeWindow(deviceId, false)
            shortcut.modifiers.isEmpty() -> input?.sendSpecialKey(deviceId, shortcut.key)
            else -> input?.sendKeyCombo(deviceId, shortcut.key, shortcut.modifiers)
        })
    }
    fun collapse() {
        focus.clearFocus()
        typing = false
        editing = false
        expanded = false
        select(KeyboardPage.Favorites)
    }
    BackHandler(enabled = expanded || typing) { collapse() }
    val daily = favorites.take(8)
    Scaffold(topBar = {
        TopAppBar(
            title = {
                Column {
                    Text(if (editing) "Edit keys" else "Control", style = MaterialTheme.typography.titleLarge)
                    Text(problem ?: device?.deviceName.orEmpty(), style = MaterialTheme.typography.labelMedium,
                        maxLines = 1, overflow = TextOverflow.Ellipsis,
                        color = if (problem == null) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.error)
                }
            },
            navigationIcon = {
                IconButton(onClick = { if (expanded || typing) collapse() else onBack() }) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back") }
            },
            actions = {
                if (!expanded) IconButton(onClick = onOpenPresentation) {
                    Icon(Icons.Default.PresentToAll, "Presentation")
                }
                IconButton(enabled = device != null, onClick = { editor = Hotkey.new() }) {
                    Icon(Icons.Filled.Add, "Create hotkey")
                }
                if (editing) TextButton(onClick = { collapse() }) { Text("Done") }
                else IconButton(enabled = device != null, onClick = {
                    expanded = true
                    typing = false
                    editing = true
                    select(if (page == KeyboardPage.Keys || page == KeyboardPage.Favorites) KeyboardPage.Edit else page)
                }) { Icon(Icons.Filled.Edit, "Edit keys and favorites") }
            }
        )
    }) { insets ->
        BoxWithConstraints(Modifier.fillMaxSize().padding(insets).consumeWindowInsets(insets).imePadding()
            .padding(horizontal = 12.dp, vertical = 4.dp)) {
            val wide = maxWidth >= 600.dp && maxWidth > maxHeight
            val compact = maxHeight < 420.dp
            val pad: @Composable (Modifier) -> Unit = { area ->
                key(peer) { ControlPad(input, deviceId, ready, area) }
            }
            val tools: @Composable (Modifier) -> Unit = { area ->
                Column(area, verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    if (!editing) {
                        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(5.dp)) {
                            @Composable fun RowScope.action(label: String, enabled: Boolean = ready, click: () -> Unit) {
                                FilledTonalButton(click, Modifier.weight(1f).height(48.dp), enabled = enabled,
                                    shape = RoundedCornerShape(12.dp), contentPadding = PaddingValues(0.dp)) {
                                    Text(label, maxLines = 1)
                                }
                            }
                            action(if (typing) "Hide" else "Type") {
                                if (typing) collapse() else {
                                    collapse()
                                    typing = true
                                }
                            }
                            listOf("Esc", "Tab", "Enter").forEach { name ->
                                action(name) { send(input?.sendSpecialKey(deviceId, name)) }
                            }
                            action(if (expanded) "Less" else "More", true) {
                                if (expanded) collapse() else {
                                    collapse()
                                    expanded = true
                                }
                            }
                        }
                    }
                    if (typing) {
                        LaunchedEffect(Unit) { requester.requestFocus() }
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            OutlinedTextField(draft, { draft = it }, Modifier.weight(1f).focusRequester(requester),
                                placeholder = { Text("Type on PC") }, maxLines = 2)
                            FilledIconButton(enabled = ready && draft.isNotEmpty(), onClick = {
                                if (input?.sendText(deviceId, draft) == true) draft = "" else send(false)
                            }) { Icon(Icons.AutoMirrored.Filled.Send, "Send text") }
                        }
                    } else if (!expanded) {
                        val count = if (compact) 4 else 8
                        daily.take(count).chunked(4).forEach { row ->
                            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(5.dp)) {
                                row.forEach { shortcut ->
                                    val label = when (shortcut.id) {
                                        "Win+Left" -> "Left half"
                                        "Win+Right" -> "Right half"
                                        "Alt+Tab" -> "Switch"
                                        else -> shortcut.label
                                    }
                                    Surface(onClick = { runShortcut(shortcut) }, enabled = ready,
                                        modifier = Modifier.weight(1f).height(if (compact) 50.dp else 68.dp),
                                        color = MaterialTheme.colorScheme.surfaceVariant, shape = RoundedCornerShape(12.dp)) {
                                        Column(horizontalAlignment = Alignment.CenterHorizontally,
                                            verticalArrangement = Arrangement.Center) {
                                            Icon(keyIcon(shortcut.chord), null, Modifier.size(20.dp), tint = MaterialTheme.colorScheme.primary)
                                            Text(label, maxLines = 1, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.labelMedium)
                                        }
                                    }
                                }
                                repeat(4 - row.size) { Spacer(Modifier.weight(1f)) }
                            }
                        }
                    } else {
                        OutlinedTextField(query, { query = it; scope.launch { grid.scrollToItem(0) } }, Modifier.fillMaxWidth(), singleLine = true,
                            placeholder = { Text("Find a shortcut or key combination") },
                            trailingIcon = {
                                if (query.isNotEmpty()) IconButton({ query = ""; focus.clearFocus() }) {
                                    Icon(Icons.Default.Close, "Clear search")
                                }
                            })
                        Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(7.dp)) {
                            KeyboardPage.entries.filter { !editing || it != KeyboardPage.Keys }.forEach { section ->
                                FilterChip(selected = page == section, onClick = { select(section) },
                                    label = {
                                        if (section == KeyboardPage.Favorites) Icon(Icons.Filled.Star, "Favorites", Modifier.size(19.dp))
                                        else Text(section.title)
                                    })
                            }
                        }
                        val manual = page == KeyboardPage.Keys && query.isBlank()
                        LazyVerticalGrid(
                            columns = GridCells.Adaptive(if (manual) 72.dp else 94.dp),
                            state = grid,
                            modifier = Modifier.fillMaxSize().clip(RoundedCornerShape(20.dp)).background(Color(0xFF0C121D)),
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                            verticalArrangement = Arrangement.spacedBy(8.dp),
                            contentPadding = PaddingValues(10.dp)
                        ) {
                            if (editing) item(span = { GridItemSpan(maxLineSpan) }) {
                                Text(if (page == KeyboardPage.Custom) "Tap to edit a custom key." else "Tap to pin or unpin. The first eight pins appear on Control.",
                                    color = Color.White, style = MaterialTheme.typography.bodySmall)
                            }
                            if (manual) {
                                item(span = { GridItemSpan(maxLineSpan) }) {
                                    Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                                        Hotkey.choices.forEach { name ->
                                            val mod = name.lowercase()
                                            DeckKey(name, modifier = Modifier.weight(1f), active = mod in modifiers, enabled = ready) {
                                                modifiers = if (mod in modifiers) modifiers - mod else modifiers + mod
                                            }
                                        }
                                    }
                                }
                                val keys = listOf("Esc", "Tab", "Enter", "Space", "Backspace", "Del", "Home", "End", "PgUp", "PgDn",
                                    "Left", "Up", "Down", "Right", "Win") + (1..12).map { "F$it" } +
                                    if (modifiers.isEmpty()) emptyList() else Hotkey.letters
                                items(keys, key = { "key-$it" }) { key ->
                                    DeckKey(key, enabled = ready) {
                                        val sent = if (modifiers.isEmpty()) input?.sendSpecialKey(deviceId, key)
                                            else input?.sendKeyCombo(deviceId, key, modifiers)
                                        send(sent)
                                        if (sent == true) modifiers = emptyList()
                                    }
                                }
                            } else {
                                val shortcuts = if (query.isNotBlank()) {
                                    (KeyboardShortcuts.all + custom.map { it.shortcut() }).filter {
                                        it.label.contains(query.trim(), true) || it.chord.contains(query.trim(), true)
                                    }
                                } else when (page) {
                                    KeyboardPage.Favorites -> favorites
                                    KeyboardPage.Custom -> custom.map { it.shortcut() }
                                    else -> KeyboardShortcuts.all.filter { it.page == page }
                                }
                                if (page == KeyboardPage.Custom && query.isBlank()) item(key = "add-key") {
                                    DeckKey("+ New key", enabled = device != null, modifier = Modifier.heightIn(min = 102.dp)) {
                                        editor = Hotkey.new()
                                    }
                                }
                                if (shortcuts.isEmpty() && query.isNotBlank()) item(span = { GridItemSpan(maxLineSpan) }) { Text("No matching shortcuts", color = Color.White) }
                                else if (shortcuts.isEmpty()) item(span = { GridItemSpan(maxLineSpan) }) {
                                    Text(if (page == KeyboardPage.Custom) "Create a button for a shortcut you use on this PC."
                                        else "Use the pencil to pin keys or + to create a hotkey.",
                                        color = Color.White, modifier = Modifier.padding(8.dp))
                                }
                                items(shortcuts, key = { it.id }) { shortcut ->
                                    DeckKey(shortcut.label, shortcut = shortcut, enabled = ready || editing,
                                        active = editing && shortcut in favorites, editing = editing) {
                                        if (editing && shortcut.page == KeyboardPage.Custom) editor = custom.first { it.id == shortcut.id }
                                        else if (editing) favorite(shortcut)
                                        else runShortcut(shortcut)
                                    }
                                }
                            }
                        }
                    }
                }
            }
            if (wide) {
                Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    pad(Modifier.weight(1f).fillMaxHeight())
                    tools(Modifier.weight(1f).fillMaxHeight())
                }
            } else {
                Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    if (!expanded) {
                        pad(Modifier.weight(1f).fillMaxWidth())
                        tools(Modifier.fillMaxWidth())
                    } else {
                        if (!compact && !editing) pad(Modifier.fillMaxWidth().height(162.dp))
                        tools(Modifier.weight(1f).fillMaxWidth())
                    }
                }
            }
        }
    }
}

@Composable
private fun DeckKey(
    label: String, modifier: Modifier = Modifier, shortcut: KeyboardShortcut? = null,
    enabled: Boolean, active: Boolean = false, editing: Boolean = false, onClick: () -> Unit
) {
    val view = LocalView.current
    val source = remember { MutableInteractionSource() }
    val pressed by source.collectIsPressedAsState()
    val scale by animateFloatAsState(if (pressed) .95f else 1f, label = "Key travel")
    val tint = when (shortcut?.page) {
        KeyboardPage.Edit -> Color(0xFF65E4BD)
        KeyboardPage.Browser -> Color(0xFF85C5FF)
        KeyboardPage.Windows -> Color(0xFFF4ACDB)
        else -> Color(0xFFFFD275)
    }
    val lit = active || pressed
    val shape = RoundedCornerShape(13.dp)
    val top = if (lit) tint.copy(alpha = .32f) else Color(0xFF263246)
    val edge = if (lit) tint else Color(0xFF3B495F)
    Box(modifier.graphicsLayer { scaleX = scale; scaleY = scale; alpha = if (enabled) 1f else .48f }
        .background(Color(0xFF03070D), shape).padding(top = if (pressed) 3.dp else 0.dp, bottom = if (pressed) 1.dp else 4.dp)) {
        Surface(onClick = {
            view.performHapticFeedback(android.view.HapticFeedbackConstants.KEYBOARD_TAP)
            onClick()
        }, enabled = enabled, interactionSource = source,
            modifier = Modifier.fillMaxWidth().semantics {
                role = Role.Button
                if (editing) stateDescription = if (active) "Pinned" else "Not pinned"
            }, shape = shape, color = Color(0xFF182231)) {
            Column(
                Modifier.fillMaxWidth().heightIn(min = if (shortcut == null) 54.dp else 98.dp)
                    .background(Brush.verticalGradient(listOf(top, Color(0xFF141E2D))))
                    .border(1.dp, edge, shape).padding(horizontal = 3.dp, vertical = 8.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(4.dp, Alignment.CenterVertically)
            ) {
                if (shortcut != null) {
                    Icon(if (editing && active) Icons.Filled.Star else keyIcon(shortcut.chord), null,
                        tint = if (editing && active) Color(0xFFFFD275) else tint, modifier = Modifier.size(25.dp))
                }
                Text(label, style = MaterialTheme.typography.labelLarge, fontWeight = FontWeight.SemiBold,
                    color = Color.White, textAlign = TextAlign.Center)
                if (shortcut != null) Text(if (shortcut.id in listOf("Win+Left", "Win+Right")) "Place window" else shortcut.chord, style = MaterialTheme.typography.labelSmall,
                    color = tint, textAlign = TextAlign.Center)
            }
        }
    }
}

private fun keyIcon(chord: String): ImageVector = when (chord) {
    "Ctrl+C" -> Icons.Filled.ContentCopy
    "Ctrl+V" -> Icons.Filled.ContentPaste
    "Ctrl+X" -> Icons.Filled.ContentCut
    "Ctrl+Z" -> Icons.AutoMirrored.Filled.Undo
    "Ctrl+Y" -> Icons.AutoMirrored.Filled.Redo
    "Ctrl+A" -> Icons.Filled.SelectAll
    "Ctrl+Shift+V" -> Icons.Filled.ContentPasteGo
    "Ctrl+S" -> Icons.Filled.Save
    "Ctrl+F", "Win+S" -> Icons.Filled.Search
    "Ctrl+P" -> Icons.Filled.Print
    "Ctrl+O" -> Icons.Filled.FolderOpen
    "Ctrl+N" -> Icons.AutoMirrored.Filled.NoteAdd
    "Ctrl+B" -> Icons.Filled.FormatBold
    "Ctrl+I" -> Icons.Filled.FormatItalic
    "Ctrl+U" -> Icons.Filled.FormatUnderlined
    "Ctrl+Home" -> Icons.Filled.VerticalAlignTop
    "Ctrl+End" -> Icons.Filled.VerticalAlignBottom
    "Shift+End" -> Icons.Filled.KeyboardDoubleArrowRight
    "Ctrl+T" -> Icons.Filled.AddBox
    "Ctrl+Shift+T" -> Icons.Filled.Restore
    "Ctrl+W" -> Icons.Filled.Close
    "Ctrl+Tab" -> Icons.Filled.ChevronRight
    "Ctrl+Shift+Tab" -> Icons.Filled.ChevronLeft
    "Ctrl+L" -> Icons.Filled.Link
    "Alt+Left" -> Icons.AutoMirrored.Filled.ArrowBack
    "Alt+Right" -> Icons.AutoMirrored.Filled.ArrowForward
    "Ctrl+R" -> Icons.Filled.Refresh
    "Ctrl+H" -> Icons.Filled.History
    "Ctrl+J" -> Icons.Filled.Download
    "Ctrl+D" -> Icons.Filled.Bookmark
    "Ctrl+1" -> Icons.Filled.FirstPage
    "Ctrl+9" -> Icons.AutoMirrored.Filled.LastPage
    "Ctrl+0" -> Icons.Filled.ZoomOutMap
    "Alt+Tab" -> Icons.Filled.SwapHoriz
    "Win+D" -> Icons.Filled.DesktopWindows
    "Win+E" -> Icons.Filled.Folder
    "Win+Tab" -> Icons.Filled.ViewCarousel
    "Win+V" -> Icons.AutoMirrored.Filled.Assignment
    "Win+Shift+S" -> Icons.Filled.CropFree
    "Win+I" -> Icons.Filled.Settings
    "Ctrl+Shift+Esc" -> Icons.Filled.MonitorHeart
    "Win+Left" -> Icons.AutoMirrored.Filled.KeyboardArrowLeft
    "Win+Up" -> Icons.Filled.OpenInFull
    "Win+Right" -> Icons.AutoMirrored.Filled.KeyboardArrowRight
    "Win+Ctrl+Left" -> Icons.Filled.ArrowCircleLeft
    "Win+Ctrl+D" -> Icons.Filled.AddToQueue
    "Win+Ctrl+Right" -> Icons.Filled.ArrowCircleRight
    else -> Icons.Filled.Keyboard
}
