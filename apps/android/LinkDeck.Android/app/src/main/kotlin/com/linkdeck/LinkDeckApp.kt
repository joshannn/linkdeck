package com.linkdeck

import android.app.Application
import android.content.Intent
import androidx.core.content.ContextCompat
import com.linkdeck.service.LinkDeckService
import com.linkdeck.util.Logger

class LinkDeckApp : Application() {
    override fun onCreate() {
        super.onCreate()
        Logger.i("LinkDeckApp", "Application initialized")
        val serviceIntent = Intent(this, LinkDeckService::class.java).apply {
            action = LinkDeckService.ACTION_START
        }
        try {
            ContextCompat.startForegroundService(this, serviceIntent)
        } catch (e: Exception) {
            Logger.w("LinkDeckApp", "Deferred service start until activity foreground: ${e.message}")
        }
    }
}
