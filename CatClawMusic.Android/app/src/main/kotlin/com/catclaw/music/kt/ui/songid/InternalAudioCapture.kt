package com.catclaw.music.kt.ui.songid

import android.app.Activity
import android.content.Context
import android.content.Intent
import android.media.projection.MediaProjectionManager
import android.os.Build
import androidx.activity.ComponentActivity
import androidx.activity.result.contract.ActivityResultContracts
import androidx.core.content.ContextCompat
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull

/**
 * 手机内录授权和采集的桥。
 *
 * 悬浮球是 WindowManager 窗口，不能直接 startActivityForResult；这里用一个透明的
 * Activity 只负责拿 MediaProjection 授权，授权后把 token 交给前台 Service 采集
 * AudioPlaybackCapture。UI 不出现“麦克风/内录”选择，调用方只在耳机场景走这里。
 */
internal object InternalAudioCapture {
    private var pending: CompletableDeferred<FloatArray?>? = null
    private var runningContext: Context? = null

    fun capture(context: Context, scope: CoroutineScope, onResult: (FloatArray?) -> Unit) {
        cancel()
        val deferred = CompletableDeferred<FloatArray?>()
        pending = deferred
        runningContext = context.applicationContext
        scope.launch(Dispatchers.Main.immediate) {
            val launched = runCatching {
                context.startActivity(
                    Intent(context, AudioCapturePermissionActivity::class.java).apply {
                        addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP)
                    },
                )
            }.isSuccess
            if (!launched) {
                pending = null
                onResult(null)
                return@launch
            }
            val pcm = withTimeoutOrNull(30_000L) { deferred.await() }
            if (pending === deferred) pending = null
            if (pcm == null) {
                runCatching {
                    context.stopService(Intent(context, InternalAudioCaptureService::class.java))
                }
            }
            onResult(pcm)
        }
    }

    fun onPermissionGranted(activity: Activity, resultCode: Int, data: Intent) {
        val intent = Intent(activity, InternalAudioCaptureService::class.java).apply {
            putExtra(InternalAudioCaptureService.EXTRA_RESULT_CODE, resultCode)
            putExtra(InternalAudioCaptureService.EXTRA_RESULT_DATA, data)
        }
        runCatching { ContextCompat.startForegroundService(activity, intent) }
            .onFailure {
                pending?.complete(null)
                pending = null
            }
    }

    fun onPermissionDenied() {
        pending?.complete(null)
        pending = null
    }

    fun deliver(pcm: FloatArray?) {
        pending?.complete(pcm)
        pending = null
    }

    fun cancel() {
        pending?.cancel()
        pending = null
        runningContext?.let { context ->
            runCatching { context.stopService(Intent(context, InternalAudioCaptureService::class.java)) }
        }
        runningContext = null
    }
}

/** 只负责系统 MediaProjection 授权弹窗，不显示自己的界面。 */
class AudioCapturePermissionActivity : ComponentActivity() {
    private val launcher = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
        if (result.resultCode == RESULT_OK && result.data != null) {
            InternalAudioCapture.onPermissionGranted(this, result.resultCode, result.data!!)
        } else {
            InternalAudioCapture.onPermissionDenied()
        }
        finish()
    }

    override fun onCreate(savedInstanceState: android.os.Bundle?) {
        super.onCreate(savedInstanceState)
        if (savedInstanceState != null) {
            finish()
            return
        }
        val manager = getSystemService(Context.MEDIA_PROJECTION_SERVICE) as? MediaProjectionManager
        if (manager == null) {
            InternalAudioCapture.onPermissionDenied()
            finish()
            return
        }
        runCatching { launcher.launch(manager.createScreenCaptureIntent()) }
            .onFailure {
                InternalAudioCapture.onPermissionDenied()
                finish()
            }
    }
}

internal val isMediaProjectionSupported: Boolean
    get() = Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q
