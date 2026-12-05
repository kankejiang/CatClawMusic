package com.catclaw.music.kt.ui.chat

import android.content.Context
import android.graphics.ImageDecoder
import android.net.Uri
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.catclaw.music.kt.R
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.badgeTintOn

/**
 * 聊天页头像。
 *
 * 用户要求（2026-12）：对话双方都要有头像，Yuki 换新头像；后续再做「用户自定义头像」。
 * 所以这里把用户头像单独抽成了 [UserAvatar]：
 *  - 默认是程序画的渐变人像占位（不依赖资源，深浅主题都协调）；
 *  - 一旦设置里选了图片（后续接设置页），把 URI 写进 [ChatAvatarStore] 就会自动替换成用户头像。
 * 目前设置入口还没做，但数据通路已经打通，接的时候只需要一个图片选择器 + `ChatAvatarStore.save(context, uri)`。
 */
object ChatAvatarState {
    /** 用户自定义头像 URI；null = 用默认占位。设置页改这个值，聊天页会立即重组 */
    var userAvatarUri by mutableStateOf<String?>(null)
        internal set

    internal fun set(uri: String?) {
        userAvatarUri = uri
    }
}

object ChatAvatarStore {
    private const val PREFS = "chat_avatar"
    private const val KEY_USER_URI = "user_avatar_uri"

    fun load(context: Context): String? =
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getString(KEY_USER_URI, null)

    /** 后续「自定义头像」设置页调用：传 null 恢复默认头像 */
    fun save(context: Context, uri: String?) {
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit()
            .putString(KEY_USER_URI, uri)
            .apply()
        ChatAvatarState.set(uri)
    }
}

/** Yuki 的新头像（`res/drawable-nodpi/avatar_yuki.png`），圆形裁切 + 半透明描边 */
@Composable
fun YukiAvatar(size: Dp, ring: Boolean = false) {
    val palette = LocalCatClawPalette.current
    Box(
        modifier = Modifier
            .size(size)
            .clip(CircleShape)
            .then(
                if (ring) Modifier.border(
                    1.dp,
                    Color(palette.textPrimary).copy(alpha = 0.18f),
                    CircleShape,
                ) else Modifier,
            ),
    ) {
        Image(
            painter = painterResource(R.drawable.avatar_yuki),
            contentDescription = null,
            contentScale = ContentScale.Crop,
            modifier = Modifier.fillMaxSize(),
        )
    }
}

/**
 * 用户头像。有自定义 URI 就用图，没有就画一个默认的人像剪影。
 * 自定义头像加载失败（文件被删/权限丢了）时静默回落默认，不会让聊天页崩。
 */
@Composable
fun UserAvatar(size: Dp) {
    val context = LocalContext.current
    val stored = remember { ChatAvatarStore.load(context) }
    // 先用持久化值兜底，设置页改了 state 之后以 state 为准
    val uri = ChatAvatarState.userAvatarUri ?: stored
    var bitmap by remember(uri) { mutableStateOf<ImageBitmap?>(null) }
    LaunchedEffect(uri) {
        if (uri.isNullOrBlank()) {
            bitmap = null
            return@LaunchedEffect
        }
        bitmap = runCatching { decodeAvatar(context, uri) }.getOrNull()
    }

    Box(modifier = Modifier.size(size).clip(CircleShape)) {
        val image = bitmap
        if (image != null) {
            Image(
                bitmap = image,
                contentDescription = null,
                contentScale = ContentScale.Crop,
                modifier = Modifier.fillMaxSize(),
            )
        } else {
            DefaultUserAvatar(size)
        }
    }
}

private fun decodeAvatar(context: Context, uri: String): ImageBitmap {
    val parsed = Uri.parse(uri)
    val source = ImageDecoder.createSource(context.contentResolver, parsed)
    val decoded = ImageDecoder.decodeBitmap(source) { decoder, _, _ ->
        decoder.isMutableRequired = false
        // 头像不需要原图尺寸；解码时就缩到 512，省内存
        decoder.setTargetSize(512, 512)
    }
    return decoded.asImageBitmap()
}

/** 默认用户头像：主题色渐变圆 + 白色人像剪影 */
@Composable
private fun DefaultUserAvatar(size: Dp) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.primary)
    val accent = Color(palette.accent)
    Canvas(modifier = Modifier.fillMaxSize()) {
        drawCircle(
            brush = Brush.linearGradient(
                colors = listOf(primary, accent),
                start = Offset(0f, 0f),
                end = Offset(this.size.width, this.size.height),
            ),
            radius = this.size.minDimension / 2f,
        )
        // 头
        drawCircle(
            color = Color.White.copy(alpha = 0.92f),
            radius = this.size.minDimension * 0.17f,
            center = Offset(this.size.width / 2f, this.size.height * 0.37f),
        )
        // 肩
        drawArc(
            color = Color.White.copy(alpha = 0.92f),
            startAngle = 180f,
            sweepAngle = 180f,
            useCenter = true,
            topLeft = Offset(this.size.width * 0.20f, this.size.height * 0.60f),
            size = Size(this.size.width * 0.60f, this.size.height * 0.52f),
        )
    }
}

/** 顶部/迷你条用的圆形头像框（带描边） */
@Composable
internal fun AvatarRing(size: Dp, content: @Composable () -> Unit) {
    val palette = LocalCatClawPalette.current
    Box(
        modifier = Modifier
            .size(size)
            .clip(CircleShape)
            .background(Color(palette.textPrimary).copy(alpha = 0.06f))
            .border(1.dp, Color(palette.textPrimary).copy(alpha = 0.14f), CircleShape),
    ) { content() }
}

/** 小圆点：Yuki 在线状态 */
@Composable
internal fun OnlineDot(size: Dp = 6.dp) {
    val palette = LocalCatClawPalette.current
    // 强调色在浅色卡面上做文字/图形色要先过判据；这里画的是状态点，也走同一判据
    val dotColor = Color(badgeTintOn(palette, palette.accent))
    Canvas(modifier = Modifier.size(size)) {
        drawCircle(color = dotColor)
        drawCircle(
            color = dotColor.copy(alpha = 0.25f),
            radius = this.size.minDimension,
            style = Stroke(width = this.size.minDimension * 0.55f),
        )
    }
}
