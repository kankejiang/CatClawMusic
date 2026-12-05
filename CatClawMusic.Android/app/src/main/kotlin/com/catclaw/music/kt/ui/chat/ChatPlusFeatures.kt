package com.catclaw.music.kt.ui.chat

import android.content.Context
import android.graphics.BitmapFactory
import android.speech.tts.TextToSpeech
import android.speech.tts.UtteranceProgressListener
import android.util.Base64
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.catclaw.music.kt.R
import com.catclaw.music.kt.core.ai.ChatAttachment
import com.catclaw.music.kt.core.ai.ChatAttachmentKind
import com.catclaw.music.kt.core.ai.ToolApprovalRequest
import com.catclaw.music.kt.ui.chat.voice.VoiceInputController
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.catClawBackground
import com.catclaw.music.kt.ui.theme.highlightOnGlassCard
import java.util.Locale
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** 附件预览：输入栏上方可删除，消息气泡里只读。 */
@Composable
internal fun ChatAttachments(
    attachments: List<ChatAttachment>,
    onRemove: ((ChatAttachment) -> Unit)? = null,
    modifier: Modifier = Modifier,
) {
    if (attachments.isEmpty()) return
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    Row(
        modifier = modifier
            .fillMaxWidth()
            .horizontalScroll(rememberScrollState()),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        attachments.forEach { attachment ->
            if (attachment.kind == ChatAttachmentKind.IMAGE) {
                val bitmap = rememberDataUrlBitmap(attachment.dataUrl)
                Box(
                    modifier = Modifier
                        .size(if (onRemove == null) 168.dp else 72.dp)
                        .clip(RoundedCornerShape(14.dp))
                        .background(ink.copy(alpha = 0.08f))
                        .border(1.dp, ink.copy(alpha = 0.12f), RoundedCornerShape(14.dp)),
                    contentAlignment = Alignment.BottomEnd,
                ) {
                    bitmap?.let {
                        Image(
                            bitmap = it,
                            contentDescription = attachment.name,
                            contentScale = ContentScale.Crop,
                            modifier = Modifier.fillMaxSize(),
                        )
                    }
                    if (onRemove != null) {
                        Box(
                            modifier = Modifier
                                .padding(4.dp)
                                .size(22.dp)
                                .clip(CircleShape)
                                .background(Color.Black.copy(alpha = 0.62f))
                                .clickable { onRemove(attachment) },
                            contentAlignment = Alignment.Center,
                        ) {
                            Icon(
                                painter = painterResource(R.drawable.ic_close),
                                contentDescription = stringResource(R.string.chat_attachment_remove),
                                tint = Color.White,
                                modifier = Modifier.size(12.dp),
                            )
                        }
                    }
                }
            } else {
                Row(
                    modifier = Modifier
                        .width(176.dp)
                        .height(52.dp)
                        .clip(RoundedCornerShape(14.dp))
                        .background(ink.copy(alpha = 0.07f))
                        .border(1.dp, ink.copy(alpha = 0.12f), RoundedCornerShape(14.dp))
                        .padding(horizontal = 11.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Icon(
                        painter = painterResource(R.drawable.ic_nav_folder),
                        contentDescription = null,
                        tint = Color(palette.primary),
                        modifier = Modifier.size(18.dp),
                    )
                    Spacer(Modifier.width(8.dp))
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            text = attachment.name,
                            fontSize = 11.5.sp,
                            fontWeight = FontWeight.Medium,
                            color = ink,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                        Text(
                            text = formatBytes(attachment.sizeBytes),
                            fontSize = 9.5.sp,
                            color = Color(palette.textSecondary),
                        )
                    }
                    if (onRemove != null) {
                        Icon(
                            painter = painterResource(R.drawable.ic_close),
                            contentDescription = stringResource(R.string.chat_attachment_remove),
                            tint = Color(palette.textSecondary),
                            modifier = Modifier
                                .size(22.dp)
                                .clip(CircleShape)
                                .clickable { onRemove(attachment) }
                                .padding(5.dp),
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun rememberDataUrlBitmap(dataUrl: String?): ImageBitmap? {
    val bitmap by produceState<ImageBitmap?>(initialValue = null, key1 = dataUrl) {
        value = withContext(Dispatchers.Default) {
            val encoded = dataUrl?.substringAfter(',', "")?.takeIf { it.isNotBlank() } ?: return@withContext null
            runCatching {
                val bytes = Base64.decode(encoded, Base64.DEFAULT)
                BitmapFactory.decodeByteArray(bytes, 0, bytes.size)?.asImageBitmap()
            }.getOrNull()
        }
    }
    return bitmap
}

private fun formatBytes(bytes: Long): String = when {
    bytes >= 1024 * 1024 -> "%.1f MB".format(bytes / (1024f * 1024f))
    bytes >= 1024 -> "%.1f KB".format(bytes / 1024f)
    else -> "$bytes B"
}

/** 图片生成面板：输入描述后直接调用当前服务的 images/generations。 */
@Composable
internal fun GenerateImageSheet(
    busy: Boolean,
    onGenerate: (String) -> Unit,
    onDismiss: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val sub = Color(palette.textSecondary)
    var prompt by remember { androidx.compose.runtime.mutableStateOf("") }
    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black.copy(alpha = 0.42f))
            .clickable(onClickLabel = stringResource(R.string.chat_back), onClick = onDismiss),
        contentAlignment = Alignment.BottomCenter,
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .navigationBarsPadding()
                .padding(12.dp)
                .clip(RoundedCornerShape(26.dp))
                .background(Color(palette.backgroundStops.last().argb).copy(alpha = 0.98f))
                .border(1.dp, ink.copy(alpha = 0.14f), RoundedCornerShape(26.dp))
                .clickable(enabled = false) {}
                .padding(18.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Text(stringResource(R.string.chat_generate_title), fontSize = 17.sp, fontWeight = FontWeight.Bold, color = ink)
            Text(stringResource(R.string.chat_generate_desc), fontSize = 12.sp, lineHeight = 18.sp, color = sub)
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .height(104.dp)
                    .clip(RoundedCornerShape(16.dp))
                    .background(ink.copy(alpha = 0.06f))
                    .border(1.dp, ink.copy(alpha = 0.12f), RoundedCornerShape(16.dp))
                    .padding(13.dp),
            ) {
                BasicTextField(
                    value = prompt,
                    onValueChange = { prompt = it },
                    enabled = !busy,
                    textStyle = TextStyle(color = ink, fontSize = 14.sp, lineHeight = 20.sp),
                    modifier = Modifier.fillMaxSize(),
                    decorationBox = { inner ->
                        if (prompt.isEmpty()) {
                            Text(stringResource(R.string.chat_generate_hint), fontSize = 14.sp, color = sub)
                        }
                        inner()
                    },
                )
            }
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .height(46.dp)
                    .clip(RoundedCornerShape(15.dp))
                    .background(Color(palette.primary).copy(alpha = if (busy || prompt.isBlank()) 0.35f else 0.92f))
                    .clickable(enabled = !busy && prompt.isNotBlank()) { onGenerate(prompt.trim()) },
                contentAlignment = Alignment.Center,
            ) {
                if (busy) {
                    CircularProgressIndicator(
                        strokeWidth = 2.dp,
                        color = Color(palette.textPrimary),
                        modifier = Modifier.size(18.dp),
                    )
                } else {
                    Text(
                        text = stringResource(R.string.chat_generate_action),
                        fontSize = 13.5.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = Color(palette.textPrimary),
                    )
                }
            }
        }
    }
}

/** 写操作确认：只有批准后 Agent 才会真正执行对应工具。 */
@Composable
internal fun ToolApprovalSheet(
    request: ToolApprovalRequest,
    onApprove: () -> Unit,
    onDeny: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val sub = Color(palette.textSecondary)
    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black.copy(alpha = 0.48f)),
        contentAlignment = Alignment.BottomCenter,
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .navigationBarsPadding()
                .padding(12.dp)
                .clip(RoundedCornerShape(26.dp))
                .background(Color(palette.backgroundStops.last().argb).copy(alpha = 0.98f))
                .border(1.dp, ink.copy(alpha = 0.14f), RoundedCornerShape(26.dp))
                .padding(18.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            Text(stringResource(R.string.chat_approval_title), fontSize = 17.sp, fontWeight = FontWeight.Bold, color = ink)
            Text(request.description, fontSize = 12.5.sp, lineHeight = 18.sp, color = sub)
            Text(request.toolName, fontSize = 12.sp, fontWeight = FontWeight.SemiBold, color = Color(highlightOnGlassCard(palette)))
            Text(
                text = request.arguments.ifBlank { "{}" },
                fontSize = 11.sp,
                lineHeight = 16.sp,
                color = sub,
                maxLines = 6,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(12.dp))
                    .background(ink.copy(alpha = 0.06f))
                    .padding(10.dp),
            )
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                Box(
                    modifier = Modifier
                        .weight(1f)
                        .height(44.dp)
                        .clip(RoundedCornerShape(14.dp))
                        .background(ink.copy(alpha = 0.08f))
                        .clickable(onClick = onDeny),
                    contentAlignment = Alignment.Center,
                ) {
                    Text(stringResource(R.string.chat_approval_deny), fontSize = 13.sp, color = ink)
                }
                Box(
                    modifier = Modifier
                        .weight(1f)
                        .height(44.dp)
                        .clip(RoundedCornerShape(14.dp))
                        .background(Color(palette.primary).copy(alpha = 0.9f))
                        .clickable(onClick = onApprove),
                    contentAlignment = Alignment.Center,
                ) {
                    Text(stringResource(R.string.chat_approval_allow), fontSize = 13.sp, fontWeight = FontWeight.SemiBold, color = ink)
                }
            }
        }
    }
}

