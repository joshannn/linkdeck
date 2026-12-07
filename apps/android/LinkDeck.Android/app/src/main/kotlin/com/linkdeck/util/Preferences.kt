package com.linkdeck.util

import android.content.Context
import androidx.datastore.core.DataStore
import androidx.datastore.preferences.core.Preferences
import androidx.datastore.preferences.core.booleanPreferencesKey
import androidx.datastore.preferences.core.edit
import androidx.datastore.preferences.core.intPreferencesKey
import androidx.datastore.preferences.core.longPreferencesKey
import androidx.datastore.preferences.core.stringPreferencesKey
import androidx.datastore.preferences.preferencesDataStore
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.map
import java.util.UUID

val Context.dataStore: DataStore<Preferences> by preferencesDataStore(name = "linkdeck_settings")

/**
 * Type-safe DataStore wrapper for all LinkDeck application preferences.
 */
class AppPreferences(private val context: Context) {

    companion object {
        val KEY_DEVICE_ID = stringPreferencesKey("device_id")
        val KEY_DEVICE_NAME = stringPreferencesKey("device_name")
        val KEY_START_ON_BOOT = booleanPreferencesKey("start_on_boot")
        val KEY_AUTO_CLIPBOARD = booleanPreferencesKey("auto_clipboard_sync")
        val KEY_AUTO_CLIPBOARD_MIGRATED = booleanPreferencesKey("auto_clipboard_sync_migrated")
        val KEY_CONFIRM_POWER = booleanPreferencesKey("confirm_power_commands")
        val KEY_VOLUME_KEYS_CONTROL_PC = booleanPreferencesKey("volume_keys_control_pc")
        val KEY_HAPTIC_FEEDBACK = booleanPreferencesKey("haptic_feedback")
        val KEY_ACTIVE_DEVICE_ID = stringPreferencesKey("active_device_id")
        val KEY_DND_MODE = booleanPreferencesKey("dnd_mode")

        // Gesture configuration
        val KEY_GESTURE_DOUBLE_TAP_RIGHT = stringPreferencesKey("gesture_double_tap_right") // "next" or "seek_forward"
        val KEY_GESTURE_DOUBLE_TAP_LEFT = stringPreferencesKey("gesture_double_tap_left")   // "previous" or "seek_backward"
        val KEY_SHARED_FOLDER_URI = stringPreferencesKey("shared_folder_uri")
        val KEY_RECEIVE_FOLDER_URI = stringPreferencesKey("receive_folder_uri")
    }

    val deviceIdFlow: Flow<String> = context.dataStore.data.map { prefs ->
        prefs[KEY_DEVICE_ID] ?: UUID.randomUUID().toString().also { newId ->
            // Save on first access
            kotlinx.coroutines.runBlocking {
                context.dataStore.edit { it[KEY_DEVICE_ID] = newId }
            }
        }
    }

    val deviceNameFlow: Flow<String> = context.dataStore.data.map { prefs ->
        prefs[KEY_DEVICE_NAME] ?: android.os.Build.MODEL
    }

    val autoClipboardFlow: Flow<Boolean> = context.dataStore.data.map { prefs ->
        prefs[KEY_AUTO_CLIPBOARD] ?: true
    }

    suspend fun enableAutoClipboardSyncForUpgrade() {
        context.dataStore.edit { prefs ->
            if (prefs[KEY_AUTO_CLIPBOARD_MIGRATED] != true) {
                // Clipboard sharing is the requested default for this LinkDeck install.
                // This migration runs once; the user's setting is respected afterwards.
                prefs[KEY_AUTO_CLIPBOARD] = true
                prefs[KEY_AUTO_CLIPBOARD_MIGRATED] = true
            }
        }
    }

    val confirmPowerFlow: Flow<Boolean> = context.dataStore.data.map { prefs ->
        prefs[KEY_CONFIRM_POWER] ?: true
    }

