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
}
