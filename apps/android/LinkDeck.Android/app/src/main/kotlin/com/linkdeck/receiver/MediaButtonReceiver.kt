package com.linkdeck.receiver

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.view.KeyEvent
import com.linkdeck.service.LinkDeckService
import com.linkdeck.util.Logger

/**
 * BroadcastReceiver for hardware media button events (Bluetooth headsets, wired earbuds, car stereos).
 */
class MediaButtonReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (Intent.ACTION_MEDIA_BUTTON == intent.action) {
            val keyEvent = intent.getParcelableExtra<KeyEvent>(Intent.EXTRA_KEY_EVENT) ?: return
            if (keyEvent.action != KeyEvent.ACTION_DOWN) return

            val service = LinkDeckService.instance ?: return
            val mediaPlugin = service.pluginManager.getPlugin("media") as? com.linkdeck.plugins.MediaPlugin ?: return
            val activeDeviceId = service.activeTargetDeviceId ?: return

            when (keyEvent.keyCode) {
                KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE, KeyEvent.KEYCODE_HEADSETHOOK -> {
                    mediaPlugin.togglePlayPause(activeDeviceId)
                    Logger.d("MediaButtonReceiver", "Toggled play/pause via media key")
                }
                KeyEvent.KEYCODE_MEDIA_PLAY -> mediaPlugin.play(activeDeviceId)
                KeyEvent.KEYCODE_MEDIA_PAUSE -> mediaPlugin.pause(activeDeviceId)
                KeyEvent.KEYCODE_MEDIA_NEXT -> mediaPlugin.next(activeDeviceId)
                KeyEvent.KEYCODE_MEDIA_PREVIOUS -> mediaPlugin.previous(activeDeviceId)
                KeyEvent.KEYCODE_MEDIA_STOP -> mediaPlugin.stop(activeDeviceId)
            }
        }
    }
}
