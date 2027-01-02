package com.linkdeck.ui.screens

import kotlinx.serialization.Serializable
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import java.util.UUID

@Serializable
internal data class Hotkey(
    val id: String,
    val label: String,
    val modifiers: List<String>,
    val key: String
) {
    fun shortcut() = KeyboardShortcut(KeyboardPage.Custom, label, (modifiers + key).joinToString("+"), id)

    fun valid() = id.matches(Regex("custom-[a-f0-9-]{36}")) &&
        label.isNotBlank() && label.length <= 24 && label.none { it.isISOControl() } &&
        key in keys && (modifiers.isNotEmpty() || key in special) &&
        modifiers.distinct() == modifiers && modifiers.all { it in choices } &&
        !(key == "Del" && "Ctrl" in modifiers && "Alt" in modifiers)

    companion object {
        val choices = listOf("Ctrl", "Alt", "Shift", "Win")
        val special = (1..12).map { "F$it" } + listOf("Esc", "Tab", "Enter", "Space", "Backspace", "Del",
            "Home", "End", "PgUp", "PgDn", "Left", "Up", "Down", "Right")
        val letters = ('A'..'Z').map { it.toString() } + ('0'..'9').map { it.toString() }
        val keys = letters + special

        fun new() = Hotkey("custom-${UUID.randomUUID()}", "", emptyList(), "")

        fun restore(value: String?): List<Hotkey> = runCatching {
            Json.decodeFromString<List<Hotkey>>(value ?: "[]").filter { it.valid() }.distinctBy { it.id }
        }.getOrDefault(emptyList())

        fun save(keys: List<Hotkey>) = Json.encodeToString(keys)
    }
}
