package com.linkdeck.tile

import android.os.Build
import android.service.quicksettings.Tile
import android.service.quicksettings.TileService
import android.widget.Toast
import androidx.annotation.RequiresApi
import com.linkdeck.service.LinkDeckService
import com.linkdeck.util.Logger

/**
 * Quick Settings Tile allowing instant transmission of Android clipboard to PC,
 * bypassing Android 10+ background clipboard reading restrictions.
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
        val service = LinkDeckService.instance
        if (service == null) {
            Toast.makeText(this, "LinkDeck service not running", Toast.LENGTH_SHORT).show()
            return
        }

        val clipboardPlugin = service.pluginManager.getPlugin("clipboard") as? com.linkdeck.plugins.ClipboardPlugin
        if (clipboardPlugin != null) {
            clipboardPlugin.sendCurrentClipboard()
            Toast.makeText(this, "Clipboard sent to PC", Toast.LENGTH_SHORT).show()
            Logger.i("ClipboardTile", "Sent clipboard to PC via Quick Settings tile")
        } else {
            Toast.makeText(this, "Clipboard plugin unavailable", Toast.LENGTH_SHORT).show()
        }
    }
}
