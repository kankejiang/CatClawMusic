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

    private val _voicePrompt = MutableStateFlow(prefs.getString(KEY_VOICE_PROMPT, "").orEmpty())
    val voicePrompt: StateFlow<String> = _voicePrompt.asStateFlow()

    /** 默认关闭：语音通话优先首句速度，需要更稳的推理时再打开。 */
    private val _voiceThinking = MutableStateFlow(prefs.getBoolean(KEY_VOICE_THINKING, false))
    val voiceThinking: StateFlow<Boolean> = _voiceThinking.asStateFlow()

    private val _voicePause = MutableStateFlow(
        TurnPause.entries.firstOrNull {
            it.name.equals(prefs.getString(KEY_VOICE_PAUSE, TurnPause.NORMAL.name), ignoreCase = true)
        } ?: TurnPause.NORMAL,
    )
    val voicePause: StateFlow<TurnPause> = _voicePause.asStateFlow()

    fun setVoicePrompt(value: String) {
        val clipped = value.take(1_200)
        _voicePrompt.value = clipped
        prefs.edit().putString(KEY_VOICE_PROMPT, clipped).apply()
    }

    fun setVoiceThinking(enabled: Boolean) {
        _voiceThinking.value = enabled
        prefs.edit().putBoolean(KEY_VOICE_THINKING, enabled).apply()
    }

    fun setVoicePause(pause: TurnPause) {
        _voicePause.value = pause
        prefs.edit().putString(KEY_VOICE_PAUSE, pause.name).apply()
    }

    private fun load(): TtsEngineKind = runCatching {
        TtsEngineKind.valueOf(prefs.getString(KEY_ENGINE, TtsEngineKind.EDGE.name) ?: TtsEngineKind.EDGE.name)
    }.getOrDefault(TtsEngineKind.EDGE)

    private companion object {
        const val PREFS = "voice_tts"
        const val KEY_ENGINE = "engine"
        const val KEY_VOICE_PROMPT = "voice_prompt"
        const val KEY_VOICE_THINKING = "voice_thinking"
        const val KEY_VOICE_PAUSE = "voice_pause"
    }
}

@HiltViewModel
class TtsSettingsViewModel @Inject constructor(
    private val store: TtsSettingsStore,
) : ViewModel() {

    val engine: StateFlow<TtsEngineKind> = store.engine
    val voicePrompt: StateFlow<String> = store.voicePrompt
    val voiceThinking: StateFlow<Boolean> = store.voiceThinking
    val voicePause: StateFlow<TurnPause> = store.voicePause

    fun setEngine(kind: TtsEngineKind) = store.setEngine(kind)
    fun setVoicePrompt(value: String) = store.setVoicePrompt(value)
    fun setVoiceThinking(enabled: Boolean) = store.setVoiceThinking(enabled)
    fun setVoicePause(pause: TurnPause) = store.setVoicePause(pause)
}
