package com.linkdeck.ui.screens

import org.junit.Assert.*
import org.junit.Test

class KeyboardShortcutsTest {
    @Test fun customHotkeysRestoreAndKeepFavoriteIdentityAfterRename() {
        val first = Hotkey.new().copy(label = "Meeting", modifiers = listOf("Ctrl", "Shift"), key = "M")
        val second = Hotkey.new().copy(label = "Help", key = "F1")
        val restored = Hotkey.restore(Hotkey.save(listOf(first, second)))
        assertEquals(listOf(first, second), restored)
        assertEquals("Ctrl+Shift+M", restored.first().shortcut().chord)
        assertEquals(listOf("ctrl", "shift"), restored.first().shortcut().modifiers)
        val renamed = first.copy(label = "Toggle mute", key = "D")
        val pinned = "Ctrl+V|${first.id}"
        assertEquals(renamed.shortcut(), KeyboardShortcuts.favorites(pinned, listOf(renamed)).last())
        assertEquals(listOf("Paste"), KeyboardShortcuts.favorites(pinned, listOf(second)).map { it.label })
    }

    @Test fun rejectsInvalidKeysAndDamagedPreferences() {
        val basic = Hotkey.new().copy(label = "Shortcut", key = "A")
        assertFalse(basic.valid())
        assertFalse(basic.copy(key = "Del", modifiers = listOf("Ctrl", "Alt")).valid())
        assertFalse(basic.copy(key = "F13").valid())
        assertFalse(basic.copy(modifiers = listOf("Unknown")).valid())
        assertFalse(basic.copy(modifiers = listOf("Win"), label = "   ").valid())
        assertTrue(Hotkey.restore("not valid").isEmpty())
        assertTrue(Hotkey.restore(Hotkey.save(listOf(basic))).isEmpty())
    }

    @Test fun everyPresetHasAnUnambiguousHostBinding() {
        val shortcuts = KeyboardShortcuts.all
        assertEquals(48, shortcuts.size)
        assertEquals(shortcuts.size, shortcuts.map { it.chord }.distinct().size)
        val namedKeys = setOf("TAB", "ESC", "LEFT", "RIGHT", "UP", "HOME", "END")
        shortcuts.forEach {
            assertTrue(it.key in namedKeys || it.key.matches(Regex("[A-Z0-9]")))
            assertTrue(it.modifiers.isNotEmpty())
            assertTrue(it.modifiers.all { m -> m in setOf("ctrl", "alt", "shift", "win") })
            assertEquals(it.modifiers.distinct(), it.modifiers)
        }
    }

    @Test fun multiModifierActionsPreserveOrder() {
        val reopen = KeyboardShortcuts.all.single { it.label == "Reopen tab" }
        assertEquals("T", reopen.key)
        assertEquals(listOf("ctrl", "shift"), reopen.modifiers)
        val desktop = KeyboardShortcuts.all.single { it.label == "Desk left" }
        assertEquals("LEFT", desktop.key)
        assertEquals(listOf("win", "ctrl"), desktop.modifiers)
    }

    @Test fun favoritesKeepOrderAndIgnoreRetiredOrDuplicatedChords() {
        assertEquals(12, KeyboardShortcuts.favorites(null).size)
        assertTrue(KeyboardShortcuts.favorites("").isEmpty())
        val saved = KeyboardShortcuts.favorites("Win+E|retired|Ctrl+V|Win+E")
        assertEquals(listOf("Files", "Paste"), saved.map { it.label })
        assertEquals(saved, KeyboardShortcuts.favorites(saved.joinToString("|") { it.chord }))
    }
}
