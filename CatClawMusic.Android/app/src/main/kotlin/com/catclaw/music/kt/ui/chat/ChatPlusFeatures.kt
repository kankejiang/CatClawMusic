package com.catclaw.music.kt.ui.chat

import android.content.Context
import android.graphics.BitmapFactory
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
import com.catclaw.music.kt.ui.chat.voice.CallSpeechCapture
import com.catclaw.music.kt.ui.chat.voice.VoiceInputController
import com.catclaw.music.kt.ui.chat.voice.VoiceTextChunker
import com.catclaw.music.kt.ui.FloatingBallFace
import com.catclaw.music.kt.ui.chat.voice.VoiceTts
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.catClawBackground
import com.catclaw.music.kt.ui.theme.highlightOnGlassCard
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.channels.Channel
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

internal enum class VoiceCallPhase { CONNECTING, LISTENING, HEARING, THINKING, SPEAKING, FAILED }

internal data class VoiceCallState(
    val phase: VoiceCallPhase = VoiceCallPhase.CONNECTING,
    val transcript: String = "",
    val reply: String = "",
    val level: Float = 0f,
    val error: String = "",
)

/**
 * 语音通话：离线 ASR → 当前聊天会话 → Edge 在线 TTS→ 再听。
 *
 * 识别走本机 sherpa-onnx；合成走免费的 Edge 在线语音，不依赖系统 TTS 引擎。
 * 因为这个类的回调可能跨线程，状态回调统一投到 [scope]（主线程）再更新 UI。
 */
internal class VoiceCallSession(
    private val capture: CallSpeechCapture,
    private val ttsEngine: VoiceTts,
    private val greeting: String,
    private val scope: CoroutineScope,
    private val sendAndStream: suspend (text: String, onDelta: (String) -> Unit) -> String,
    private val onState: (VoiceCallState) -> Unit,
) {
    private var active = false
    private var generation = 0
    private var currentTranscript = ""
    private var turnJob: Job? = null
    private var ttsJob: Job? = null
    private var hearing = false

    private val captureListener = object : CallSpeechCapture.Listener {
        override fun onSpeechStart(overPlayback: Boolean) {
            if (!active) return
            // 用户开口即视为接过话轮：停掉当前生成/TTS，继续录这一句。
            interruptCurrentTurn()
            hearing = true
            currentTranscript = ""
            onState(VoiceCallState(phase = VoiceCallPhase.HEARING))
        }

        override fun onPartial(text: String) {
            if (!active) return
            hearing = true
            currentTranscript = text
            onState(VoiceCallState(phase = VoiceCallPhase.HEARING, transcript = text))
        }

        override fun onLevel(level: Float) {
            if (!active || !hearing) return
            onState(VoiceCallState(phase = VoiceCallPhase.HEARING, transcript = currentTranscript, level = level))
        }

        override fun onUtterance(text: String, durationMs: Int) {
            if (!active) return
            hearing = false
            if (durationMs < MIN_UTTERANCE_MS || text.isBlank()) {
                if (generation == 0 || turnJob?.isActive != true) {
                    onState(VoiceCallState(phase = VoiceCallPhase.LISTENING, transcript = ""))
                }
                return
            }
            currentTranscript = text
            startTurn(text)
        }

        override fun onError(message: String) = fail(message)
    }

    fun start() {
        if (active) return
        active = true
        val mine = ++generation
        onState(VoiceCallState(phase = VoiceCallPhase.CONNECTING))
        scope.launch {
            val prepared = capture.prepare()
            if (prepared.isFailure) {
                fail(prepared.exceptionOrNull()?.message ?: "语音识别模型不可用")
                return@launch
            }
            if (!capture.start(captureListener)) {
                fail("麦克风不可用")
                return@launch
            }
            if (mine != generation || !active) return@launch
            if (greeting.isNotBlank()) {
                onState(VoiceCallState(phase = VoiceCallPhase.SPEAKING, reply = greeting))
                capture.setPlaying(true)
                FloatingBallFace.announce()
                val result = ttsEngine.speak(greeting)
                capture.setPlaying(false)
                if (mine != generation || !active) return@launch
                if (result.isFailure) {
                    fail(result.exceptionOrNull()?.message ?: "语音播报失败")
                    return@launch
                }
            }
            if (mine == generation) onState(VoiceCallState(phase = VoiceCallPhase.LISTENING))
        }
    }

    private fun startTurn(text: String) {
        val mine = ++generation
        turnJob?.cancel()
        ttsJob?.cancel()
        turnJob = null
        ttsJob = null
        capture.setPlaying(false)
        ttsEngine.stop()
        hearing = false
        currentTranscript = text
        onState(VoiceCallState(phase = VoiceCallPhase.THINKING, transcript = text))

        val channel = Channel<String>(Channel.UNLIMITED)
        val chunker = VoiceTextChunker()
        val fullReply = StringBuilder()
        var speakingStarted = false

        ttsJob = scope.launch {
            for (chunk in channel) {
                if (!active || mine != generation) break
                if (!speakingStarted) {
                    speakingStarted = true
                    capture.setPlaying(true)
                    onState(VoiceCallState(phase = VoiceCallPhase.SPEAKING, transcript = text, reply = fullReply.toString()))
                }
                FloatingBallFace.announce()
                val result = ttsEngine.speak(chunk)
                if (result.isFailure) {
                    if (mine == generation) fail(result.exceptionOrNull()?.message ?: "语音播报失败")
                    break
                }
            }
            capture.setPlaying(false)
        }

        turnJob = scope.launch {
            val sendResult = runCatching {
                sendAndStream(text) { delta ->
                    if (!active || mine != generation) return@sendAndStream
                    val chunks = synchronized(chunker) { chunker.append(delta) }
                    synchronized(fullReply) { fullReply.append(delta) }
                    for (chunk in chunks) {
                        val spoken = chunk.spokenText()
                        if (spoken.isNotBlank()) channel.trySend(spoken)
                    }
                }
            }
            if (!active || mine != generation) {
                channel.close()
                ttsJob?.cancel()
                ttsJob = null
                return@launch
            }
            val failure = sendResult.exceptionOrNull()
            if (failure != null) {
                channel.close()
                ttsJob?.join()
                ttsJob = null
                capture.setPlaying(false)
                if (mine == generation) fail(failure.message ?: "回复失败")
                return@launch
            }

            val finalReply = sendResult.getOrThrow()
            val streamed = synchronized(fullReply) { fullReply.toString() }
            val remainder = when {
                finalReply.isBlank() -> ""
                streamed.isBlank() -> finalReply
                finalReply.startsWith(streamed) -> finalReply.substring(streamed.length)
                else -> ""
            }
            if (remainder.isNotBlank()) {
                val rest = synchronized(chunker) { chunker.append(remainder) }
                for (chunk in rest) {
                    val spoken = chunk.spokenText()
                    if (spoken.isNotBlank()) channel.trySend(spoken)
                }
            }
            val tail = synchronized(chunker) { chunker.flush() }.spokenText()
            if (tail.isNotBlank()) channel.trySend(tail)
            channel.close()
            ttsJob?.join()
            ttsJob = null
            capture.setPlaying(false)
            if (active && mine == generation) {
                onState(VoiceCallState(phase = VoiceCallPhase.LISTENING, transcript = ""))
            }
        }
    }

    /** 用户插话/点「打断」：停生成和朗读，但不停持续麦克风；当前这句会在 gate 收尾后发出去。 */
    fun interrupt() {
        if (!active) return
        interruptCurrentTurn()
        onState(VoiceCallState(phase = VoiceCallPhase.HEARING, transcript = currentTranscript))
    }

    private fun interruptCurrentTurn() {
        generation++
        hearing = false
        turnJob?.cancel()
        ttsJob?.cancel()
        turnJob = null
        ttsJob = null
        capture.setPlaying(false)
        ttsEngine.stop()
    }

    private fun fail(message: String) {
        if (!active) return
        active = false
        generation++
        hearing = false
        turnJob?.cancel()
        ttsJob?.cancel()
        turnJob = null
        ttsJob = null
        capture.stop()
        ttsEngine.stop()
        onState(VoiceCallState(phase = VoiceCallPhase.FAILED, error = message))
    }

    fun close() {
        active = false
        generation++
        turnJob?.cancel()
        ttsJob?.cancel()
        turnJob = null
        ttsJob = null
        capture.stop()
        capture.release()
        ttsEngine.stop()
    }

    private companion object {
        const val MIN_UTTERANCE_MS = 350
    }
}

