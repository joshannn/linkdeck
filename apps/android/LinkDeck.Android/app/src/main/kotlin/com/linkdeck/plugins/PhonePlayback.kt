package com.linkdeck.plugins

import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioPlaybackCaptureConfiguration
import android.media.AudioRecord
import android.media.projection.MediaProjection
import android.os.Process
import android.os.SystemClock
import java.io.DataOutputStream
import java.io.OutputStream

internal object PhonePlayback {
    private const val RATE = 48000
    private const val BLOCK = RATE / 100 * 4 // 10 ms stereo PCM16

    fun header(out: DataOutputStream) {
        out.writeInt(0x4c443031)
        out.writeInt(RATE)
    }

    fun block(out: DataOutputStream, stamp: Long, pcm: ByteArray, count: Int) {
        require(count <= pcm.size)
        MirrorTiming.blockSize(count)
        out.writeLong(stamp)
        out.writeInt(count)
        out.write(pcm, 0, count)
        out.flush()
    }

    // Playback capture requires RECORD_AUDIO, but never select a microphone source.
    @androidx.annotation.RequiresApi(29)
    @android.annotation.SuppressLint("MissingPermission")
    fun stream(projection: MediaProjection, output: OutputStream, active: () -> Boolean, ready: () -> Unit) {
        val config = AudioPlaybackCaptureConfiguration.Builder(projection)
            .addMatchingUsage(AudioAttributes.USAGE_MEDIA)
            .addMatchingUsage(AudioAttributes.USAGE_GAME)
            .addMatchingUsage(AudioAttributes.USAGE_UNKNOWN)
            .excludeUid(Process.myUid()).build()
        val channels = AudioFormat.CHANNEL_IN_STEREO
        val pcm = AudioFormat.ENCODING_PCM_16BIT
        val minimum = AudioRecord.getMinBufferSize(RATE, channels, pcm)
        check(minimum > 0)
        val format = AudioFormat.Builder().setEncoding(pcm).setSampleRate(RATE).setChannelMask(channels).build()
        val recorder = AudioRecord.Builder().setAudioFormat(format).setBufferSizeInBytes(maxOf(minimum, BLOCK * 4))
            .setAudioPlaybackCaptureConfig(config).build()
        try {
            if (!active()) return
            recorder.startRecording()
            check(recorder.recordingState == AudioRecord.RECORDSTATE_RECORDING)
            val out = DataOutputStream(output.buffered())
            header(out)
            out.flush()
            ready()
            val data = ByteArray(BLOCK)
            while (active()) {
                val count = recorder.read(data, 0, BLOCK, AudioRecord.READ_BLOCKING)
                if (!active()) break
                block(out, SystemClock.elapsedRealtimeNanos() / 1000, data, count)
            }
        } finally {
            runCatching { recorder.stop() }
            recorder.release()
        }
    }
}
