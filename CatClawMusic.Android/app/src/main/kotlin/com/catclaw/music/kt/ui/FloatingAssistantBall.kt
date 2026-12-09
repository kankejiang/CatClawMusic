package com.catclaw.music.kt.ui

import android.Manifest
import android.content.pm.PackageManager
import android.graphics.ImageDecoder
import android.graphics.drawable.AnimatedImageDrawable
import android.widget.ImageView
import android.widget.Toast
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.core.Spring
import androidx.compose.animation.core.animate
import androidx.compose.animation.core.spring
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.content.ContextCompat
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.music.kt.R
import com.catclaw.music.kt.data.lyrics.OverlayPermission
import com.catclaw.music.kt.ui.playback.PlayingViewModel
import com.catclaw.music.kt.ui.chat.ChatViewModel
import com.catclaw.music.kt.ui.chat.voice.EdgeTtsEngine
import com.catclaw.music.kt.ui.chat.voice.SystemTtsEngine
import com.catclaw.music.kt.ui.chat.voice.TtsEngineKind
import com.catclaw.music.kt.ui.chat.voice.TtsSettingsViewModel
import com.catclaw.music.kt.ui.chat.voice.VoiceInputController
import com.catclaw.music.kt.ui.chat.voice.VoiceModelManager
import com.catclaw.music.kt.ui.chat.voice.VoiceTts
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import kotlin.math.abs
import kotlin.math.roundToInt
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/**
 * 全 app 悬浮球。单击打开聊天；长按直接在全屏遮罩里说话；松手发送。
 * 这是应用内悬浮层，不是覆盖其他 App 的系统悬浮窗。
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

private enum class HoldChoice { SEND, CANCEL, EDIT }
private enum class HoldAction { NONE, SEND, EDIT, CANCEL }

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

@Composable
internal fun FloatingAssistantBallHost(
    chatViewModel: ChatViewModel,
    voiceModelManager: VoiceModelManager,
    onOpenChat: () -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val haptics = LocalHapticFeedback.current
    val ttsSettings: TtsSettingsViewModel = hiltViewModel()
    val ttsKind by ttsSettings.engine.collectAsStateWithLifecycle()
    val edgeTts = remember { EdgeTtsEngine(context) }
    val systemTts = remember { SystemTtsEngine(context) }
    val tts: VoiceTts = if (ttsKind == TtsEngineKind.SYSTEM) systemTts else edgeTts
    val voiceController = remember { VoiceInputController(voiceModelManager) }
    val playingViewModel: PlayingViewModel = hiltViewModel()
    val playState by playingViewModel.state.collectAsStateWithLifecycle()
    val permissionLauncher = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        Toast.makeText(
            context,
            if (granted) "麦克风已授权，再长按一次开始说话" else "没有麦克风权限，无法语音输入",
            Toast.LENGTH_SHORT,
        ).show()
    }

    LaunchedEffect(Unit) { FloatingBallPreferences.attach(context) }
    val ballEnabled by FloatingBallPreferences.enabled.collectAsStateWithLifecycle()
    val positionRevision by FloatingBallPreferences.positionRevision.collectAsStateWithLifecycle()

    var area by remember { mutableStateOf(IntSize.Zero) }
    var position by remember { mutableStateOf<Offset?>(null) }
    var pressing by remember { mutableStateOf(false) }
    var dragging by remember { mutableStateOf(false) }
    var holdOpen by remember { mutableStateOf(false) }
    var editMode by remember { mutableStateOf(false) }
    var choice by remember { mutableStateOf(HoldChoice.SEND) }
    var transcript by remember { mutableStateOf("") }
    var status by remember { mutableStateOf("正在听你说…") }
    var pendingAction by remember { mutableStateOf(HoldAction.NONE) }
    var voiceActive by remember { mutableStateOf(false) }
    var face by remember { mutableStateOf(EvaState.IDLE_RIGHT) }
    var speaking by remember { mutableStateOf(false) }
    val focusRequester = remember { FocusRequester() }
    val keyboard = LocalSoftwareKeyboardController.current

    DisposableEffect(Unit) {
        onDispose {
            voiceController.release()
            edgeTts.release()
            systemTts.release()
        }
    }
    LaunchedEffect(Unit) {
        if (voiceModelManager.state.value.isReady) voiceController.prepare()
    }

    val density = LocalDensity.current
    val ballSizePx = with(density) { StickerSize.toPx() }
    val marginPx = with(density) { 10.dp.toPx() }

    fun clamp(value: Offset, size: IntSize): Offset {
        if (size == IntSize.Zero) return value
        val maxX = (size.width - ballSizePx - marginPx).coerceAtLeast(marginPx)
        val maxY = (size.height - ballSizePx - marginPx).coerceAtLeast(marginPx)
        return Offset(value.x.coerceIn(marginPx, maxX), value.y.coerceIn(marginPx, maxY))
    }

    /** 应用内和应用外共用同一份位置比例，退出/回到 App 不会换到另一边。 */
    fun savedPosition(size: IntSize): Offset {
        val maxX = (size.width - ballSizePx - marginPx).coerceAtLeast(marginPx)
        val maxY = (size.height - ballSizePx - marginPx).coerceAtLeast(marginPx)
        val saved = FloatingBallPreferences.systemPosition(context)
        return saved?.let {
            Offset(
                marginPx + it.first * (maxX - marginPx),
                marginPx + it.second * (maxY - marginPx),
            )
        } ?: Offset(maxX, size.height * 0.68f)
    }

    fun persistPosition(value: Offset) {
        if (area == IntSize.Zero) return
        val maxX = (area.width - ballSizePx - marginPx).coerceAtLeast(marginPx)
        val maxY = (area.height - ballSizePx - marginPx).coerceAtLeast(marginPx)
        val xRatio = if (maxX > marginPx) (value.x - marginPx) / (maxX - marginPx) else 0f
        val yRatio = if (maxY > marginPx) (value.y - marginPx) / (maxY - marginPx) else 0f
        FloatingBallPreferences.saveSystemPosition(context, xRatio, yRatio)
    }

    fun ballOnLeft(): Boolean {
        val current = position ?: return false
        if (area.width <= 0) return false
        return current.x + ballSizePx / 2f < area.width / 2f
    }

    fun sideIdle(): EvaState = if (ballOnLeft()) EvaState.IDLE_LEFT else EvaState.IDLE_RIGHT
    fun sideListen(): EvaState = if (ballOnLeft()) EvaState.LISTEN_LEFT else EvaState.LISTEN_RIGHT
    fun sideClick(): EvaState = if (ballOnLeft()) EvaState.CLICK_LEFT else EvaState.CLICK_RIGHT
    fun baseFace(): EvaState = when {
        speaking -> EvaState.SPEAKING
        playState.isPlaying -> EvaState.MUSIC
        else -> sideIdle()
    }

    LaunchedEffect(position?.x, area.width, playState.isPlaying, speaking, holdOpen, FloatingAssistantLauncher.chatOpen, face) {
        if (!holdOpen && !FloatingAssistantLauncher.chatOpen && face in setOf(EvaState.IDLE_LEFT, EvaState.IDLE_RIGHT, EvaState.MUSIC)) {
            val next = baseFace()
            if (next != face) face = next
        }
    }

    fun closeHold() {
        if (voiceActive) voiceController.cancel()
        holdOpen = false
        editMode = false
        transcript = ""
        choice = HoldChoice.SEND
        pendingAction = HoldAction.NONE
        voiceActive = false
        speaking = false
        keyboard?.hide()
        face = baseFace()
    }

    fun sendMessage(text: String) {
        val clean = text.trim()
        if (clean.isEmpty()) {
            Toast.makeText(context, "没有听清，再说一次吧", Toast.LENGTH_SHORT).show()
            face = baseFace()
            return
        }
        face = EvaState.THINKING
        scope.launch {
            val reply = runCatching {
                chatViewModel.sendAndStream(clean) {}
            }.getOrElse { "发送失败：${it.message.orEmpty()}" }
            Toast.makeText(context, reply.take(80), Toast.LENGTH_SHORT).show()
            if (reply.isNotBlank()) {
                speaking = true
                face = EvaState.SPEAKING
                launch {
                    runCatching { tts.speak(reply) }
                    speaking = false
                    if (!holdOpen && !FloatingAssistantLauncher.chatOpen) {
                        face = EvaState.REPLYING
                        delay(1100)
                        if (!holdOpen && !FloatingAssistantLauncher.chatOpen) face = baseFace()
                    }
                }
            } else if (!holdOpen && !FloatingAssistantLauncher.chatOpen) {
                face = baseFace()
            }
        }
    }

    fun onVoiceFinished(finalText: String) {
        voiceActive = false
        if (pendingAction == HoldAction.NONE) {
            // sherpa 静音端点可能在手指松开前就到：先收下文字，等松手再发。
            if (finalText.isNotBlank()) transcript = finalText
            status = "已识别 · 松手发送"
            face = sideListen()
            return
        }
        if (pendingAction == HoldAction.EDIT) {
            if (finalText.isNotBlank()) transcript = finalText
            status = "编辑文字 · 点发送"
            face = baseFace()
            return
        }
        if (pendingAction == HoldAction.SEND) {
            val text = finalText.ifBlank { transcript }
            pendingAction = HoldAction.NONE
            sendMessage(text)
        }
    }

    fun beginHold() {
        if (!voiceModelManager.state.value.isReady) {
            Toast.makeText(context, "语音模型还没下载，请先在 AI 设置里下载", Toast.LENGTH_SHORT).show()
            return
        }
        if (ContextCompat.checkSelfPermission(context, Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            permissionLauncher.launch(Manifest.permission.RECORD_AUDIO)
            return
        }
        tts.stop()
        holdOpen = true
        editMode = false
        choice = HoldChoice.SEND
        transcript = ""
        status = "正在听你说…"
        pendingAction = HoldAction.NONE
        speaking = false
        face = sideListen()
        scope.launch {
            val prepared = voiceController.prepare()
            if (!holdOpen || editMode || pendingAction != HoldAction.NONE) return@launch
            if (prepared.isFailure) {
                status = prepared.exceptionOrNull()?.message.orEmpty().ifBlank { "语音识别不可用" }
                Toast.makeText(context, status, Toast.LENGTH_SHORT).show()
                holdOpen = false
                face = baseFace()
                return@launch
            }
            voiceActive = true
            voiceController.start(
                onPartial = { transcript = it },
                onVolume = {},
                onFinished = { finalText -> onVoiceFinished(finalText) },
                onError = { message ->
                    voiceActive = false
                    status = message
                    Toast.makeText(context, message, Toast.LENGTH_SHORT).show()
                    holdOpen = false
                    face = baseFace()
                },
            )
        }
    }

    fun finishHold() {
        if (!holdOpen) return
        val selected = choice
        if (selected == HoldChoice.CANCEL) {
            pendingAction = HoldAction.CANCEL
            voiceController.cancel()
            closeHold()
            Toast.makeText(context, "已取消", Toast.LENGTH_SHORT).show()
            return
        }
        if (selected == HoldChoice.EDIT) {
            pendingAction = HoldAction.EDIT
            voiceController.stop()
            editMode = true
            status = "编辑文字 · 点发送"
            face = baseFace()
            return
        }
        if (voiceActive) {
            pendingAction = HoldAction.SEND
            voiceController.stop()
            holdOpen = false
            editMode = false
            keyboard?.hide()
            face = EvaState.THINKING
        } else {
            // 端点已自动收尾，此时 stop 不会再有最终回调，直接发已识别文字。
            val text = transcript
            holdOpen = false
            editMode = false
            keyboard?.hide()
            sendMessage(text)
        }
    }

    fun sendEdited() {
        if (!editMode) return
        val text = transcript.trim()
        closeHold()
        sendMessage(text)
    }

    fun snapToEdge() {
        val current = position ?: return
        if (area.width <= 0) return
        val targetX = if (current.x + ballSizePx / 2f < area.width / 2f) {
            marginPx
        } else {
            area.width - ballSizePx - marginPx
        }
        persistPosition(Offset(targetX, current.y))
        if (abs(current.x - targetX) < 1f) return
        scope.launch {
            animate(
                initialValue = current.x,
                targetValue = targetX,
                animationSpec = spring(dampingRatio = 0.78f, stiffness = Spring.StiffnessMediumLow),
            ) { value, _ ->
                position = position?.copy(x = value)?.let { clamp(it, area) }
            }
        }
    }

    LaunchedEffect(positionRevision, area) {
        if (positionRevision == 0 || area == IntSize.Zero) return@LaunchedEffect
        if (pressing || dragging) return@LaunchedEffect
        position = clamp(savedPosition(area), area)
    }

    if (ballEnabled && !FloatingAssistantLauncher.chatOpen) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .onSizeChanged { size ->
                    area = size
                    position = position?.let { clamp(it, size) }
                        ?: savedPosition(size)
                },
        ) {
            val current = position
            if (current != null && !(holdOpen && editMode)) {
                FloatingStickerBall(
                    position = current,
                    area = area,
                    face = face,
                    pressing = pressing,
                    holdActive = holdOpen,
                    onDown = {
                        pressing = true
                        dragging = false
                    },
                    onDragTo = { target ->
                        position = clamp(target, area)
                    },
                    onDragEnd = { snapToEdge() },
                    onTap = {
                        scope.launch {
                            face = sideClick()
                            delay(280)
                            face = baseFace()
                            onOpenChat()
                        }
                    },
                    onCancelPress = {
                        pressing = false
                        dragging = false
                    },
                    onHoldStart = {
                        haptics.performHapticFeedback(HapticFeedbackType.LongPress)
                        if (OverlayPermission.granted(context)) {
                            // 应用内/外共用同一个半透明系统语音窗。
                            FloatingVoiceOverlay.show(context)
                        } else {
                            Toast.makeText(
                                context,
                                "语音悬浮窗需要「显示在其他应用上层」权限",
                                Toast.LENGTH_SHORT,
                            ).show()
                        }
                    },
                    onHoldChoice = { dx ->
                        choice = when {
                            dx <= -60f -> HoldChoice.CANCEL
                            dx >= 60f -> HoldChoice.EDIT
                            else -> HoldChoice.SEND
                        }
                    },
                    onHoldFinish = { finishHold() },
                )
            }
        }
    }

    if (holdOpen) {
        BackHandler { closeHold() }
        HoldOverlay(
            transcript = transcript,
            onTranscriptChange = { transcript = it },
            editMode = editMode,
            choice = choice,
            status = status,
            face = if (editMode) baseFace() else face,
            focusRequester = focusRequester,
            onCancel = {
                if (editMode) {
                    closeHold()
                } else {
                    choice = HoldChoice.CANCEL
                    finishHold()
                }
            },
            onSend = {
                if (editMode) sendEdited() else {
                    choice = HoldChoice.SEND
                    finishHold()
                }
            },
        )
        LaunchedEffect(editMode) {
            if (editMode) {
                delay(80)
                focusRequester.requestFocus()
                keyboard?.show()
            }
        }
    }
}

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

