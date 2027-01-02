package com.linkdeck.service

import android.accessibilityservice.AccessibilityService
import android.accessibilityservice.GestureDescription
import android.content.Context
import android.graphics.Path
import android.os.Handler
import android.os.Looper
import android.util.DisplayMetrics
import android.view.WindowManager
import android.view.accessibility.AccessibilityEvent
import com.linkdeck.util.Logger

/** Optional Android accessibility bridge used only for an explicitly enabled LinkDeck screen-share session. */
class RemoteInputAccessibilityService : AccessibilityService() {
    override fun onServiceConnected() {
        super.onServiceConnected()
        instance = this
        Logger.i("RemoteInput", "Screen-share touch control is enabled")
    }

    override fun onAccessibilityEvent(event: AccessibilityEvent?) = Unit
    override fun onInterrupt() { pointer?.finish() }

    private val main = Handler(Looper.getMainLooper())
    private var pointer: Contact? = null

    @Suppress("DEPRECATION")
    private fun displayMetrics(): DisplayMetrics {
        val manager = getSystemService(Context.WINDOW_SERVICE) as WindowManager
        return DisplayMetrics().apply {
            if (android.os.Build.VERSION.SDK_INT >= 30) {
                val bounds = manager.maximumWindowMetrics.bounds
                widthPixels = bounds.width()
                heightPixels = bounds.height()
            } else manager.defaultDisplay.getRealMetrics(this)
        }
    }

    // Android requires each continuation to start at the previous stroke's exact end.
    private inner class Contact(val id: String, val width: Int, val height: Int, val allowed: () -> Boolean) {
        val steps = TouchSequence()
        private var stroke: GestureDescription.StrokeDescription? = null
        private var x = 0f
        private var y = 0f
        private var busy = false
        val timeout = Runnable { finish() }

        fun finish() {
            main.removeCallbacks(timeout)
            steps.release()
            pump()
        }

        fun pump() {
            if (busy || pointer !== this) return
            val metrics = displayMetrics()
            if (!allowed() || width != metrics.widthPixels || height != metrics.heightPixels) steps.release()
            val step = steps.take()
            if (step == null) {
                if (stroke == null) drop()
                return
            }
            val nx = step.x * (width - 1)
            val ny = step.y * (height - 1)
            val path = Path()
            val previous = stroke
            if (previous == null) path.moveTo(nx, ny)
            else {
                path.moveTo(x, y)
                if (nx != x || ny != y) path.lineTo(nx, ny)
            }
            val more = step.phase != "up"
            try {
                val next = previous?.continueStroke(path, 0, 22, more)
                    ?: GestureDescription.StrokeDescription(path, 0, 22, more)
                x = nx
                y = ny
                stroke = if (more) next else null
                busy = true
                val gesture = GestureDescription.Builder().addStroke(next).build()
                if (!dispatchGesture(gesture, object : GestureResultCallback() {
                    override fun onCompleted(gestureDescription: GestureDescription) { busy = false; pump() }
                    override fun onCancelled(gestureDescription: GestureDescription) { drop() }
                }, main)) drop()
            } catch (_: IllegalArgumentException) { drop() }
        }

        fun drop() {
            main.removeCallbacks(timeout)
            if (pointer === this) pointer = null
        }
    }

    private fun contact(id: String, phase: String, x: Float, y: Float, width: Int, height: Int, allowed: () -> Boolean) {
        if (!allowed()) return
        if (pointer == null && phase == "down") {
            val metrics = displayMetrics()
            if ((width > height) != (metrics.widthPixels > metrics.heightPixels)) return
            pointer = Contact(id, metrics.widthPixels, metrics.heightPixels, allowed)
        }
        val current = pointer ?: return
        if (current.id != id || !current.steps.offer(phase, x, y)) return
        main.removeCallbacks(current.timeout)
        main.postDelayed(current.timeout, 1500)
        current.pump()
    }

    override fun onDestroy() {
        pointer?.finish()
        if (instance === this) instance = null
        super.onDestroy()
    }

    companion object {
        @Volatile private var instance: RemoteInputAccessibilityService? = null

        fun isEnabled(): Boolean = instance != null

        fun release(id: String) {
            val service = instance ?: return
            service.main.post { service.pointer?.takeIf { it.id == id }?.finish() }
        }

        fun remotePointer(id: String, phase: String, x: Float, y: Float, width: Int, height: Int, allowed: () -> Boolean) {
            val service = instance ?: return
            service.main.post { if (instance === service) service.contact(id, phase, x, y, width, height, allowed) }
        }

        fun dispatchRemoteGesture(points: List<Pair<Float, Float>>, sourceWidth: Int, sourceHeight: Int, durationMs: Long?, allowed: () -> Boolean): Boolean {
            val service = instance ?: return false
            if (points.isEmpty() || sourceWidth <= 0 || sourceHeight <= 0) return false
            Handler(Looper.getMainLooper()).post {
                if (instance !== service || !allowed()) return@post
                val metrics = service.displayMetrics()
                if ((sourceWidth > sourceHeight) != (metrics.widthPixels > metrics.heightPixels)) return@post
                val w = (metrics.widthPixels - 1).coerceAtLeast(1)
                val h = (metrics.heightPixels - 1).coerceAtLeast(1)
                val path = Path()
                path.moveTo(points.first().first * w, points.first().second * h)
                points.drop(1).take(79).forEach { (x, y) -> path.lineTo(x * w, y * h) }
                val duration = durationMs?.coerceIn(40, 3000) ?: (70L + points.size * 14L).coerceAtMost(900L)
                val gesture = GestureDescription.Builder()
                    .addStroke(GestureDescription.StrokeDescription(path, 0L, duration))
                    .build()
                service.dispatchGesture(gesture, null, null)
            }
            return true
        }
    }
}
