package com.linkdeck.service

import android.app.admin.DeviceAdminReceiver
import android.content.Context
import android.content.Intent
import com.linkdeck.util.Logger

/**
 * DeviceAdminReceiver providing optional lock phone capability when explicitly granted by user.
 */
class LinkDeckDeviceAdminReceiver : DeviceAdminReceiver() {
    override fun onEnabled(context: Context, intent: Intent) {
        super.onEnabled(context, intent)
        Logger.i("DeviceAdmin", "LinkDeck device admin enabled")
    }

    override fun onDisabled(context: Context, intent: Intent) {
        super.onDisabled(context, intent)
        Logger.i("DeviceAdmin", "LinkDeck device admin disabled")
    }
}