@Composable
private fun FloatingStickerBall(
    position: Offset,
    area: IntSize,
    face: EvaState,
    pressing: Boolean,
    holdActive: Boolean,
    onDown: () -> Unit,
    onDragTo: (Offset) -> Unit,
    onDragEnd: () -> Unit,
    onTap: () -> Unit,
    onCancelPress: () -> Unit,
    onHoldStart: () -> Unit,
    onHoldChoice: (Float) -> Unit,
    onHoldFinish: () -> Unit,
) {
    var dragging by remember { mutableStateOf(false) }
    var longPressed by remember { mutableStateOf(false) }
    var downAt by remember { mutableStateOf(Offset.Zero) }
    var dragStartPosition by remember { mutableStateOf(position) }
    var dragStartRoot by remember { mutableStateOf(Offset.Zero) }
    val holdActiveState = rememberUpdatedState(holdActive)
    val positionState = rememberUpdatedState(position)

    LaunchedEffect(pressing, dragging) {
        if (pressing && !dragging) {
            delay(550)
            if (pressing && !dragging) {
                longPressed = true
                onHoldStart()
            }
        }
    }

    Box(
        modifier = Modifier
            .offset { IntOffset(position.x.roundToInt(), position.y.roundToInt()) }
            .size(StickerSize)
            .alpha(if (holdActive) 0f else 1f)
            .graphicsLayer {
                scaleX = if (pressing) 0.90f else 1f
                scaleY = if (pressing) 0.90f else 1f
            }
            .semantics { contentDescription = "Yuki EVA 悬浮球，单击聊天，长按语音" }
            .pointerInput(area) {
                awaitEachGesture {
                    val down = awaitFirstDown(requireUnconsumed = false)
                    onDown()
                    downAt = down.position
                    dragStartPosition = positionState.value
                    dragStartRoot = positionState.value + down.position
                    dragging = false
                    longPressed = false
                    while (true) {
                        val event = awaitPointerEvent()
                        val change = event.changes.firstOrNull { it.id == down.id } ?: break
                        if (!change.pressed) {
                            val wasDragging = dragging
                            onCancelPress()
                            if (holdActiveState.value) {
                                onHoldFinish()
                            } else if (wasDragging) {
                                dragging = false
                                onDragEnd()
                            } else if (!longPressed) {
                                onTap()
                            }
                            break
                        }
                        if (holdActiveState.value) {
                            onHoldChoice(change.position.x - downAt.x)
                            change.consume()
                            continue
                        }
                        if (!dragging && !longPressed &&
                            (change.position - downAt).getDistance() > viewConfiguration.touchSlop
                        ) {
                            dragging = true
                        }
                        if (dragging) {
                            // 用「球当前偏移 + 手指在球内的局部坐标」还原手指的屏幕坐标。
                            // 不能用局部坐标增量：球一移动，同一屏幕点在球坐标系里的值会反向变化，导致乱飘。
                            val fingerRoot = positionState.value + change.position
                            onDragTo(dragStartPosition + (fingerRoot - dragStartRoot))
                            change.consume()
                        }
                    }
                }
            },
    ) {
        EvaSticker(state = face, size = StickerSize)
    }
}

