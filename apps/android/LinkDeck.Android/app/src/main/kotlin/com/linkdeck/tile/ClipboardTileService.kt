package com.linkdeck.tile

import android.app.PendingIntent
import android.content.Intent
import android.os.Build
import android.service.quicksettings.Tile
import android.service.quicksettings.TileService
import android.widget.Toast
import androidx.annotation.RequiresApi
import com.linkdeck.MainActivity
import com.linkdeck.service.LinkDeckService
import com.linkdeck.util.Logger

/**
 * Starts the foreground activity from a user-invoked tile action so Android allows
 * LinkDeck to read the clipboard before sending it to the paired PC.
 */
@RequiresApi(Build.VERSION_CODES.N)
class ClipboardTileService : TileService() {

    override fun onStartListening() {
        super.onStartListening()
        val tile = qsTile ?: return
        val service = LinkDeckService.instance
        val isConnected = service?.connectionManager?.activeConnections?.value?.isNotEmpty() == true

        tile.state = if (isConnected) Tile.STATE_ACTIVE else Tile.STATE_INACTIVE
        tile.label = "Send to PC"
        tile.updateTile()
    }

    override fun onClick() {
        super.onClick()
        val intent = Intent(this, MainActivity::class.java).apply {
            action = LinkDeckService.ACTION_SEND_CLIPBOARD
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)
        }
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
                val pendingIntent = PendingIntent.getActivity(
                    this,
                    1,
                    intent,
                    PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
                )
                startActivityAndCollapse(pendingIntent)
            } else {
                @Suppress("DEPRECATION")
                startActivityAndCollapse(intent)
            }
            Toast.makeText(this, "Opening LinkDeck to send clipboard", Toast.LENGTH_SHORT).show()
            Logger.i("ClipboardTile", "Opened LinkDeck for a foreground clipboard send")
        } catch (e: Exception) {
            Toast.makeText(this, "Could not open LinkDeck", Toast.LENGTH_SHORT).show()
            Logger.w("ClipboardTile", "Could not launch LinkDeck for clipboard send: ${e.message}")
        }
    }
}
