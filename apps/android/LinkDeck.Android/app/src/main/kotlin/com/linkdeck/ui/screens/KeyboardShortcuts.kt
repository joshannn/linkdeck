package com.linkdeck.ui.screens

internal enum class KeyboardPage(val title: String) {
    Favorites("Favorites"), Custom("My keys"), Edit("Editing"), Browser("Browser"), Windows("Windows"), Keys("Keys")
}

internal data class KeyboardShortcut(val page: KeyboardPage, val label: String, val chord: String, val id: String = chord) {
    val key = chord.substringAfterLast('+').uppercase()
    val modifiers = chord.split('+').dropLast(1).map { it.lowercase() }
}

internal object KeyboardShortcuts {
    private fun group(page: KeyboardPage, vararg entries: Pair<String, String>) =
        entries.map { (label, chord) -> KeyboardShortcut(page, label, chord) }

    val all = group(KeyboardPage.Edit,
        "Copy" to "Ctrl+C", "Paste" to "Ctrl+V", "Cut" to "Ctrl+X",
        "Undo" to "Ctrl+Z", "Redo" to "Ctrl+Y", "Select all" to "Ctrl+A",
        "Plain paste" to "Ctrl+Shift+V", "Save" to "Ctrl+S", "Find" to "Ctrl+F",
        "Print" to "Ctrl+P", "Open" to "Ctrl+O", "New" to "Ctrl+N",
        "Bold" to "Ctrl+B", "Italic" to "Ctrl+I", "Underline" to "Ctrl+U",
        "Start" to "Ctrl+Home", "End" to "Ctrl+End", "To line end" to "Shift+End"
    ) + group(KeyboardPage.Browser,
        "New tab" to "Ctrl+T", "Reopen tab" to "Ctrl+Shift+T", "Close tab" to "Ctrl+W",
        "Next tab" to "Ctrl+Tab", "Prev tab" to "Ctrl+Shift+Tab", "Address" to "Ctrl+L",
        "Back" to "Alt+Left", "Forward" to "Alt+Right", "Reload" to "Ctrl+R",
        "History" to "Ctrl+H", "Downloads" to "Ctrl+J", "Bookmark" to "Ctrl+D",
        "First tab" to "Ctrl+1", "Last tab" to "Ctrl+9", "Reset zoom" to "Ctrl+0"
    ) + group(KeyboardPage.Windows,
        "Switch app" to "Alt+Tab", "Desktop" to "Win+D", "Files" to "Win+E",
        "Task view" to "Win+Tab", "Clipboard" to "Win+V", "Snip" to "Win+Shift+S",
        "Search" to "Win+S", "Settings" to "Win+I", "Task manager" to "Ctrl+Shift+Esc",
        "Left half" to "Win+Left", "Maximize" to "Win+Up", "Right half" to "Win+Right",
        "Desk left" to "Win+Ctrl+Left", "New desk" to "Win+Ctrl+D", "Desk right" to "Win+Ctrl+Right"
    )

    private val defaults = "Ctrl+C|Ctrl+V|Ctrl+Z|Ctrl+A|Win+Left|Win+Right|Alt+Tab|Ctrl+F|Ctrl+S|Win+E|Ctrl+Shift+T|Win+Shift+S"

    fun favorites(saved: String?, custom: List<Hotkey> = emptyList()): List<KeyboardShortcut> {
        val byId = (all + custom.map { it.shortcut() }).associateBy { it.id }
        return (saved ?: defaults).split('|').distinct().mapNotNull(byId::get)
    }
}
