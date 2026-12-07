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
    override fun onInterrupt() = Unit

    override fun onDestroy() {
        if (instance === this) instance = null
        super.onDestroy()
    }

    companion object {
        @Volatile private var instance: RemoteInputAccessibilityService? = null

        fun isEnabled(): Boolean = instance != null

        fun dispatchRemoteGesture(points: List<Pair<Float, Float>>, sourceWidth: Int, sourceHeight: Int): Boolean {
            val service = instance ?: return false
            if (points.isEmpty() || sourceWidth <= 0 || sourceHeight <= 0) return false
            Handler(Looper.getMainLooper()).post {
                val metrics = DisplayMetrics()
                @Suppress("DEPRECATION")
                val windowManager = service.getSystemService(Context.WINDOW_SERVICE) as WindowManager
                windowManager.defaultDisplay.getRealMetrics(metrics)
                val scaleX = metrics.widthPixels.toFloat() / sourceWidth
                val scaleY = metrics.heightPixels.toFloat() / sourceHeight
                val path = Path()
                val first = points.first()
                path.moveTo(first.first.coerceIn(0f, 1f) * sourceWidth * scaleX, first.second.coerceIn(0f, 1f) * sourceHeight * scaleY)
                points.drop(1).take(80).forEach { (x, y) ->
                    path.lineTo(x.coerceIn(0f, 1f) * sourceWidth * scaleX, y.coerceIn(0f, 1f) * sourceHeight * scaleY)
                }
                val duration = (70L + points.size * 14L).coerceIn(70L, 900L)
                val gesture = GestureDescription.Builder()
                    .addStroke(GestureDescription.StrokeDescription(path, 0L, duration))
                    .build()
                service.dispatchGesture(gesture, null, null)
            }
            return true
        }
    }
}