internal enum class VoiceCallPhase { CONNECTING, LISTENING, THINKING, SPEAKING, FAILED }

internal data class VoiceCallState(
    val phase: VoiceCallPhase = VoiceCallPhase.CONNECTING,
    val transcript: String = "",
    val reply: String = "",
    val level: Float = 0f,
    val error: String = "",
)

/**
 * 语音通话：离线 ASR → 当前聊天会话 → 系统 TTS → 再听。
 * 识别与合成都在本机/系统能力内，聊天请求仍走用户配置的模型。
 */
internal class VoiceCallSession(
    context: Context,
    private val voiceController: VoiceInputController,
    private val scope: CoroutineScope,
    private val sendAndAwait: suspend (String) -> String,
    private val onState: (VoiceCallState) -> Unit,
) {
    private val appContext = context.applicationContext
    private var active = false
    private var tts: TextToSpeech? = null
    private var ttsReady = false

    fun start() {
        if (active) return
        active = true
        onState(VoiceCallState(phase = VoiceCallPhase.CONNECTING))
        tts = TextToSpeech(appContext) { status ->
            ttsReady = status == TextToSpeech.SUCCESS
            if (!ttsReady) {
                fail("系统语音合成不可用")
                return@TextToSpeech
            }
            tts?.language = Locale.SIMPLIFIED_CHINESE
            tts?.setOnUtteranceProgressListener(object : UtteranceProgressListener() {
                override fun onStart(utteranceId: String?) {
                    onState(VoiceCallState(phase = VoiceCallPhase.SPEAKING, reply = currentReply))
                }

                override fun onDone(utteranceId: String?) {
                    if (active) scope.launch { delay(350); listen() }
                }

                @Deprecated("Deprecated in Java")
                override fun onError(utteranceId: String?) = fail("语音播报失败")
                override fun onError(utteranceId: String?, errorCode: Int) = fail("语音播报失败")
            })
            scope.launch { prepareAndListen() }
        }
    }

    private var currentReply = ""

    private suspend fun prepareAndListen() {
        val prepared = voiceController.prepare()
        if (prepared.isFailure) {
            fail(prepared.exceptionOrNull()?.message.orEmpty().ifBlank { "语音模型不可用" })
            return
        }
        listen()
    }

    private fun listen() {
        if (!active) return
        onState(VoiceCallState(phase = VoiceCallPhase.LISTENING))
        voiceController.start(
            onPartial = {
                currentTranscript = it
                onState(VoiceCallState(phase = VoiceCallPhase.LISTENING, transcript = it))
            },
            onVolume = { level ->
                onState(VoiceCallState(phase = VoiceCallPhase.LISTENING, transcript = currentTranscript, level = level))
            },
            onFinished = { text ->
                if (!active) return@start
                if (text.isBlank()) {
                    scope.launch { delay(250); listen() }
                } else {
                    scope.launch { ask(text) }
                }
            },
            onError = { message -> fail(message) },
        )
    }

    private var currentTranscript = ""

    private suspend fun ask(text: String) {
        currentTranscript = text
        onState(VoiceCallState(phase = VoiceCallPhase.THINKING, transcript = text))
        val reply = runCatching { sendAndAwait(text) }.getOrElse { "出错了喵：${it.message.orEmpty()}" }
        if (!active) return
        currentReply = reply
        val spoken = reply.spokenText()
        if (spoken.isBlank()) {
            delay(250)
            listen()
        } else {
            tts?.speak(spoken, TextToSpeech.QUEUE_FLUSH, null, UTTERANCE_ID)
        }
    }

    private fun fail(message: String) {
        if (!active) return
        active = false
        voiceController.cancel()
        tts?.stop()
        onState(VoiceCallState(phase = VoiceCallPhase.FAILED, error = message))
    }

    fun close() {
        active = false
        voiceController.cancel()
        tts?.stop()
        tts?.shutdown()
        tts = null
    }

    private companion object {
        const val UTTERANCE_ID = "yuki-voice-call"
    }
}