/** 去掉 Markdown 标记和表情，避免 TTS 念出符号；长回复只播报开头。 */
internal fun String.spokenText(): String = replace(Regex("```[\\s\\S]*?```"), " ")
    .replace(Regex("!?\\[([^]]*)]\\([^)]*\\)"), "$1")
    .replace(Regex("[#>*_`~]"), " ")
    .replace(Regex("\\s+"), " ")
    .trim()
    .take(600)

@Composable
internal fun VoiceCallOverlay(
    state: VoiceCallState,
    onHangUp: () -> Unit,
    onInterrupt: (() -> Unit)? = null,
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
                    VoiceCallPhase.HEARING -> stringResource(R.string.chat_call_hearing)
                    VoiceCallPhase.THINKING -> stringResource(R.string.chat_call_thinking)
                    VoiceCallPhase.SPEAKING -> stringResource(R.string.chat_call_speaking)
                    VoiceCallPhase.FAILED -> stringResource(R.string.chat_call_failed, state.error)
                },
                fontSize = 13.sp,
                color = if (state.phase == VoiceCallPhase.FAILED) Color(0xFFEFB0A7) else sub,
                textAlign = androidx.compose.ui.text.style.TextAlign.Center,
            )
            if (state.phase == VoiceCallPhase.HEARING) {
                Box(
                    modifier = Modifier
                        .width(160.dp)
                        .height(3.dp)
                        .clip(RoundedCornerShape(2.dp))
                        .background(ink.copy(alpha = 0.12f)),
                ) {
                    Box(
                        modifier = Modifier
                            .fillMaxWidth(state.level.coerceIn(0f, 1f))
                            .height(3.dp)
                            .clip(RoundedCornerShape(2.dp))
                            .background(Color(palette.primaryLight).copy(alpha = 0.85f)),
                    )
                }
            }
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
            if (onInterrupt != null &&
                (state.phase == VoiceCallPhase.SPEAKING || state.phase == VoiceCallPhase.THINKING)
            ) {
                Box(
                    modifier = Modifier
                        .clip(RoundedCornerShape(14.dp))
                        .background(ink.copy(alpha = 0.08f))
                        .border(1.dp, ink.copy(alpha = 0.16f), RoundedCornerShape(14.dp))
                        .clickable(onClick = onInterrupt)
                        .padding(horizontal = 16.dp, vertical = 9.dp),
                ) {
                    Text(
                        text = stringResource(R.string.chat_call_interrupt),
                        fontSize = 12.sp,
                        color = ink,
                    )
                }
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
