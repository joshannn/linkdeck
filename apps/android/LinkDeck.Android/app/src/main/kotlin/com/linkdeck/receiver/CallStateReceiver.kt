package com.linkdeck.receiver

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.telephony.TelephonyManager
import com.linkdeck.plugins.PhonePlugin
import com.linkdeck.service.LinkDeckService
import com.linkdeck.util.Logger

/**
 * Listens for incoming phone calls and forwards caller metadata to the paired PC.
 */
class CallStateReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action != TelephonyManager.ACTION_PHONE_STATE_CHANGED) return

        val stateStr = intent.getStringExtra(TelephonyManager.EXTRA_STATE) ?: return
        @Suppress("DEPRECATION")
        val number = intent.getStringExtra(TelephonyManager.EXTRA_INCOMING_NUMBER) ?: "Unknown"

        val service = LinkDeckService.instance ?: return
        val phonePlugin = service.pluginManager.getPlugin("phone") as? PhonePlugin ?: return

        when (stateStr) {
            TelephonyManager.EXTRA_STATE_RINGING -> {
                Logger.i("CallStateReceiver", "Incoming call ringing from $number")
                phonePlugin.reportCallEvent("ringing", number, number)
            }
            TelephonyManager.EXTRA_STATE_OFFHOOK -> {
                phonePlugin.reportCallEvent("answered", number, number)
            }
            TelephonyManager.EXTRA_STATE_IDLE -> {
                phonePlugin.reportCallEvent("ended", number, number)
            }
        }
    }
}