/** 去掉 Markdown 标记和表情，避免 TTS 念出符号；长回复只播报开头。 */
private fun String.spokenText(): String = replace(Regex("```[\\s\\S]*?```"), " ")
    .replace(Regex("!?\\[([^]]*)]\\([^)]*\\)"), "$1")
    .replace(Regex("[#>*_`~]"), " ")
    .replace(Regex("\\s+"), " ")
    .trim()
    .take(600)

@Composable
internal fun VoiceCallOverlay(
    state: VoiceCallState,
    onHangUp: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val sub = Color(palette.textSecondary)
    Box(
        modifier = Modifier
            .fillMaxSize()
            .catClawBackground(),
        contentAlignment = Alignment.Center,
    ) {
        Column(
            modifier = Modifier.fillMaxWidth().padding(horizontal = 28.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(18.dp),
        ) {
            YukiAvatar(size = 112.dp, ring = true)
            Text("Yuki", fontSize = 24.sp, fontWeight = FontWeight.Bold, color = ink)
            Text(
                text = when (state.phase) {
                    VoiceCallPhase.CONNECTING -> stringResource(R.string.chat_call_connecting)
                    VoiceCallPhase.LISTENING -> stringResource(R.string.chat_call_listening)
                    VoiceCallPhase.THINKING -> stringResource(R.string.chat_call_thinking)
                    VoiceCallPhase.SPEAKING -> stringResource(R.string.chat_call_speaking)
                    VoiceCallPhase.FAILED -> stringResource(R.string.chat_call_failed, state.error)
                },
                fontSize = 13.sp,
                color = if (state.phase == VoiceCallPhase.FAILED) Color(0xFFEFB0A7) else sub,
                textAlign = androidx.compose.ui.text.style.TextAlign.Center,
            )
            if (state.transcript.isNotBlank()) {
                Text(
                    text = state.transcript,
                    fontSize = 17.sp,
                    lineHeight = 25.sp,
                    color = ink,
                    textAlign = androidx.compose.ui.text.style.TextAlign.Center,
                    maxLines = 4,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            if (state.reply.isNotBlank() && state.phase == VoiceCallPhase.SPEAKING) {
                Text(
                    text = state.reply,
                    fontSize = 12.sp,
                    lineHeight = 18.sp,
                    color = sub,
                    textAlign = androidx.compose.ui.text.style.TextAlign.Center,
                    maxLines = 5,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            Spacer(Modifier.height(10.dp))
            Box(
                modifier = Modifier
                    .size(68.dp)
                    .clip(CircleShape)
                    .background(Color(0xFFE5484D).copy(alpha = 0.92f))
                    .clickable(onClickLabel = stringResource(R.string.chat_call_hangup), onClick = onHangUp),
                contentAlignment = Alignment.Center,
            ) {
                Icon(
                    painter = painterResource(R.drawable.ic_call),
                    contentDescription = stringResource(R.string.chat_call_hangup),
                    tint = Color.White,
                    modifier = Modifier.size(28.dp),
                )
            }
        }
    }
}
