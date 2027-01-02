package com.linkdeck.plugins

import android.content.Context
import android.hardware.camera2.CameraManager
import android.media.AudioAttributes
import android.media.AudioManager
import android.media.ToneGenerator
import android.media.Ringtone
import android.media.RingtoneManager
import android.os.Build
import android.os.VibrationEffect
import android.os.Vibrator
import android.os.VibratorManager
import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import com.linkdeck.util.Logger
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.JsonPrimitive

/**
 * Handles "Find My Phone": temporarily raises alarm volume and rings with vibration and flashlight.
 */
class FindPhonePlugin(
    private val context: Context,
    private val scope: CoroutineScope
) : Plugin {
    override val name: String = "findphone"
    override val packetTypePrefix: String = "linkdeck.findphone."

    private val vibrator = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
        val vm = context.getSystemService(Context.VIBRATOR_MANAGER_SERVICE) as? VibratorManager
        vm?.defaultVibrator
    } else {
        @Suppress("DEPRECATION")
        context.getSystemService(Context.VIBRATOR_SERVICE) as? Vibrator
    }
    private val cameraManager = context.getSystemService(Context.CAMERA_SERVICE) as? CameraManager

    private val audio = context.getSystemService(AudioManager::class.java)
    private val alarmVolume = audio?.let { manager ->
        FindPhoneVolume(
            current = { manager.getStreamVolume(AudioManager.STREAM_ALARM) },
            maximum = { manager.getStreamMaxVolume(AudioManager.STREAM_ALARM) },
            set = { manager.setStreamVolume(AudioManager.STREAM_ALARM, it, 0) }
        )
    }
    private var fallbackTone: ToneGenerator? = null
    private var ringtone: Ringtone? = null
    private var flashJob: Job? = null
    private var session: RingSession<DeviceConnection>? = null
    private var watchdog: Job? = null

    private val _isRingingFlow = MutableStateFlow(false)
    val isRingingFlow: StateFlow<Boolean> = _isRingingFlow.asStateFlow()

    override suspend fun initialize() {
        Logger.d("FindPhonePlugin", "Find Phone plugin initialized")
    }

    override suspend fun handlePacket(connection: DeviceConnection, packet: Packet) {
        val target = (packet.body["target"] as? JsonPrimitive)?.content
        synchronized(this) {
            if (!connection.allows(packet.type, false)) return
            when (packet.type) {
                PacketType.FIND_PHONE_RING -> if (target == null || target == "phone") startRinging(connection)
                PacketType.FIND_PHONE_STOP -> if (target == "phone" && session?.owner === connection) stopRinging()
            }
        }
    }

    private fun startRinging(peer: DeviceConnection) {
        if (session != null) return
        val alarm = RingSession(peer, android.os.SystemClock.elapsedRealtime())
        session = alarm
        watchdog = scope.launch {
            while (isActive) {
                delay(500)
                synchronized(this@FindPhonePlugin) {
                    if (session !== alarm) return@launch
                    if (!alarm.active(peer, android.os.SystemClock.elapsedRealtime(), peer.allows(PacketType.FIND_PHONE_RING, false))) {
                        stopRinging()
                        return@launch
                    }
                }
            }
        }
        _isRingingFlow.value = true
        Logger.i("FindPhonePlugin", "Starting Find My Phone alarm!")

        runCatching { alarmVolume?.raise() }.onFailure {
            Logger.w("FindPhonePlugin", "Android restricted alarm volume. Trying the existing level.")
        }
        if (!playAlarm()) {
            stopAudio()
            Logger.w("FindPhonePlugin", "Alarm sound unavailable. Continuing vibration and light.")
        }

        try {
            // Start vibration pattern
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                val timings = longArrayOf(0, 500, 200, 500, 200, 500)
                val amplitudes = intArrayOf(0, 255, 0, 255, 0, 255)
                vibrator?.vibrate(VibrationEffect.createWaveform(timings, amplitudes, 0))
            } else {
                @Suppress("DEPRECATION")
                vibrator?.vibrate(longArrayOf(0, 500, 200, 500), 0)
            }
        } catch (_: Exception) {
            Logger.w("FindPhonePlugin", "Vibration unavailable")
        }
        startTorchFlash()
    }

    private fun playAlarm(): Boolean {
        try {
            // The symbolic alarm URI can point to silence. Resolve it before playing.
            val uri = RingtoneManager.getActualDefaultRingtoneUri(context, RingtoneManager.TYPE_ALARM)
                ?: RingtoneManager.getActualDefaultRingtoneUri(context, RingtoneManager.TYPE_RINGTONE)
            val sound = uri?.let { RingtoneManager.getRingtone(context, it) }
            if (sound != null) {
                ringtone = sound
                sound.audioAttributes = AudioAttributes.Builder()
                    .setUsage(AudioAttributes.USAGE_ALARM)
                    .setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION)
                    .build()
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                    sound.volume = 1f
                    sound.isLooping = true
                }
                sound.play()
                if (sound.isPlaying) return true
            }
        } catch (_: Exception) {
            Logger.w("FindPhonePlugin", "Default sound unavailable. Trying the alarm tone.")
        }
        runCatching { ringtone?.stop() }
        ringtone = null
        return runCatching {
            val tone = ToneGenerator(AudioManager.STREAM_ALARM, 100)
            fallbackTone = tone
            tone.startTone(ToneGenerator.TONE_SUP_RINGTONE, 30_000)
        }.getOrDefault(false)
    }

    private fun stopAudio() {
        runCatching { ringtone?.stop() }
        ringtone = null
        runCatching { fallbackTone?.stopTone() }
        runCatching { fallbackTone?.release() }
        fallbackTone = null
        runCatching { alarmVolume?.restore() }.onFailure {
            Logger.w("FindPhonePlugin", "Android could not restore the previous alarm volume")
        }
    }

    private fun startTorchFlash() {
        flashJob?.cancel()
        flashJob = scope.launch(Dispatchers.IO) {
            try {
                val cameraId = cameraManager?.cameraIdList?.firstOrNull() ?: return@launch
                var torchOn = false
                while (isActive && _isRingingFlow.value) {
                    torchOn = !torchOn
                    cameraManager?.setTorchMode(cameraId, torchOn)
                    delay(400L)
                }
                cameraManager?.setTorchMode(cameraId, false)
            } catch (_: Exception) {
            }
        }
    }

    @Synchronized
    fun stopRinging() {
        if (!_isRingingFlow.value) return
        _isRingingFlow.value = false
        Logger.i("FindPhonePlugin", "Stopping Find My Phone alarm")

        val owner = session?.owner
        session = null
        watchdog?.cancel()
        watchdog = null
        stopAudio()
        runCatching { vibrator?.cancel() }
        flashJob?.cancel()
        flashJob = null
        runCatching {
            cameraManager?.cameraIdList?.firstOrNull()?.let { cameraManager.setTorchMode(it, false) }
        }
        owner?.send(Packet(type = PacketType.FIND_PHONE_STOP, body = buildJsonObject { put("target", "dismissed") }))
    }

    override suspend fun shutdown() {
        stopRinging()
    }
}
