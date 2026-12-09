package com.catclaw.music.kt.ui

import android.content.Context
import android.content.SharedPreferences
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/**
 * 全局悬浮球本机开关（应用内/应用外共用一颗）。
 *
 * 用进程级 StateFlow，聊天页里的开关和根层的悬浮球共享同一份状态；
 * SharedPreferences 只存一个 bool，不引入 DataStore，避免为了一个开关加依赖。
 */
internal object FloatingBallPreferences {
    private const val FILE = "floating_ball_settings"
    private const val KEY_ENABLED = "enabled"
    private const val KEY_SYSTEM_ENABLED = "system_enabled"
    private const val KEY_X_RATIO = "system_x_ratio"
    private const val KEY_Y_RATIO = "system_y_ratio"

    private var prefs: SharedPreferences? = null
    private val _enabled = MutableStateFlow(true)
    val enabled: StateFlow<Boolean> = _enabled.asStateFlow()

    private val _systemEnabled = MutableStateFlow(false)
    val systemEnabled: StateFlow<Boolean> = _systemEnabled.asStateFlow()

    /** 应用外拖动后递增；应用内据此重新读取同一份位置，而不是只在首次布局时读一次。 */
    private val _positionRevision = MutableStateFlow(0)
    val positionRevision: StateFlow<Int> = _positionRevision.asStateFlow()

    @Synchronized
    fun attach(context: Context) {
        if (prefs != null) return
        val p = context.applicationContext.getSharedPreferences(FILE, Context.MODE_PRIVATE)
        prefs = p
        val enabled = p.getBoolean(KEY_ENABLED, p.getBoolean(KEY_SYSTEM_ENABLED, true))
        _enabled.value = enabled
        _systemEnabled.value = enabled
    }

    @Synchronized
    fun setEnabled(context: Context, enabled: Boolean) {
        attach(context)
        prefs?.edit()
            ?.putBoolean(KEY_ENABLED, enabled)
            ?.putBoolean(KEY_SYSTEM_ENABLED, enabled)
            ?.apply()
        _enabled.value = enabled
        _systemEnabled.value = enabled
    }

    /** 兼容旧设置行；应用内外已经统一，所以直接改同一个开关。 */
    @Synchronized
    fun setSystemEnabled(context: Context, enabled: Boolean) = setEnabled(context, enabled)

    /** 悬浮球位置：应用内/应用外共用，0..1 表示在可移动范围内的比例，横竖屏/分辨率变化后仍能夹取到可见区域。 */
    @Synchronized
    fun systemPosition(context: Context): Pair<Float, Float>? {
        attach(context)
        val p = prefs ?: return null
        if (!p.contains(KEY_X_RATIO) || !p.contains(KEY_Y_RATIO)) return null
        return p.getFloat(KEY_X_RATIO, 1f) to p.getFloat(KEY_Y_RATIO, 0.66f)
    }

    @Synchronized
    fun saveSystemPosition(context: Context, xRatio: Float, yRatio: Float) {
        attach(context)
        prefs?.edit()
            ?.putFloat(KEY_X_RATIO, xRatio.coerceIn(0f, 1f))
            ?.putFloat(KEY_Y_RATIO, yRatio.coerceIn(0f, 1f))
            ?.apply()
        _positionRevision.value++
    }
}
