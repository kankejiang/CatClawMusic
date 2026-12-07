package com.catclaw.music.kt.ui

import android.content.Context
import android.content.SharedPreferences
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/**
 * 悬浮球本机开关。
 *
 * 用进程级 StateFlow，聊天页里的开关和根层的悬浮球共享同一份状态；
 * SharedPreferences 只存一个 bool，不引入 DataStore，避免为了一个开关加依赖。
 */
internal object FloatingBallPreferences {
    private const val FILE = "floating_ball_settings"
    private const val KEY_ENABLED = "enabled"
    private const val KEY_SYSTEM_ENABLED = "system_enabled"

    private var prefs: SharedPreferences? = null
    private val _enabled = MutableStateFlow(true)
    val enabled: StateFlow<Boolean> = _enabled.asStateFlow()

    private val _systemEnabled = MutableStateFlow(false)
    val systemEnabled: StateFlow<Boolean> = _systemEnabled.asStateFlow()

    @Synchronized
    fun attach(context: Context) {
        if (prefs != null) return
        val p = context.applicationContext.getSharedPreferences(FILE, Context.MODE_PRIVATE)
        prefs = p
        _enabled.value = p.getBoolean(KEY_ENABLED, true)
        _systemEnabled.value = p.getBoolean(KEY_SYSTEM_ENABLED, false)
    }

    @Synchronized
    fun setEnabled(context: Context, enabled: Boolean) {
        attach(context)
        prefs?.edit()?.putBoolean(KEY_ENABLED, enabled)?.apply()
        _enabled.value = enabled
    }

    @Synchronized
    fun setSystemEnabled(context: Context, enabled: Boolean) {
        attach(context)
        prefs?.edit()?.putBoolean(KEY_SYSTEM_ENABLED, enabled)?.apply()
        _systemEnabled.value = enabled
    }
}
