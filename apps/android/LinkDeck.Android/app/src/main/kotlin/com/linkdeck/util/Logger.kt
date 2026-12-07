package com.linkdeck.util

import android.util.Log
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.concurrent.ConcurrentLinkedQueue

/**
 * Log entry stored in the in-memory ring buffer for the in-app log viewer.
 */
data class LogEntry(
    val timestamp: Long,
    val level: Level,
    val tag: String,
    val message: String,
    val throwable: Throwable? = null
) {
    enum class Level {
        DEBUG, INFO, WARN, ERROR
    }

    private val timeFormat = SimpleDateFormat("HH:mm:ss.SSS", Locale.US)

    override fun toString(): String {
        val time = timeFormat.format(Date(timestamp))
        val err = throwable?.let { "\n" + Log.getStackTraceString(it) } ?: ""
        return "[$time] [${level.name}] [$tag] $message$err"
    }
}

/**
 * Thread-safe logging facility for LinkDeck.
 * Routes messages to standard android.util.Log and stores up to [MAX_ENTRIES]
 * in a thread-safe ring buffer for display in the app UI.
 */
object Logger {
    private const val MAX_ENTRIES = 1000
    private val buffer = ConcurrentLinkedQueue<LogEntry>()
    private val listeners = ConcurrentLinkedQueue<(LogEntry) -> Unit>()

    fun d(tag: String, message: String, throwable: Throwable? = null) {
        try { Log.d(tag, message, throwable) } catch (_: Throwable) {}
        append(LogEntry.Level.DEBUG, tag, message, throwable)
    }

    fun i(tag: String, message: String, throwable: Throwable? = null) {
        try { Log.i(tag, message, throwable) } catch (_: Throwable) {}
        append(LogEntry.Level.INFO, tag, message, throwable)
    }

    fun w(tag: String, message: String, throwable: Throwable? = null) {
        try { Log.w(tag, message, throwable) } catch (_: Throwable) {}
        append(LogEntry.Level.WARN, tag, message, throwable)
    }

    fun e(tag: String, message: String, throwable: Throwable? = null) {
        try { Log.e(tag, message, throwable) } catch (_: Throwable) {}
        append(LogEntry.Level.ERROR, tag, message, throwable)
    }

    private fun append(level: LogEntry.Level, tag: String, message: String, throwable: Throwable?) {
        val entry = LogEntry(
            timestamp = System.currentTimeMillis(),
            level = level,
            tag = tag,
            message = message,
            throwable = throwable
        )
        buffer.offer(entry)
        while (buffer.size > MAX_ENTRIES) {
            buffer.poll()
        }
        listeners.forEach { listener ->
            try {
                listener(entry)
            } catch (ignored: Exception) {
            }
        }
    }

    fun getEntries(): List<LogEntry> = buffer.toList()

    fun addListener(listener: (LogEntry) -> Unit) {
        listeners.add(listener)
    }

    fun removeListener(listener: (LogEntry) -> Unit) {
        listeners.remove(listener)
    }

    fun clear() {
        buffer.clear()
    }
}
