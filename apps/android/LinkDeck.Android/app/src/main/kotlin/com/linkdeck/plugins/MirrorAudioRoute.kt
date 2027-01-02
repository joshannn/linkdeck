package com.linkdeck.plugins

import android.media.AudioManager

enum class PlaybackTarget(val label: String) {
    BOTH("Both"), PHONE("Phone only"), PC("PC only")
}

data class MirrorAudioRoute(
    val target: PlaybackTarget = PlaybackTarget.BOTH,
    val delayMs: Int = 0,
    val pending: Boolean = false,
    val warning: String? = null
) {
    val appliedDelay get() = if (target == PlaybackTarget.BOTH) delayMs.coerceIn(0, 500) else 0
}

// Own only a mute applied by this share. Never raise a previously muted stream.
internal class ShareMute(private val muted: () -> Boolean, private val setMute: (Boolean) -> Unit) {
    private var owned = false

    @Synchronized fun apply(quiet: Boolean): Boolean = runCatching {
        if (quiet) {
            if (!muted()) {
                setMute(true)
                owned = true
            }
            muted()
        } else {
            if (owned && muted()) setMute(false)
            if (owned && muted()) return@runCatching false
            owned = false
            true
        }
    }.getOrDefault(false)

    companion object {
        fun media(manager: AudioManager) = ShareMute(
            { manager.isStreamMute(AudioManager.STREAM_MUSIC) },
            { mute -> manager.adjustStreamVolume(AudioManager.STREAM_MUSIC,
                if (mute) AudioManager.ADJUST_MUTE else AudioManager.ADJUST_UNMUTE, 0) }
        )
    }
}
