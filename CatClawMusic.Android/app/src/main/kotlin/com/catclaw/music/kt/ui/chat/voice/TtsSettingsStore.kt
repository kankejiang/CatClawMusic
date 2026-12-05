package com.catclaw.music.kt.ui.chat.voice

import android.content.Context
import androidx.lifecycle.ViewModel
import dagger.hilt.android.lifecycle.HiltViewModel
import dagger.hilt.android.qualifiers.ApplicationContext
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

enum class TtsEngineKind {
    EDGE,
    SYSTEM,
}

/** 语音通话「说」那一半的实现：Edge 在线合成 / Android 系统 TTS */
interface VoiceTts {
    suspend fun speak(text: String): Result<Unit>
    fun stop()
    fun release()
}

@Singleton
class TtsSettingsStore @Inject constructor(
    @ApplicationContext context: Context,
) {
    private val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    private val _engine = MutableStateFlow(load())
    val engine: StateFlow<TtsEngineKind> = _engine.asStateFlow()

    fun setEngine(kind: TtsEngineKind) {
        _engine.value = kind
        prefs.edit().putString(KEY_ENGINE, kind.name).apply()
    }

    private fun load(): TtsEngineKind = runCatching {
        TtsEngineKind.valueOf(prefs.getString(KEY_ENGINE, TtsEngineKind.EDGE.name) ?: TtsEngineKind.EDGE.name)
    }.getOrDefault(TtsEngineKind.EDGE)

    private companion object {
        const val PREFS = "voice_tts"
        const val KEY_ENGINE = "engine"
    }
}

@HiltViewModel
class TtsSettingsViewModel @Inject constructor(
    private val store: TtsSettingsStore,
) : ViewModel() {

    val engine: StateFlow<TtsEngineKind> = store.engine

    fun setEngine(kind: TtsEngineKind) = store.setEngine(kind)
}
