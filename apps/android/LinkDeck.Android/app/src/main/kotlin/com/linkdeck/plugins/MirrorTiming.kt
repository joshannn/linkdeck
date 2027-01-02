package com.linkdeck.plugins

import java.io.DataInputStream
import kotlin.math.roundToInt

// Reduce the next frame's cost instead of re-encoding a slow frame or queuing work.
internal class MirrorPacing {
    var quality = 58
        private set
    private var pressure = 0
    private var stable = 0

    fun afterFrame(workMs: Long, bytes: Int): Long {
        if (workMs >= 20 || bytes > 140 * 1024 || bytes <= 0) {
            stable = 0
            if (++pressure >= 3) {
                quality = maxOf(40, quality - 6)
                pressure = 0
            }
        } else {
            pressure = maxOf(0, pressure - 1)
            if (workMs <= 15 && bytes <= 100 * 1024) {
                if (++stable >= 45) {
                    quality = minOf(58, quality + 3)
                    stable = 0
                }
            } else stable = 0
        }
        // Wait before acquiring the newest image so a last quick update is never discarded.
        return (16L - workMs).coerceIn(0L, 16L)
    }
}

internal object MirrorGeometry {
    data class Bounds(val left: Int, val top: Int, val width: Int, val height: Int)

    fun fit(width: Int, height: Int, imageWidth: Int, imageHeight: Int): Bounds? {
        if (minOf(width, height, imageWidth, imageHeight) <= 0) return null
        val scale = minOf(width.toFloat() / imageWidth, height.toFloat() / imageHeight)
        val w = (imageWidth * scale).roundToInt().coerceAtLeast(1)
        val h = (imageHeight * scale).roundToInt().coerceAtLeast(1)
        return Bounds((width - w + 1) / 2, (height - h + 1) / 2, w, h)
    }

    fun normalize(x: Float, y: Float, width: Int, height: Int, imageWidth: Int, imageHeight: Int,
                  dragging: Boolean): Pair<Float, Float>? {
        if (!x.isFinite() || !y.isFinite()) return null
        val (left, top, w, h) = fit(width, height, imageWidth, imageHeight) ?: return null
        val dx = x - left
        val dy = y - top
        if (!dragging && (dx < 0 || dy < 0 || dx >= w || dy >= h)) return null
        fun axis(offset: Float, length: Int) = when {
            length == 1 -> .5f
            offset >= length - 1 -> 1f
            else -> (offset / length).coerceAtLeast(0f)
        }
        return axis(dx, w) to axis(dy, h)
    }

    fun <T> sample(points: List<T>): List<T> = if (points.size <= 80) points else
        List(80) { points[it * points.lastIndex / 79] }
}

// Use differences between monotonic clocks. A fixed offset never influences playback.
internal class MirrorTiming {
    private var baseline: Long? = null
    private var previous: Long? = null

    fun fresh(sentUs: Long, receivedUs: Long): Boolean {
        require(sentUs >= 0 && sentUs <= Long.MAX_VALUE / 2)
        val last = previous
        if (last != null && sentUs < last) return false
        previous = sentUs
        val gap = receivedUs - sentUs
        // Slowly track clock drift but never learn a large network queue as normal.
        val low = baseline
        baseline = if (low == null || last == null || sentUs - last > 1_000_000) gap
            else minOf(gap, low + (sentUs - last) / 2000)
        return gap - baseline!! <= 65_000
    }

    companion object {
        fun readRate(input: DataInputStream): Int {
            require(input.readInt() == 0x4c443031)
            return input.readInt().also { require(it in 8000..192000) }
        }

        fun blockSize(bytes: Int): Int = bytes.also { require(it in 4..38400 && it % 4 == 0) }
    }
}
