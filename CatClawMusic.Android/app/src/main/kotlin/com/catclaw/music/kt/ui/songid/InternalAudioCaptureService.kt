package com.catclaw.music.kt.ui.songid

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioPlaybackCaptureConfiguration
import android.media.AudioRecord
import android.media.MediaRecorder
import android.media.projection.MediaProjection
import android.media.projection.MediaProjectionManager
import android.os.Build
import android.os.IBinder
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import com.catclaw.music.kt.R
import kotlin.concurrent.thread
import kotlin.math.max
import kotlin.math.min

/**
 * 用 AudioPlaybackCapture 采集其他 App 正在播放的声音。
 *
 * 只在耳机/蓝牙场景使用；系统每次都要用户确认 MediaProjection。
 */
class InternalAudioCaptureService : Service() {
    private var projection: MediaProjection? = null
    private var record: AudioRecord? = null
    private var worker: Thread? = null
    private var stopped = false

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        ensureChannel()
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent == null) {
            stopSelf()
            return START_NOT_STICKY
        }
        val notification = NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_ai_settings)
            .setContentTitle("猫爪音乐正在识曲")
            .setContentText("正在采集手机内部声音")
            .setOngoing(true)
            .setSilent(true)
            .setPriority(NotificationCompat.PRIORITY_LOW)
            .build()
        val type = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION
        } else {
            0
        }
        runCatching {
            ServiceCompat.startForeground(this, NOTIFICATION_ID, notification, type)
        }.onFailure {
            InternalAudioCapture.deliver(null)
            stopSelf()
            return START_NOT_STICKY
        }

        val resultCode = intent.getIntExtra(EXTRA_RESULT_CODE, 0)
        @Suppress("DEPRECATION")
        val data = intent.getParcelableExtra<Intent>(EXTRA_RESULT_DATA)
        val manager = getSystemService(Context.MEDIA_PROJECTION_SERVICE) as? MediaProjectionManager
        if (resultCode == 0 || data == null || manager == null) {
            InternalAudioCapture.deliver(null)
            stopSelf()
            return START_NOT_STICKY
        }
        projection = runCatching { manager.getMediaProjection(resultCode, data) }.getOrNull()
        if (projection == null) {
            InternalAudioCapture.deliver(null)
            stopSelf()
            return START_NOT_STICKY
        }
        stopped = false
        worker = thread(name = "catclaw-internal-audio") { captureLoop() }
        return START_NOT_STICKY
    }

    private fun captureLoop() {
        val p = projection ?: return
        val pcm = runCatching {
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q) return@runCatching null
            val config = AudioPlaybackCaptureConfiguration.Builder(p)
                .addMatchingUsage(AudioAttributes.USAGE_MEDIA)
                .addMatchingUsage(AudioAttributes.USAGE_GAME)
                .addMatchingUsage(AudioAttributes.USAGE_UNKNOWN)
                .build()
            val format = AudioFormat.Builder()
                .setSampleRate(SAMPLE_RATE)
                .setEncoding(AudioFormat.ENCODING_PCM_FLOAT)
                .setChannelMask(AudioFormat.CHANNEL_IN_STEREO)
                .build()
            val minBuffer = AudioRecord.getMinBufferSize(
                SAMPLE_RATE,
                AudioFormat.CHANNEL_IN_STEREO,
                AudioFormat.ENCODING_PCM_FLOAT,
            ).coerceAtLeast(SAMPLE_RATE * 2)
            val r = AudioRecord.Builder()
                .setAudioFormat(format)
                .setBufferSizeInBytes(max(minBuffer, SAMPLE_RATE * 4))
                .setAudioPlaybackCaptureConfig(config)
                .build()
            record = r
            if (r.state != AudioRecord.STATE_INITIALIZED) {
                r.release()
                return@runCatching null
            }
            val totalFrames = SAMPLE_RATE * CAPTURE_SECONDS
            val out = FloatArray(totalFrames)
            val temp = FloatArray(4_096 * 2)
            var frames = 0
            runCatching {
                r.startRecording()
                while (!stopped && frames < totalFrames) {
                    val read = r.read(temp, 0, temp.size, AudioRecord.READ_BLOCKING)
                    if (read <= 0) break
                    var i = 0
                    while (i + 1 < read && frames < totalFrames) {
                        out[frames++] = (temp[i] + temp[i + 1]) * .5f
                        i += 2
                    }
                }
            }
            runCatching { r.stop() }
            runCatching { r.release() }
            record = null
            if (frames > 0) out.copyOf(frames) else null
        }.getOrNull()
        InternalAudioCapture.deliver(pcm)
        runCatching { p.stop() }
        projection = null
        stopSelf()
    }

    override fun onDestroy() {
        stopped = true
        runCatching { record?.stop() }
        runCatching { record?.release() }
        record = null
        runCatching { projection?.stop() }
        projection = null
        worker = null
        super.onDestroy()
    }

    private fun ensureChannel() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return
        val manager = getSystemService(NotificationManager::class.java) ?: return
        if (manager.getNotificationChannel(CHANNEL_ID) != null) return
        manager.createNotificationChannel(
            NotificationChannel(CHANNEL_ID, "听歌识曲", NotificationManager.IMPORTANCE_LOW).apply {
                description = "手机内录识曲"
                setShowBadge(false)
            },
        )
    }

    companion object {
        const val EXTRA_RESULT_CODE = "result_code"
        const val EXTRA_RESULT_DATA = "result_data"
        private const val CHANNEL_ID = "catclaw_song_recognition"
        private const val NOTIFICATION_ID = 0x0CA8
        private const val SAMPLE_RATE = 48_000
        private const val CAPTURE_SECONDS = 7
    }
}
