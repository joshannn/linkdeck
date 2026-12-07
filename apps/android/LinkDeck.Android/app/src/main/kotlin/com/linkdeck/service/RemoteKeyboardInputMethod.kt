package com.linkdeck.service

import android.inputmethodservice.InputMethodService
import android.os.Handler
import android.os.Looper
import android.view.View
import android.view.KeyEvent
import android.widget.TextView
import com.linkdeck.util.Logger

/** Optional LinkDeck IME bridge for committing PC keyboard text into the focused Android app. */
class RemoteKeyboardInputMethod : InputMethodService() {
    override fun onCreate() {
        super.onCreate()
        instance = this
        Logger.i("RemoteKeyboard", "Remote keyboard input method is active")
    }

    override fun onCreateInputView(): View = TextView(this).apply {
        text = "LinkDeck remote keyboard is ready"
        contentDescription = text
        setPadding(24, 16, 24, 16)
    }

    override fun onDestroy() {
        if (instance === this) instance = null
        super.onDestroy()
    }

    companion object {
        @Volatile private var instance: RemoteKeyboardInputMethod? = null

        fun isActive(): Boolean = instance != null

        fun commitRemoteText(text: String): Boolean {
            val service = instance ?: return false
            Handler(Looper.getMainLooper()).post {
                service.currentInputConnection?.commitText(text, 1)
            }
            return true
        }

        fun sendRemoteKey(key: String): Boolean {
            val service = instance ?: return false
            val keyCode = when (key.lowercase()) {
                "enter" -> KeyEvent.KEYCODE_ENTER
                "tab" -> KeyEvent.KEYCODE_TAB
                "backspace" -> KeyEvent.KEYCODE_DEL
                "delete" -> KeyEvent.KEYCODE_FORWARD_DEL
                "escape" -> KeyEvent.KEYCODE_ESCAPE
                "space" -> KeyEvent.KEYCODE_SPACE
                "left" -> KeyEvent.KEYCODE_DPAD_LEFT
                "right" -> KeyEvent.KEYCODE_DPAD_RIGHT
                "up" -> KeyEvent.KEYCODE_DPAD_UP
                "down" -> KeyEvent.KEYCODE_DPAD_DOWN
                else -> return false
            }
            Handler(Looper.getMainLooper()).post {
                val input = service.currentInputConnection ?: return@post
                input.sendKeyEvent(KeyEvent(KeyEvent.ACTION_DOWN, keyCode))
                input.sendKeyEvent(KeyEvent(KeyEvent.ACTION_UP, keyCode))
            }
            return true
        }
    }
}
