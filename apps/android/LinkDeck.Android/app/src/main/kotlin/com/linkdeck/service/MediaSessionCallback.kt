package com.linkdeck.service

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.os.Build
import android.support.v4.media.MediaMetadataCompat
import android.support.v4.media.session.MediaSessionCompat
import android.support.v4.media.session.PlaybackStateCompat
import androidx.core.app.NotificationCompat
import com.linkdeck.MainActivity
import com.linkdeck.R
import com.linkdeck.plugins.MediaPlugin
import com.linkdeck.plugins.PcMediaState
import com.linkdeck.util.Logger

/**
 * Bridges PC media playback into a native Android MediaSessionCompat with a rich media notification,
 * enabling lockscreen controls, notification shade transport buttons, and Bluetooth car stereo integration.
 */
class LinkDeckMediaSessionManager(
    private val context: Context,
    private val mediaPlugin: MediaPlugin,
    private val getActiveDeviceId: () -> String?
) {
    companion object {
        const val CHANNEL_ID = "linkdeck_media_playback"
        const val NOTIFICATION_ID = 1002
    }

    private val mediaSession: MediaSessionCompat
    private val notificationManager = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager

    init {
        createNotificationChannel()

        mediaSession = MediaSessionCompat(context, "LinkDeckPcMedia").apply {
            setCallback(object : MediaSessionCompat.Callback() {
                override fun onPlay() {
                    getActiveDeviceId()?.let { mediaPlugin.play(it) }
                }

                override fun onPause() {
                    getActiveDeviceId()?.let { mediaPlugin.pause(it) }
                }

                override fun onSkipToNext() {
                    getActiveDeviceId()?.let { mediaPlugin.next(it) }
                }

                override fun onSkipToPrevious() {
                    getActiveDeviceId()?.let { mediaPlugin.previous(it) }
                }

                override fun onStop() {
                    getActiveDeviceId()?.let { mediaPlugin.stop(it) }
                }

                override fun onSeekTo(pos: Long) {
                    getActiveDeviceId()?.let { mediaPlugin.seek(it, pos) }
                }
            })
            isActive = true
        }
    }

    private fun createNotificationChannel() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val channel = NotificationChannel(
                CHANNEL_ID,
                "PC Media Playback",
                NotificationManager.IMPORTANCE_LOW
            ).apply {
                description = "Shows currently playing media on PC with lockscreen controls"
                setShowBadge(false)
            }
            notificationManager.createNotificationChannel(channel)
        }
    }

    fun updateMediaState(state: PcMediaState) {
        if (state.title.isEmpty()) {
            val playbackState = PlaybackStateCompat.Builder()
                .setState(PlaybackStateCompat.STATE_PAUSED, state.positionMs, 1.0f)
                .setActions(PlaybackStateCompat.ACTION_PLAY or PlaybackStateCompat.ACTION_PLAY_PAUSE)
                .build()
            mediaSession.setPlaybackState(playbackState)
            notificationManager.cancel(NOTIFICATION_ID)
            return
        }

        // Update MediaMetadata
        val metadataBuilder = MediaMetadataCompat.Builder()
            .putString(MediaMetadataCompat.METADATA_KEY_TITLE, state.title)
            .putString(MediaMetadataCompat.METADATA_KEY_ARTIST, state.artist)
            .putString(MediaMetadataCompat.METADATA_KEY_ALBUM, state.album)
            .putLong(MediaMetadataCompat.METADATA_KEY_DURATION, state.durationMs)

        if (state.albumArtBitmap != null) {
            metadataBuilder.putBitmap(MediaMetadataCompat.METADATA_KEY_ALBUM_ART, state.albumArtBitmap)
        }

        mediaSession.setMetadata(metadataBuilder.build())

        // Update PlaybackState
        val pbState = if (state.isPlaying) PlaybackStateCompat.STATE_PLAYING else PlaybackStateCompat.STATE_PAUSED
        val actions = PlaybackStateCompat.ACTION_PLAY_PAUSE or
                PlaybackStateCompat.ACTION_PLAY or
                PlaybackStateCompat.ACTION_PAUSE or
                PlaybackStateCompat.ACTION_SKIP_TO_NEXT or
                PlaybackStateCompat.ACTION_SKIP_TO_PREVIOUS or
                PlaybackStateCompat.ACTION_SEEK_TO

        val playbackState = PlaybackStateCompat.Builder()
            .setState(pbState, state.positionMs, 1.0f)
            .setActions(actions)
            .build()

        mediaSession.setPlaybackState(playbackState)

        showMediaNotification(state)
    }

    private fun showMediaNotification(state: PcMediaState) {
        val openAppIntent = Intent(context, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_SINGLE_TOP
        }
        val contentPendingIntent = PendingIntent.getActivity(
            context, 0, openAppIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) PendingIntent.FLAG_IMMUTABLE else 0)
        )

        val prevIntent = PendingIntent.getBroadcast(
            context, 1,
            Intent(context, com.linkdeck.receiver.MediaButtonReceiver::class.java).apply {
                action = Intent.ACTION_MEDIA_BUTTON
                putExtra(Intent.EXTRA_KEY_EVENT, android.view.KeyEvent(android.view.KeyEvent.ACTION_DOWN, android.view.KeyEvent.KEYCODE_MEDIA_PREVIOUS))
            },
            PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) PendingIntent.FLAG_IMMUTABLE else 0)
        )

        val playPauseIntent = PendingIntent.getBroadcast(
            context, 2,
            Intent(context, com.linkdeck.receiver.MediaButtonReceiver::class.java).apply {
                action = Intent.ACTION_MEDIA_BUTTON
                putExtra(Intent.EXTRA_KEY_EVENT, android.view.KeyEvent(android.view.KeyEvent.ACTION_DOWN, android.view.KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE))
            },
            PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) PendingIntent.FLAG_IMMUTABLE else 0)
        )

        val nextIntent = PendingIntent.getBroadcast(
            context, 3,
            Intent(context, com.linkdeck.receiver.MediaButtonReceiver::class.java).apply {
                action = Intent.ACTION_MEDIA_BUTTON
                putExtra(Intent.EXTRA_KEY_EVENT, android.view.KeyEvent(android.view.KeyEvent.ACTION_DOWN, android.view.KeyEvent.KEYCODE_MEDIA_NEXT))
            },
            PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) PendingIntent.FLAG_IMMUTABLE else 0)
        )

        val notification = NotificationCompat.Builder(context, CHANNEL_ID)
            .setSmallIcon(android.R.drawable.ic_media_play)
            .setContentTitle(state.title)
            .setContentText(state.artist.ifEmpty { state.appName })
            .setSubText("PC: ${state.appName}")
            .setContentIntent(contentPendingIntent)
            .setLargeIcon(state.albumArtBitmap)
            .setVisibility(NotificationCompat.VISIBILITY_PUBLIC)
            .addAction(android.R.drawable.ic_media_previous, "Previous", prevIntent)
            .addAction(if (state.isPlaying) android.R.drawable.ic_media_pause else android.R.drawable.ic_media_play, if (state.isPlaying) "Pause" else "Play", playPauseIntent)
            .addAction(android.R.drawable.ic_media_next, "Next", nextIntent)
            .setStyle(
                androidx.media.app.NotificationCompat.MediaStyle()
                    .setMediaSession(mediaSession.sessionToken)
                    .setShowActionsInCompactView(0, 1, 2)
            )
            .setOngoing(true)
            .build()

        notificationManager.notify(NOTIFICATION_ID, notification)
    }

    fun release() {
        mediaSession.isActive = false
        mediaSession.release()
        notificationManager.cancel(NOTIFICATION_ID)
    }
}
