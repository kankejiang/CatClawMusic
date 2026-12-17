package com.catclaw.music.kt.ui

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.Manifest
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import com.catclaw.music.kt.MainActivity
import com.catclaw.music.kt.R
import com.catclaw.music.kt.data.lyrics.OverlayPermission

/**
 * 全局悬浮球的前台保活服务。
 *
 * 不是 UI：窗口仍由 [FloatingBallOverlay] / [FloatingVoiceOverlay] 用 WindowManager 挂。
 * 这个服务存在的唯一目的，是让 App 退到后台后仍然有麦克风权限 —— Android 11+ 的后台进程
 * 直接调用 RECORD_AUDIO 会被静音/拒绝，必须靠 foregroundServiceType=microphone 的前台服务。
 */
class FloatingBallOverlayService : Service() {

    override fun onCreate() {
        super.onCreate()
        ensureChannel()
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val notification = NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_ai_settings)
            .setContentTitle("猫爪音乐悬浮球")
            .setContentText("全局悬浮球与语音待命")
            .setContentIntent(
                PendingIntent.getActivity(
                    this,
                    0,
                    Intent(this, MainActivity::class.java),
                    PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
                ),
            )
            .setOngoing(true)
            .setSilent(true)
            .setPriority(NotificationCompat.PRIORITY_LOW)
            .build()
        // MICROPHONE 这个前台服务类型是 API 30 才公开的；Android 10 仍按普通前台服务运行，
        // 否则传入系统不认识的类型会让 startForeground 失败，悬浮球直接被 stopSelf 掉。
        val type = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE
        } else {
            ServiceInfo.FOREGROUND_SERVICE_TYPE_NONE
        }
        runCatching {
            ServiceCompat.startForeground(this, NOTIFICATION_ID, notification, type)
        }.onFailure {
            stopSelf()
            return START_NOT_STICKY
        }
        return START_NOT_STICKY
    }

    override fun onBind(intent: Intent?): IBinder? = null

    private fun ensureChannel() {
        val manager = getSystemService(NotificationManager::class.java) ?: return
        if (manager.getNotificationChannel(CHANNEL_ID) != null) return
        manager.createNotificationChannel(
            NotificationChannel(
                CHANNEL_ID,
                "悬浮球",
                NotificationManager.IMPORTANCE_LOW,
            ).apply {
                description = "全局悬浮球与语音待命"
                setShowBadge(false)
            },
        )
    }

    companion object {
        private const val CHANNEL_ID = "catclaw_floating_ball"
        private const val NOTIFICATION_ID = 0x0CA7

        /** App 在前台时调用；后台启动麦克风前台服务会被系统拒绝。 */
        fun sync(context: Context) {
            val app = context.applicationContext
            FloatingBallPreferences.attach(app)
            val micGranted = ContextCompat.checkSelfPermission(
                app,
                Manifest.permission.RECORD_AUDIO,
            ) == PackageManager.PERMISSION_GRANTED
            if (FloatingBallPreferences.systemEnabled.value && OverlayPermission.granted(app) && micGranted) {
                start(app)
            } else {
                stop(app)
            }
        }

        /** 应用内语音窗也走同一个麦克风保活；关闭后由 sync() 决定是否继续为应用外悬浮球保活。 */
        fun startForVoice(context: Context) {
            val app = context.applicationContext
            val micGranted = ContextCompat.checkSelfPermission(
                app,
                Manifest.permission.RECORD_AUDIO,
            ) == PackageManager.PERMISSION_GRANTED
            if (micGranted) start(app)
        }

        private fun start(context: Context) {
            runCatching {
                ContextCompat.startForegroundService(
                    context,
                    Intent(context, FloatingBallOverlayService::class.java),
                )
            }
        }

        private fun stop(context: Context) {
            runCatching { context.stopService(Intent(context, FloatingBallOverlayService::class.java)) }
        }
    }
}
