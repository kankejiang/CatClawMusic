package com.catclaw.music.kt.ui

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue

/**
 * 全局悬浮球的启动请求。
 *
 * 球只有一颗：系统窗口里的 [FloatingBallOverlay]。聊天页只消费这里的页面请求，
 * 不再自己渲染第二颗 Compose 球。
 */
internal object FloatingAssistantLauncher {
    var pageRequest by mutableIntStateOf(0)
        private set
    var chatRequest by mutableIntStateOf(0)
        private set
    var chatOpen by mutableStateOf(false)
    var overlayChatRequest by mutableIntStateOf(0)
        private set
    var externalVoiceRequest by mutableIntStateOf(0)
        private set
    /** 悬浮球语音识别完成后要直接送进聊天的一句话 */
    var pendingVoiceText by mutableStateOf<String?>(null)
        private set
    var lyricsRequest by mutableIntStateOf(0)
        private set
    private var voiceReplyListener: ((String) -> Unit)? = null

    fun setVoiceReplyListener(listener: ((String) -> Unit)?) {
        voiceReplyListener = listener
    }

    fun deliverVoiceReply(text: String) {
        voiceReplyListener?.invoke(text)
    }

    fun requestChatFromOverlay() {
        overlayChatRequest++
    }

    fun requestExternalVoice() {
        externalVoiceRequest++
    }

    fun openChat() {
        pageRequest++
        chatRequest++
    }

    fun consumeChatRequest() {
        chatRequest = 0
    }

    fun sendVoiceText(text: String) {
        pendingVoiceText = text
    }

    fun consumeVoiceText() {
        pendingVoiceText = null
    }

    fun requestLyrics() {
        lyricsRequest++
    }
}
