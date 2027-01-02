package com.linkdeck.plugins

/** A temporary change to the alarm stream only. Called under the ring session lock. */
internal class FindPhoneVolume(
    private val current: () -> Int,
    private val maximum: () -> Int,
    private val set: (Int) -> Unit
) {
    private var original: Int? = null
    private var applied = 0

    fun raise() {
        if (original != null) return
        val before = current()
        val max = maximum()
        if (before >= max) return
        set(max)
        original = before
        applied = max
    }

    fun restore() {
        val before = original ?: return
        original = null
        // Leave a level the user selected during the ring alone.
        if (current() == applied) set(before)
    }
}
