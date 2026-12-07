package com.linkdeck.widget

import android.content.Context
import androidx.compose.runtime.Composable
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.datastore.preferences.core.Preferences
import androidx.datastore.preferences.core.booleanPreferencesKey
import androidx.datastore.preferences.core.stringPreferencesKey
import androidx.glance.GlanceId
import androidx.glance.GlanceModifier
import androidx.glance.GlanceTheme
import androidx.glance.action.ActionParameters
import androidx.glance.action.actionParametersOf
import androidx.glance.appwidget.GlanceAppWidget
import androidx.glance.appwidget.GlanceAppWidgetManager
import androidx.glance.appwidget.GlanceAppWidgetReceiver
import androidx.glance.appwidget.action.ActionCallback
import androidx.glance.appwidget.action.actionRunCallback
import androidx.glance.appwidget.provideContent
import androidx.glance.appwidget.state.updateAppWidgetState
import androidx.glance.background
import androidx.glance.currentState
import androidx.glance.layout.Alignment
import androidx.glance.layout.Column
import androidx.glance.layout.Row
import androidx.glance.layout.Spacer
import androidx.glance.layout.fillMaxSize
import androidx.glance.layout.fillMaxWidth
import androidx.glance.layout.height
import androidx.glance.layout.padding
import androidx.glance.layout.width
import androidx.glance.state.PreferencesGlanceStateDefinition
import androidx.glance.text.FontWeight
import androidx.glance.text.Text
import androidx.glance.text.TextStyle
import androidx.glance.Button
import com.linkdeck.plugins.MediaPlugin
import com.linkdeck.plugins.PcMediaState
import com.linkdeck.service.LinkDeckService

object MediaWidgetKeys {
    val TITLE = stringPreferencesKey("widget_media_title")
    val ARTIST = stringPreferencesKey("widget_media_artist")
    val IS_PLAYING = booleanPreferencesKey("widget_media_playing")
    val ACTION_PARAM = ActionParameters.Key<String>("media_action")
}

class MediaControlWidget : GlanceAppWidget() {
    override val stateDefinition = PreferencesGlanceStateDefinition

    override suspend fun provideGlance(context: Context, id: GlanceId) {
        provideContent {
            GlanceTheme {
                WidgetContent()
            }
        }
    }

    @Composable
    private fun WidgetContent() {
        val prefs = currentState<Preferences>()
        val title = prefs[MediaWidgetKeys.TITLE]?.takeIf { it.isNotEmpty() } ?: "LinkDeck Media"
        val artist = prefs[MediaWidgetKeys.ARTIST] ?: "No PC media playing"
        val isPlaying = prefs[MediaWidgetKeys.IS_PLAYING] ?: false

        Column(
            modifier = GlanceModifier
                .fillMaxSize()
                .background(GlanceTheme.colors.surface)
                .padding(12.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalAlignment = Alignment.CenterHorizontally
        ) {
            Text(
                text = title,
                style = TextStyle(fontWeight = FontWeight.Bold, fontSize = 15.sp, color = GlanceTheme.colors.onSurface),
                maxLines = 1
            )
            Text(
                text = artist,
                style = TextStyle(fontSize = 12.sp, color = GlanceTheme.colors.onSurfaceVariant),
                maxLines = 1
            )
            Spacer(GlanceModifier.height(8.dp))
            Row(
                modifier = GlanceModifier.fillMaxWidth(),
                horizontalAlignment = Alignment.CenterHorizontally
            ) {
                Button(
                    text = "⏮",
                    onClick = actionRunCallback<MediaWidgetActionCallback>(
                        actionParametersOf(MediaWidgetKeys.ACTION_PARAM to "previous")
                    )
                )
                Spacer(GlanceModifier.width(8.dp))
                Button(
                    text = if (isPlaying) "⏸" else "▶",
                    onClick = actionRunCallback<MediaWidgetActionCallback>(
                        actionParametersOf(MediaWidgetKeys.ACTION_PARAM to "toggle")
                    )
                )
                Spacer(GlanceModifier.width(8.dp))
                Button(
                    text = "⏭",
                    onClick = actionRunCallback<MediaWidgetActionCallback>(
                        actionParametersOf(MediaWidgetKeys.ACTION_PARAM to "next")
                    )
                )
            }
        }
    }
}

class MediaWidgetActionCallback : ActionCallback {
    override suspend fun onAction(context: Context, glanceId: GlanceId, parameters: ActionParameters) {
        val action = parameters[MediaWidgetKeys.ACTION_PARAM] ?: return
        val service = LinkDeckService.instance ?: return
        val devId = service.activeTargetDeviceId ?: return
        val mediaPlugin = service.pluginManager.getPlugin("media") as? MediaPlugin ?: return

        when (action) {
            "toggle" -> mediaPlugin.togglePlayPause(devId)
            "next" -> mediaPlugin.next(devId)
            "previous" -> mediaPlugin.previous(devId)
        }
    }
}

class MediaControlWidgetReceiver : GlanceAppWidgetReceiver() {
    override val glanceAppWidget: GlanceAppWidget = MediaControlWidget()
}

object MediaControlWidgetUpdater {
    suspend fun update(context: Context, state: PcMediaState) {
        try {
            val manager = GlanceAppWidgetManager(context)
            val glanceIds = manager.getGlanceIds(MediaControlWidget::class.java)
            glanceIds.forEach { glanceId ->
                updateAppWidgetState(context, PreferencesGlanceStateDefinition, glanceId) { prefs ->
                    prefs.toMutablePreferences().apply {
                        this[MediaWidgetKeys.TITLE] = state.title
                        this[MediaWidgetKeys.ARTIST] = state.artist.ifEmpty { state.appName }
                        this[MediaWidgetKeys.IS_PLAYING] = state.isPlaying
                    }
                }
                MediaControlWidget().update(context, glanceId)
            }
        } catch (_: Exception) {
        }
    }
}
