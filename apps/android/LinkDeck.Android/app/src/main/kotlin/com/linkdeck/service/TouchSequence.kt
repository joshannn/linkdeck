package com.linkdeck.service

/** Keep transitions in order. Only an unsent move may replace another move. */
internal class TouchSequence {
    data class Step(val phase: String, val x: Float, val y: Float)
    private val queue = ArrayDeque<Step>()
    private var held = false
    private var last: Step? = null

    fun offer(phase: String, x: Float, y: Float): Boolean {
        if (phase == "cancel") { release(); return true }
        if (x !in 0f..1f || y !in 0f..1f || phase !in setOf("down", "move", "up")) return false
        if ((phase == "down") == held) return false
        if (queue.size >= 16) { release(); return false }
        if (phase == "move" && queue.lastOrNull()?.phase == "move") queue.removeLast()
        queue.addLast(Step(phase, x, y))
        held = phase != "up"
        return true
    }

    fun take(): Step? = queue.removeFirstOrNull()?.also { last = it }

    fun release() {
        held = false
        queue.clear()
        last?.takeIf { it.phase != "up" }?.let { queue.addLast(it.copy(phase = "up")) }
    }
}
