package com.linkdeck.service

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.os.Build
import com.linkdeck.util.AppPreferences
import com.linkdeck.util.Logger
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch

/**
 * Automatically starts LinkDeckService when the device reboots or app is updated,
 * if the user has enabled "Start on boot" in settings.
 */
class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action == Intent.ACTION_BOOT_COMPLETED || intent.action == Intent.ACTION_MY_PACKAGE_REPLACED) {
            val prefs = AppPreferences(context)
            CoroutineScope(Dispatchers.IO).launch {
                val startOnBoot = prefs.startOnBootFlow.first()
                if (startOnBoot) {
                    Logger.i("BootReceiver", "Starting LinkDeckService from boot receiver")
                    val serviceIntent = Intent(context, LinkDeckService::class.java)
                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                        context.startForegroundService(serviceIntent)
                    } else {
                        context.startService(serviceIntent)
                    }
                }
            }
        }
    }
}