    val volumeKeysControlPcFlow: Flow<Boolean> = context.dataStore.data.map { prefs ->
        prefs[KEY_VOLUME_KEYS_CONTROL_PC] ?: true
    }

    val hapticFeedbackFlow: Flow<Boolean> = context.dataStore.data.map { prefs ->
        prefs[KEY_HAPTIC_FEEDBACK] ?: true
    }

    val startOnBootFlow: Flow<Boolean> = context.dataStore.data.map { prefs ->
        prefs[KEY_START_ON_BOOT] ?: false
    }

    val dndModeFlow: Flow<Boolean> = context.dataStore.data.map { prefs ->
        prefs[KEY_DND_MODE] ?: false
    }

    val activeDeviceIdFlow: Flow<String?> = context.dataStore.data.map { prefs ->
        prefs[KEY_ACTIVE_DEVICE_ID]
    }

    val gestureDoubleTapRightFlow: Flow<String> = context.dataStore.data.map { prefs ->
        prefs[KEY_GESTURE_DOUBLE_TAP_RIGHT] ?: "seek_forward"
    }

    val gestureDoubleTapLeftFlow: Flow<String> = context.dataStore.data.map { prefs ->
        prefs[KEY_GESTURE_DOUBLE_TAP_LEFT] ?: "seek_backward"
    }

    val sharedFolderUriFlow: Flow<String?> = context.dataStore.data.map { prefs ->
        prefs[KEY_SHARED_FOLDER_URI]
    }

    val receiveFolderUriFlow: Flow<String?> = context.dataStore.data.map { prefs ->
        prefs[KEY_RECEIVE_FOLDER_URI]
    }

    suspend fun setDeviceName(name: String) {
        context.dataStore.edit { it[KEY_DEVICE_NAME] = name }
    }

    suspend fun setAutoClipboard(enabled: Boolean) {
        context.dataStore.edit { it[KEY_AUTO_CLIPBOARD] = enabled }
    }

    suspend fun setConfirmPower(enabled: Boolean) {
        context.dataStore.edit { it[KEY_CONFIRM_POWER] = enabled }
    }

    suspend fun setVolumeKeysControlPc(enabled: Boolean) {
        context.dataStore.edit { it[KEY_VOLUME_KEYS_CONTROL_PC] = enabled }
    }

    suspend fun setHapticFeedback(enabled: Boolean) {
        context.dataStore.edit { it[KEY_HAPTIC_FEEDBACK] = enabled }
    }

    suspend fun setStartOnBoot(enabled: Boolean) {
        context.dataStore.edit { it[KEY_START_ON_BOOT] = enabled }
    }

    suspend fun setDndMode(enabled: Boolean) {
        context.dataStore.edit { it[KEY_DND_MODE] = enabled }
    }

    suspend fun setActiveDeviceId(deviceId: String?) {
        context.dataStore.edit {
            if (deviceId != null) it[KEY_ACTIVE_DEVICE_ID] = deviceId
            else it.remove(KEY_ACTIVE_DEVICE_ID)
        }
    }

    suspend fun setGestureDoubleTapRight(action: String) {
        context.dataStore.edit { it[KEY_GESTURE_DOUBLE_TAP_RIGHT] = action }
    }

    suspend fun setGestureDoubleTapLeft(action: String) {
        context.dataStore.edit { it[KEY_GESTURE_DOUBLE_TAP_LEFT] = action }
    }

    suspend fun setSharedFolderUri(uri: String?) {
        context.dataStore.edit {
            if (uri != null) it[KEY_SHARED_FOLDER_URI] = uri
            else it.remove(KEY_SHARED_FOLDER_URI)
        }
    }

    suspend fun setReceiveFolderUri(uri: String?) {
        context.dataStore.edit {
            if (uri != null) it[KEY_RECEIVE_FOLDER_URI] = uri
            else it.remove(KEY_RECEIVE_FOLDER_URI)
        }
    }
}
