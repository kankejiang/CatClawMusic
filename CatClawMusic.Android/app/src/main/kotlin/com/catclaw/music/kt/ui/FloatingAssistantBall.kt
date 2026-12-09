package com.catclaw.music.kt.ui

import android.graphics.ImageDecoder
import android.graphics.drawable.AnimatedImageDrawable
import android.widget.ImageView
import androidx.compose.foundation.layout.size
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import com.catclaw.music.kt.R

/**
 * 全局悬浮球的启动请求。
 *
 * 真正的球只有一颗：系统窗口里的 [FloatingBallOverlay]。聊天页只消费这里的页面请求，
 * 不再自己渲染一颗 Compose 球。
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

internal enum class EvaState(val res: Int) {
    /** 球在左半屏：眼睛朝右看屏幕内容。 */
    IDLE_LEFT(R.drawable.eva_idle_left),
    /** 球在右半屏：眼睛朝左看屏幕内容。 */
    IDLE_RIGHT(R.drawable.eva_idle_right),
    MUSIC(R.drawable.eva_music),
    THINKING(R.drawable.eva_connecting),
    REPLYING(R.drawable.eva_happy),
    SPEAKING(R.drawable.eva_announce),
    CLICK_LEFT(R.drawable.eva_greet_right),
    CLICK_RIGHT(R.drawable.eva_greet_left),
    LISTEN_LEFT(R.drawable.eva_listen_right),
    LISTEN_RIGHT(R.drawable.eva_listen_left),
}

internal val StickerSize = 46.dp

/** 唯一一份 EVA 贴纸渲染：应用内/应用外都走这里。 */
@Composable
internal fun EvaSticker(
    state: EvaState,
    size: Dp,
    modifier: Modifier = Modifier,
) {
    val context = LocalContext.current
    val drawable = remember(state) {
        runCatching {
            ImageDecoder.decodeDrawable(ImageDecoder.createSource(context.resources, state.res))
        }.getOrNull()
    }
    DisposableEffect(drawable) {
        val animated = drawable as? AnimatedImageDrawable
        animated?.apply {
            repeatCount = AnimatedImageDrawable.REPEAT_INFINITE
            start()
        }
        onDispose { animated?.stop() }
    }
    AndroidView(
        factory = { ctx ->
            ImageView(ctx).apply {
                scaleType = ImageView.ScaleType.FIT_CENTER
                setBackgroundColor(android.graphics.Color.TRANSPARENT)
            }
        },
        update = { view ->
            if (view.drawable !== drawable) view.setImageDrawable(drawable)
        },
        modifier = modifier.size(size),
    )
}