@Composable
private fun HoldOverlay(
    transcript: String,
    onTranscriptChange: (String) -> Unit,
    editMode: Boolean,
    choice: HoldChoice,
    status: String,
    face: EvaState,
    focusRequester: FocusRequester,
    onCancel: () -> Unit,
    onSend: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val sub = Color(palette.textSecondary)
    val accent = Color(palette.primaryLight)
    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(
                Brush.verticalGradient(
                    listOf(Color(0xFF0B1220), Color(0xFF060B12)),
                ),
            ),
    ) {
        Column(Modifier.fillMaxSize()) {
            Column(Modifier.padding(start = 24.dp, end = 24.dp, top = 58.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Box(
                        Modifier
                            .size(6.dp)
                            .clip(CircleShape)
                            .background(if (editMode) accent else Color(0xFF8DE0A9)),
                    )
                    Spacer(Modifier.width(7.dp))
                    Text(
                        text = if (editMode) "编辑文字 · 不会自动发送" else "正在听 · 松手发送",
                        fontSize = 11.sp,
                        color = sub.copy(alpha = 0.75f),
                    )
                }
                Spacer(Modifier.height(24.dp))
                if (editMode) {
                    BasicTextField(
                        value = transcript,
                        onValueChange = onTranscriptChange,
                        textStyle = TextStyle(color = ink, fontSize = 25.sp, lineHeight = 38.sp, fontWeight = FontWeight.SemiBold),
                        cursorBrush = SolidColor(accent),
                        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Send),
                        keyboardActions = KeyboardActions(onSend = { onSend() }),
                        modifier = Modifier
                            .fillMaxWidth()
                            .heightIn(min = 118.dp)
                            .focusRequester(focusRequester)
                            .padding(bottom = 10.dp),
                    )
                } else {
                    Text(
                        text = transcript.ifBlank { "正在听你说…" },
                        fontSize = 25.sp,
                        lineHeight = 38.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = ink,
                    )
                }
                Spacer(Modifier.height(10.dp))
                Text(
                    text = if (editMode) "直接修改上面的文字，改完点发送" else "把想说的说完，松手直接发送",
                    fontSize = 11.sp,
                    color = sub.copy(alpha = 0.55f),
                )
            }

            Spacer(Modifier.weight(1f))

            if (!editMode) {
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 14.dp),
                    horizontalArrangement = Arrangement.SpaceBetween,
                ) {
                    HoldZone(
                        label = "取消",
                        hint = "左滑",
                        active = choice == HoldChoice.CANCEL,
                        activeColor = Color(0xFFEF6B70),
                    )
                    HoldZone(
                        label = "编辑",
                        hint = "右滑",
                        active = choice == HoldChoice.EDIT,
                        activeColor = accent,
                    )
                }
            }

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.Center,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                EvaSticker(state = face, size = 292.dp)
            }

            Spacer(Modifier.weight(1f))

            if (editMode) {
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 24.dp)
                        .padding(bottom = 16.dp),
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    OverlayButton(text = "取消", primary = false, onClick = onCancel, modifier = Modifier.weight(1f))
                    OverlayButton(text = "发送", primary = true, onClick = onSend, modifier = Modifier.weight(1f))
                }
            } else {
                Text(
                    text = "松手 直接发送 · 左滑取消 · 右滑编辑",
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(bottom = 34.dp),
                    textAlign = TextAlign.Center,
                    fontSize = 10.5.sp,
                    color = sub.copy(alpha = 0.42f),
                )
            }
        }
    }
}

