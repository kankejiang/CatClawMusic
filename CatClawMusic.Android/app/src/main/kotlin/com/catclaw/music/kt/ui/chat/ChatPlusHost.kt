package com.catclaw.music.kt.ui.chat

import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue

/**
 * ＋ 面板的根层请求。
 *
 * 聊天页本身在 `backdropSource` 录制层内部，直接在里面画液态玻璃会采到自己
 * （真机 RenderThread SIGSEGV），之前的「一团糟」就是这么来的。
 * 所以面板内容由聊天页登记、由 [ChatPlusHost] 在 `CatClawRoot` 根层绘制 ——
 * 和播放页「更多」菜单（[com.catclaw.music.kt.ui.song.SongMenuHost]）走同一个挂点，
 * 也就能直接复用那套真正的液态玻璃。
 */
internal class ChatPlusRequest(
    val content: @Composable () -> Unit,
)

/** 根层唯一挂点：同一时刻只允许一个 ＋ 面板 */
private var pendingChatPlus by mutableStateOf<ChatPlusRequest?>(null)

/** 聊天页把当前面板登记到根层；传 null 表示收起 */
internal fun setChatPlusRequest(request: ChatPlusRequest?) {
    pendingChatPlus = request
}

/** 放在 CatClawRoot 的根层覆盖区，与 [SongMenuHost] 同级（录制层之外） */
@Composable
internal fun ChatPlusHost() {
    pendingChatPlus?.content?.invoke()
}