@Composable
private fun HoldZone(
    label: String,
    hint: String,
    active: Boolean,
    activeColor: Color,
) {
    val palette = LocalCatClawPalette.current
    val sub = Color(palette.textSecondary)
    Column(
        modifier = Modifier
            .width(64.dp)
            .height(94.dp)
            .clip(RoundedCornerShape(22.dp))
            .background(if (active) activeColor.copy(alpha = 0.16f) else Color.White.copy(alpha = 0.035f))
            .border(
                1.dp,
                if (active) activeColor.copy(alpha = 0.5f) else Color.White.copy(alpha = 0.08f),
                RoundedCornerShape(22.dp),
            ),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.Center,
    ) {
        Text(text = label, fontSize = 12.sp, color = if (active) activeColor else sub)
        Spacer(Modifier.height(3.dp))
        Text(text = hint, fontSize = 9.sp, color = sub.copy(alpha = 0.5f))
    }
}

@Composable
private fun OverlayButton(
    text: String,
    primary: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    Box(
        modifier = modifier
            .height(50.dp)
            .clip(RoundedCornerShape(16.dp))
            .background(
                if (primary) Color(palette.primary).copy(alpha = 0.24f)
                else Color.White.copy(alpha = 0.055f),
            )
            .border(
                1.dp,
                if (primary) Color(palette.primaryLight).copy(alpha = 0.42f) else Color.White.copy(alpha = 0.12f),
                RoundedCornerShape(16.dp),
            )
            .pointerInput(Unit) {
                awaitEachGesture {
                    val down = awaitFirstDown()
                    down.consume()
                    while (true) {
                        val event = awaitPointerEvent()
                        val change = event.changes.firstOrNull { it.id == down.id } ?: break
                        if (!change.pressed) {
                            onClick()
                            break
                        }
                    }
                }
            },
        contentAlignment = Alignment.Center,
    ) {
        Text(text = text, fontSize = 14.sp, color = ink, fontWeight = FontWeight.Medium)
    }
}
