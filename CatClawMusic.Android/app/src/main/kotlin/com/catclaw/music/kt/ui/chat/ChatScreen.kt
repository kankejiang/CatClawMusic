package com.catclaw.music.kt.ui.chat

import android.content.ClipData
import android.content.ClipboardManager
import android.Manifest
import android.app.AppOpsManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.Process
import android.app.Activity
import android.content.ContextWrapper
import android.content.Intent
import android.net.Uri
import android.provider.Settings
import android.content.Context
import android.content.pm.PackageManager
import android.widget.Toast
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.core.app.ActivityCompat
import androidx.core.content.ContextCompat
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.music.kt.R
import com.catclaw.music.kt.core.ai.AgentPermission
import com.catclaw.music.kt.core.ai.AgentPlan
import com.catclaw.music.kt.core.ai.AgentPlanStepStatus
import com.catclaw.music.kt.core.ai.AgentRunPolicy
import com.catclaw.music.kt.core.ai.Bubble
import com.catclaw.music.kt.core.ai.ChatAttachment
import com.catclaw.music.kt.core.ai.ChatPaging
import com.catclaw.music.kt.core.model.Song
import com.catclaw.music.kt.ui.playback.PlayingViewModel
import com.catclaw.music.kt.ui.player.CoverTile
import com.catclaw.music.kt.ui.chat.voice.VoiceInputController
import com.catclaw.music.kt.ui.chat.voice.EdgeTtsEngine
import com.catclaw.music.kt.ui.chat.voice.CallSpeechCapture
import com.catclaw.music.kt.ui.chat.voice.SystemTtsEngine
import com.catclaw.music.kt.ui.chat.voice.TtsEngineKind
import com.catclaw.music.kt.ui.chat.voice.TtsSettingsViewModel
import com.catclaw.music.kt.ui.chat.voice.VoiceTts
import com.catclaw.music.kt.ui.chat.voice.VoiceModelManager
import com.catclaw.music.kt.ui.chat.voice.VoiceModelViewModel
import com.catclaw.music.kt.ui.FloatingAssistantLauncher
import com.catclaw.music.kt.ui.FloatingBallPreferences
import com.catclaw.music.kt.ui.SystemFloatingBallSettingRow
import com.catclaw.music.kt.ui.settings.AiSettingsScreen
import com.catclaw.music.kt.ui.theme.BackTile
import com.catclaw.music.kt.ui.theme.catClawBackground
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.liquidGlass
import com.catclaw.music.kt.ui.theme.badgeTintOn
import com.catclaw.music.kt.ui.theme.glassCard
import com.catclaw.music.kt.ui.theme.highlightOnGlassCard
import com.catclaw.music.kt.ui.theme.inkOn
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.launch
import kotlinx.coroutines.isActive

/**
 * Yuki 聊天页，对应 MAUI `SearchPage.xaml` 的 ChatOverlay 那一层。
 *
 * 2026-12 重新设计（参考 DSH Go 的「文档式 Agent 对话」）：
 *  - 顶栏：返回 + Yuki 新头像 + 在线状态；不再把模型名当标题
 *  - 消息：用户右侧纯文字 + 用户头像；Yuki 左侧头像 + 全宽 Markdown 文档
 *  - 过程：可展开的「已完成 · N 步」状态行；歌曲结果做成卡片
 *  - 底部：迷你播放器（输入框上方）+ 普通文本框（自动增高）+ 模型胶囊 + 发送/停止
 *  - 双方头像都走 [YukiAvatar] / [UserAvatar]；用户头像后续可在设置里换成自定义图片
 *    （`ChatAvatarStore.save`，数据通路已就绪）
 *
 * ⚠ 消息列表是**倒序**的（index 0 = 最新），配 `reverseLayout = true` 后最新消息自然贴在底部，
 * 新消息到达不会把用户正在读的旧消息顶走；加载更多历史因此是尾部追加（视觉上向上长）。
 * 「正在输入」占位必须插在 index 0（否则 reverseLayout 下会被排到最旧的一侧）。
 */
@Composable
fun ChatScreen(
    onBack: () -> Unit,
    viewModel: ChatViewModel = hiltViewModel(),
    playingViewModel: PlayingViewModel = hiltViewModel(),
) {
    val palette = LocalCatClawPalette.current
    val messages by viewModel.messages.collectAsStateWithLifecycle()
    val thinking by viewModel.thinking.collectAsStateWithLifecycle()
    val title by viewModel.title.collectAsStateWithLifecycle()
    val policy by viewModel.policy.collectAsStateWithLifecycle()
    val approval by viewModel.approval.collectAsStateWithLifecycle()
    val agentPlan by viewModel.agentPlan.collectAsStateWithLifecycle()
    val agentCards by viewModel.agentCards.collectAsStateWithLifecycle()
    var text by rememberSaveable { mutableStateOf("") }

    val pendingDraft by viewModel.draft.collectAsStateWithLifecycle()
    LaunchedEffect(pendingDraft) {
        pendingDraft?.let {
            text = it
            viewModel.consumeDraft()
        }
    }
    val listState = rememberLazyListState()
    // agent 抓网页时顶部会出现的小窗（可手动关）；宿主登记在 AgentBrowserPreview 里做
    val browserPreview = remember { AgentBrowserPreviewController() }
    val context = LocalContext.current
    val keyboard = LocalSoftwareKeyboardController.current
    var quickSettingsOpen by remember { mutableStateOf(false) }
    var aiSettingsOpen by remember { mutableStateOf(false) }
    LaunchedEffect(Unit) { FloatingBallPreferences.attach(context) }
    val ballEnabled by FloatingBallPreferences.enabled.collectAsStateWithLifecycle()

    // 语音输入（DSH Go / 微信式：文字模式长按输入框 / 语音模式按住「按住 说话」）
    val voiceVm: VoiceModelViewModel = hiltViewModel()
    val voiceState by voiceVm.state.collectAsStateWithLifecycle()
    val voiceController = remember { VoiceInputController(voiceVm.manager) }
    val ttsSettings: TtsSettingsViewModel = hiltViewModel()
    val ttsKind by ttsSettings.engine.collectAsStateWithLifecycle()
    val edgeTtsEngine = remember { EdgeTtsEngine(context) }
    val systemTtsEngine = remember { SystemTtsEngine(context) }
    val ttsEngine: VoiceTts = remember(ttsKind) {
        if (ttsKind == TtsEngineKind.SYSTEM) systemTtsEngine else edgeTtsEngine
    }
    val voiceScope = rememberCoroutineScope()
    var voicePhase by remember { mutableStateOf(VoicePhase.IDLE) }
    var voiceKind by remember { mutableStateOf(VoiceKind.VOICE) }
    var voicePartial by remember { mutableStateOf("") }
    var voiceLevel by remember { mutableFloatStateOf(0f) }
    var voiceCancelArmed by remember { mutableStateOf(false) }
    var externalVoice by remember { mutableStateOf(false) }
    var voiceSheet by remember { mutableStateOf(false) }
    var inputMode by rememberSaveable { mutableStateOf(InputMode.TEXT) }
    var plusOpen by remember { mutableStateOf(false) }
    var attachments by remember { mutableStateOf<List<ChatAttachment>>(emptyList()) }
    var attachmentBusy by remember { mutableStateOf(false) }
    var callState by remember { mutableStateOf<VoiceCallState?>(null) }
    var callSession by remember { mutableStateOf<VoiceCallSession?>(null) }
    var resumePlaybackAfterCall by remember { mutableStateOf(false) }
    // 没权限时先弹说明窗，再引导去系统弹窗 / 系统设置（用户要求：不要只 Toast）
    var voicePermissionDialog by remember { mutableStateOf(false) }
    var voicePermissionBlocked by remember { mutableStateOf(false) }
    var handledExternalVoice by rememberSaveable { mutableStateOf(0) }

    DisposableEffect(Unit) {
        onDispose { voiceController.release(); edgeTtsEngine.release(); systemTtsEngine.release() }
    }
    // 用 rememberUpdatedState 保存当前会话：DisposableEffect 的 key 不能是 callSession 本身，
    // 否则 callSession 从 null 变成新会话时，旧 effect 的 onDispose 会把刚创建的新会话 close 掉。
    val currentCallSession = rememberUpdatedState(callSession)
    DisposableEffect(Unit) {
        onDispose { currentCallSession.value?.close() }
    }

    // 模型就绪后预载识别器：长按/按住时不用等 2-4 秒
    LaunchedEffect(voiceState.isReady) {
        if (voiceState.isReady) voiceController.prepare()
    }

    fun resetVoiceUi() {
        voicePhase = VoicePhase.IDLE
        voicePartial = ""
        voiceLevel = 0f
        voiceCancelArmed = false
        externalVoice = false
    }

    fun voiceFailure(message: String) {
        resetVoiceUi()
        val micProblem = message.contains("麦克风") ||
            message.contains("Permission", ignoreCase = true) ||
            message.contains("RECORD_AUDIO", ignoreCase = true)
        if (micProblem) {
            voicePermissionBlocked = true
            voicePermissionDialog = true
        } else {
            Toast.makeText(
                context,
                context.getString(R.string.voice_failed, message),
                Toast.LENGTH_SHORT,
            ).show()
        }
    }

    /** 长按输入框（EDIT）或按住「按住 说话」（VOICE）共用一条录音链路 */
    fun startVoicePress(kind: VoiceKind) {
        if (voicePhase != VoicePhase.IDLE) return
        keyboard?.hide()
        if (!hasMicPermission(context)) {
            val frameworkGranted = ContextCompat.checkSelfPermission(
                context,
                Manifest.permission.RECORD_AUDIO,
            ) == PackageManager.PERMISSION_GRANTED
            voicePermissionBlocked = frameworkGranted
            voicePermissionDialog = true
            return
        }
        if (!voiceState.isReady) {
            voiceSheet = true
            return
        }
        voiceKind = kind
        voicePhase = VoicePhase.PREPARING
        voicePartial = ""
        voiceCancelArmed = false
        voiceScope.launch {
            val prepared = voiceController.prepare()
            if (prepared.isFailure) {
                voiceFailure(prepared.exceptionOrNull()?.message.orEmpty())
                return@launch
            }
            if (voicePhase != VoicePhase.PREPARING) return@launch
            voicePhase = VoicePhase.RECORDING
            voiceController.start(
                onPartial = { voicePartial = it },
                onVolume = { voiceLevel = it },
                onFinished = { finalText ->
                    val canceled = voiceCancelArmed
                    resetVoiceUi()
                    if (!canceled && finalText.isBlank()) {
                        Toast.makeText(context, R.string.voice_empty_hint, Toast.LENGTH_SHORT).show()
                    }
                    if (!canceled && finalText.isNotBlank()) {
                        if (kind == VoiceKind.VOICE) {
                            // 语音发送模式：松手后像微信一样直接发出去，而不是把识别结果丢回输入框。
                            // AI 接口只吃文本，所以这里发的是本地识别后的文字；仍在生成中时退回输入框，避免丢话。
                            if (thinking) {
                                text = if (text.isBlank()) finalText else text + finalText
                                inputMode = InputMode.TEXT
                                Toast.makeText(context, R.string.voice_ready_hint, Toast.LENGTH_SHORT).show()
                            } else {
                                viewModel.send(
                                    finalText,
                                    attachments,
                                )
                                attachments = emptyList()
                                Toast.makeText(context, R.string.voice_sent_hint, Toast.LENGTH_SHORT).show()
                            }
                        } else {
                            // 键盘模式长按输入框：保持原逻辑，转文字填回输入框供编辑
                            text = if (text.isBlank()) finalText else text + finalText
                            inputMode = InputMode.TEXT
                            Toast.makeText(context, R.string.voice_ready_hint, Toast.LENGTH_SHORT).show()
                        }
                    }
                },
                onError = { message -> voiceFailure(message) },
            )
        }
    }

    /** 应用外悬浮球长按：进入 App 后直接开录，说完点一下（或静音端点）发送。 */
    fun startExternalVoice() {
        if (voicePhase != VoicePhase.IDLE) return
        keyboard?.hide()
        if (!hasMicPermission(context)) {
            val frameworkGranted = ContextCompat.checkSelfPermission(
                context,
                Manifest.permission.RECORD_AUDIO,
            ) == PackageManager.PERMISSION_GRANTED
            voicePermissionBlocked = frameworkGranted
            voicePermissionDialog = true
            return
        }
        if (!voiceState.isReady) {
            voiceSheet = true
            return
        }
        externalVoice = true
        voiceKind = VoiceKind.VOICE
        voicePhase = VoicePhase.PREPARING
        voicePartial = ""
        voiceCancelArmed = false
        voiceScope.launch {
            val prepared = voiceController.prepare()
            if (prepared.isFailure) {
                externalVoice = false
                voiceFailure(prepared.exceptionOrNull()?.message.orEmpty())
                return@launch
            }
            if (voicePhase != VoicePhase.PREPARING) {
                externalVoice = false
                return@launch
            }
            voicePhase = VoicePhase.RECORDING
            voiceController.start(
                onPartial = { voicePartial = it },
                onVolume = { voiceLevel = it },
                onFinished = { finalText ->
                    val canceled = voiceCancelArmed
                    resetVoiceUi()
                    if (!canceled && finalText.isBlank()) {
                        Toast.makeText(context, R.string.voice_empty_hint, Toast.LENGTH_SHORT).show()
                    }
                    if (!canceled && finalText.isNotBlank()) {
                        if (thinking) {
                            text = if (text.isBlank()) finalText else text + finalText
                            inputMode = InputMode.TEXT
                            Toast.makeText(context, R.string.voice_ready_hint, Toast.LENGTH_SHORT).show()
                        } else {
                            viewModel.send(finalText, attachments)
                            attachments = emptyList()
                            Toast.makeText(context, R.string.voice_sent_hint, Toast.LENGTH_SHORT).show()
                        }
                    }
                },
                onError = { message ->
                    externalVoice = false
                    voiceFailure(message)
                },
            )
        }
    }

    LaunchedEffect(FloatingAssistantLauncher.externalVoiceRequest) {
        val request = FloatingAssistantLauncher.externalVoiceRequest
        if (request > handledExternalVoice) {
            handledExternalVoice = request
            if (voicePhase == VoicePhase.IDLE) startExternalVoice()
        }
    }
    fun moveVoicePress(upward: Boolean) {
        voiceCancelArmed = upward
    }

    fun endVoicePress(canceled: Boolean) {
        when (voicePhase) {
            VoicePhase.PREPARING -> {
                resetVoiceUi()
                voiceController.cancel()
            }

            VoicePhase.RECORDING -> {
                if (canceled || voiceCancelArmed) {
                    voiceController.cancel()
                    resetVoiceUi()
                } else {
                    voiceController.stop()
                }
            }

            VoicePhase.IDLE -> Unit
        }
    }

    fun toggleInputMode() {
        if (voicePhase != VoicePhase.IDLE) return
        if (inputMode == InputMode.TEXT) {
            keyboard?.hide()
            inputMode = InputMode.VOICE
        } else {
            inputMode = InputMode.TEXT
        }
    }

    fun openPlus() {
        keyboard?.hide()
        plusOpen = true
    }

    fun launchSafely(action: () -> Unit) {
        runCatching(action).onFailure { error ->
            Toast.makeText(
                context,
                context.getString(R.string.chat_attachment_failed, error.message.orEmpty()),
                Toast.LENGTH_SHORT,
            ).show()
        }
    }

    fun addAttachments(loader: suspend () -> List<ChatAttachment>) {
        if (attachmentBusy) return
        attachmentBusy = true
        voiceScope.launch {
            val loaded = runCatching { loader() }
            attachmentBusy = false
            loaded.onSuccess { items ->
                if (attachments.size + items.size > MAX_ATTACHMENTS) {
                    Toast.makeText(context, R.string.chat_attachment_limit, Toast.LENGTH_SHORT).show()
                }
                attachments = (attachments + items).take(MAX_ATTACHMENTS)
            }.onFailure { error ->
                Toast.makeText(
                    context,
                    context.getString(R.string.chat_attachment_failed, error.message.orEmpty()),
                    Toast.LENGTH_SHORT,
                ).show()
            }
        }
    }

    fun startVoiceCall() {
        if (!hasMicPermission(context)) {
            // 框架已授权但 AppOps 仍拒绝时只能去系统设置；完全没授权则还能弹系统权限窗。
            voicePermissionBlocked = ContextCompat.checkSelfPermission(context, Manifest.permission.RECORD_AUDIO) ==
                PackageManager.PERMISSION_GRANTED
            voicePermissionDialog = true
            return
        }
        if (!voiceState.isReady) {
            voiceSheet = true
            return
        }
        plusOpen = false
        resumePlaybackAfterCall = playingViewModel.state.value.isPlaying
        if (resumePlaybackAfterCall) playingViewModel.toggle()
        val capture = CallSpeechCapture(voiceVm.manager)
        capture.pause = ttsSettings.voicePause.value
        val session = VoiceCallSession(
            capture = capture,
            ttsEngine = ttsEngine,
            greeting = context.getString(R.string.chat_call_greeting),
            scope = voiceScope,
            sendAndStream = viewModel::sendAndStream,
            onState = { callState = it },
        )
        callSession = session
        session.start()
    }

    fun endVoiceCall() {
        callSession?.close()
        callSession = null
        callState = null
        ttsEngine.stop()
        // 通话开始时若我们主动暂停了音乐，只在它仍处于暂停态时恢复；
        // 用户若已在通话里让 Yuki 播放或暂停过，就尊重通话后的最终状态。
        if (resumePlaybackAfterCall && !playingViewModel.state.value.isPlaying) playingViewModel.toggle()
        resumePlaybackAfterCall = false
    }

    val albumLauncher = rememberLauncherForActivityResult(ActivityResultContracts.GetContent()) { uri ->
        uri?.let { addAttachments { listOf(imageAttachment(context, it)) } }
    }
    val cameraLauncher = rememberLauncherForActivityResult(ActivityResultContracts.TakePicturePreview()) { bitmap ->
        bitmap?.let { addAttachments { listOf(bitmapAttachment(it)) } }
    }
    val fileLauncher = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        uri?.let { addAttachments { fileAttachments(context, it) } }
    }

    val voicePermissionLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestPermission(),
    ) { granted ->
        if (granted) {
            voicePermissionDialog = false
        } else {
            resetVoiceUi()
            val activity = context.findActivity()
            val canAskAgain = activity != null &&
                ActivityCompat.shouldShowRequestPermissionRationale(activity, Manifest.permission.RECORD_AUDIO)
            voicePermissionBlocked = !canAskAgain
            voicePermissionDialog = true
        }
    }

    fun confirmVoicePermission() {
        if (voicePermissionBlocked) {
            voicePermissionDialog = false
            openAppSettings(context)
        } else {
            voicePermissionLauncher.launch(Manifest.permission.RECORD_AUDIO)
        }
    }

    LaunchedEffect(Unit) { viewModel.open() }

    // ＋ 面板压着聊天页时，系统返回键先关面板（否则会直接退出聊天）
    BackHandler(enabled = plusOpen) { plusOpen = false }
    // ＋ 面板交给根层画：聊天页在 backdropSource 内部，自己画液态玻璃会采到自己。
    // 根层挂点与播放页「更多」菜单同一个，直接复用那套真玻璃。
    DisposableEffect(plusOpen, policy) {
        if (plusOpen) {
            val request = ChatPlusRequest {
                PlusPanel(
                    policy = policy,
                    onPermissionChange = viewModel::setPermission,
                    onPlanChange = viewModel::setPlanMode,
                    onTile = { tile ->
                        when (tile) {
                            PlusTile.ALBUM -> launchSafely { albumLauncher.launch("image/*") }
                            PlusTile.CAMERA -> launchSafely { cameraLauncher.launch(null) }
                            PlusTile.FILE -> launchSafely { fileLauncher.launch(arrayOf("*/*")) }
                            PlusTile.CALL -> startVoiceCall()
                        }
                        plusOpen = false
                    },
                    onDismiss = { plusOpen = false },
                )
            }
            setChatPlusRequest(request)
            onDispose { setChatPlusRequest(null) }
        } else {
            setChatPlusRequest(null)
            onDispose {}
        }
    }
    BackHandler(enabled = callSession != null) { endVoiceCall() }

    // 语音：返回键先取消录音、再关下载面板，最后才是退出聊天
    BackHandler(enabled = voicePhase != VoicePhase.IDLE) {
        voiceController.cancel()
        resetVoiceUi()
    }
    BackHandler(enabled = voiceSheet) { voiceSheet = false }
    BackHandler(enabled = voicePermissionDialog) { voicePermissionDialog = false }
    BackHandler(enabled = quickSettingsOpen) { quickSettingsOpen = false }
    BackHandler(enabled = aiSettingsOpen) { aiSettingsOpen = false }

    // 滚到列表末端（= 最旧的一侧）时翻下一页。判据挂在**可见项**上而不是 `messages.size` 上：
    // 挂消息数的话只有来新消息才顺带判一次，用户往上滚到顶什么都等不到
    LaunchedEffect(listState) {
        snapshotFlow { listState.layoutInfo.visibleItemsInfo.lastOrNull()?.index to listState.layoutInfo.totalItemsCount }
            .distinctUntilChanged()
            .collect { (lastVisible, total) ->
                if (lastVisible != null && ChatPaging.shouldLoadOlder(lastVisible, total)) viewModel.loadMore()
            }
    }

    // 新消息 / “正在输入”出现时贴到底部；用户已经翻到上面看历史时不要抢滚动位置
    LaunchedEffect(messages.size, thinking) {
        if (messages.isEmpty()) return@LaunchedEffect
        if (listState.firstVisibleItemIndex <= 1) {
            listState.animateScrollToItem(0)
        }
    }

    Box(modifier = Modifier.fillMaxSize()) {
        Column(
            modifier = Modifier
                .fillMaxSize()
                .imePadding(),
        ) {
            ChatHeader(onBack = onBack, onSettings = { quickSettingsOpen = true })

            AgentBrowserPreview(controller = browserPreview)

            LazyColumn(
                state = listState,
                reverseLayout = true,
                contentPadding = androidx.compose.foundation.layout.PaddingValues(
                    start = 16.dp,
                    end = 16.dp,
                    top = 8.dp,
                    bottom = 10.dp,
                ),
                verticalArrangement = Arrangement.spacedBy(16.dp),
                modifier = Modifier
                    .fillMaxWidth()
                    .weight(1f),
            ) {
                if (thinking) {
                    item(key = "typing") { ThinkingRow() }
                }
                items(messages.size) { i ->
                    ChatMessageRow(
                        bubble = messages[i],
                        onPlay = { song, cards -> viewModel.play(song, cards) },
                        onCopy = { content -> copyToClipboard(context, content) },
                    )
                }
            }

            agentPlan?.let { plan ->
                Spacer(Modifier.height(8.dp))
                ChatPlanCard(
                    plan = plan,
                    onApprove = viewModel::approvePlan,
                    onRevise = viewModel::revisePlan,
                )
            }

            if (agentCards.isNotEmpty()) {
                Spacer(Modifier.height(8.dp))
                AgentToolCardStrip(
                    cards = agentCards,
                    onDismiss = viewModel::dismissAgentCard,
                )
            }

            ChatDock(
                    text = text,
                    thinking = thinking,
                    inputMode = inputMode,
                    voicePhase = voicePhase,
                    attachments = attachments,
                    attachmentBusy = attachmentBusy,
                    onTextChange = { text = it },
                    onRemoveAttachment = { item -> attachments = attachments.filterNot { it.id == item.id } },
                    onSend = {
                        if (text.isNotBlank() || attachments.isNotEmpty()) {
                            viewModel.send(text, attachments)
                            text = ""
                            attachments = emptyList()
                        }
                    },
                    onStop = viewModel::stop,
                    onToggleMode = { toggleInputMode() },
                    onPlus = { openPlus() },
                    onVoiceStart = { startVoicePress(VoiceKind.VOICE) },
                    onVoiceMove = { upward -> moveVoicePress(upward) },
                    onVoiceEnd = { canceled -> endVoicePress(canceled) },
                    onEditStart = { startVoicePress(VoiceKind.EDIT) },
                    onEditMove = { upward -> moveVoicePress(upward) },
                    onEditEnd = { canceled -> endVoicePress(canceled) },
                playingViewModel = playingViewModel,
            )
        }

        callState?.let { state ->
            VoiceCallOverlay(state = state, onHangUp = { endVoiceCall() }, onInterrupt = { callSession?.interrupt() })
        }

        approval?.let { request ->
            ToolApprovalSheet(
                request = request,
                onApprove = { viewModel.resolveApproval(true) },
                onDeny = { viewModel.resolveApproval(false) },
            )
        }

        if (voicePhase != VoicePhase.IDLE) {
            VoiceHoldOverlay(
                phase = voicePhase,
                kind = voiceKind,
                partial = voicePartial,
                level = voiceLevel,
                cancelArmed = voiceCancelArmed,
                auto = externalVoice,
                onAutoStop = { endVoicePress(canceled = false) },
            )
        }

        if (voiceSheet) {
            VoiceModelSheet(
                state = voiceState,
                onDismiss = { voiceSheet = false },
                onDownload = { voiceVm.download() },
                onCancelDownload = { voiceVm.cancelDownload() },
                onDelete = { voiceVm.delete() },
            )
        }

        if (voicePermissionDialog) {
            VoicePermissionDialog(
                permanentlyDenied = voicePermissionBlocked,
                onConfirm = { confirmVoicePermission() },
                onDismiss = { voicePermissionDialog = false },
            )
        }

        if (quickSettingsOpen) {
            AiQuickSettingsDialog(
                ballEnabled = ballEnabled,
                onBallEnabledChange = { FloatingBallPreferences.setEnabled(context, it) },
                onOpenAiSettings = {
                    quickSettingsOpen = false
                    aiSettingsOpen = true
                },
                onOpenVoiceSettings = {
                    quickSettingsOpen = false
                    voiceSheet = true
                },
                onDismiss = { quickSettingsOpen = false },
            )
        }

        if (aiSettingsOpen) {
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .catClawBackground()
                    .statusBarsPadding()
                    .navigationBarsPadding(),
            ) {
                AiSettingsScreen(onBack = { aiSettingsOpen = false })
            }
        }
    }
}

@Composable
private fun AiQuickSettingsDialog(
    ballEnabled: Boolean,
    onBallEnabledChange: (Boolean) -> Unit,
    onOpenAiSettings: () -> Unit,
    onOpenVoiceSettings: () -> Unit,
    onDismiss: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val sub = Color(palette.textSecondary)
    val accent = Color(palette.primaryLight)
    val scrimInteraction = remember { MutableInteractionSource() }
    val cardInteraction = remember { MutableInteractionSource() }
    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false),
    ) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(Color.Black.copy(alpha = 0.52f))
                .clickable(
                    interactionSource = scrimInteraction,
                    indication = null,
                    onClick = onDismiss,
                ),
            contentAlignment = Alignment.BottomCenter,
        ) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .navigationBarsPadding()
                    .padding(horizontal = 12.dp, vertical = 12.dp)
                    .glassCard(palette = palette, corner = 28)
                    .clickable(interactionSource = cardInteraction, indication = null) {}
                    .padding(horizontal = 18.dp, vertical = 16.dp),
            ) {
                Box(
                    modifier = Modifier
                        .align(Alignment.CenterHorizontally)
                        .width(38.dp)
                        .height(4.dp)
                        .clip(CircleShape)
                        .background(ink.copy(alpha = 0.16f)),
                )
                Spacer(Modifier.height(14.dp))
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text("AI 设置", fontSize = 19.sp, fontWeight = FontWeight.Bold, color = ink)
                        Spacer(Modifier.height(3.dp))
                        Text("常用功能，改完立即生效", fontSize = 11.sp, color = sub.copy(alpha = 0.65f))
                    }
                    Text(
                        text = "完成",
                        modifier = Modifier
                            .clip(RoundedCornerShape(10.dp))
                            .clickable(onClick = onDismiss)
                            .padding(horizontal = 10.dp, vertical = 7.dp),
                        fontSize = 12.sp,
                        fontWeight = FontWeight.Medium,
                        color = accent,
                    )
                }
                Spacer(Modifier.height(12.dp))
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(16.dp))
                        .toggleable(
                            value = ballEnabled,
                            onValueChange = onBallEnabledChange,
                        )
                        .padding(vertical = 8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    QuickGlyph("球", accent)
                    Spacer(Modifier.width(11.dp))
                    Column(modifier = Modifier.weight(1f)) {
                        Text("应用内悬浮球", fontSize = 14.sp, fontWeight = FontWeight.Medium, color = ink)
                        Spacer(Modifier.height(2.dp))
                        Text(
                            if (ballEnabled) "只在猫爪音乐内显示" else "已关闭，不显示小助手",
                            fontSize = 10.5.sp,
                            color = sub.copy(alpha = 0.62f),
                        )
                    }
                    Switch(
                        checked = ballEnabled,
                        onCheckedChange = null,
                        colors = SwitchDefaults.colors(
                            checkedThumbColor = Color.White,
                            checkedTrackColor = accent.copy(alpha = 0.85f),
                            uncheckedThumbColor = ink.copy(alpha = 0.75f),
                            uncheckedTrackColor = Color.White.copy(alpha = 0.12f),
                            uncheckedBorderColor = Color.White.copy(alpha = 0.18f),
                        ),
                    )
                }
                HorizontalDivider(
                    modifier = Modifier.padding(vertical = 4.dp),
                    color = ink.copy(alpha = 0.07f),
                )
                SystemFloatingBallSettingRow()
                HorizontalDivider(
                    modifier = Modifier.padding(vertical = 4.dp),
                    color = ink.copy(alpha = 0.07f),
                )
                QuickSettingsLink(
                    glyph = "AI",
                    title = "AI 服务与模型",
                    subtitle = "服务商、API Key、模型、记忆",
                    accent = accent,
                    onClick = onOpenAiSettings,
                )
                QuickSettingsLink(
                    glyph = "声",
                    title = "语音模型",
                    subtitle = "本地语音识别模型的下载与管理",
                    accent = accent,
                    onClick = onOpenVoiceSettings,
                )
                Spacer(Modifier.height(4.dp))
                Text(
                    text = "悬浮球开关保存在本机，下次启动仍然生效。",
                    fontSize = 9.5.sp,
                    color = sub.copy(alpha = 0.42f),
                )
            }
        }
    }
}

@Composable
private fun QuickSettingsLink(
    glyph: String,
    title: String,
    subtitle: String,
    accent: Color,
    onClick: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val sub = Color(palette.textSecondary)
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(16.dp))
            .clickable(onClick = onClick)
            .padding(vertical = 9.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        QuickGlyph(glyph, accent)
        Spacer(Modifier.width(11.dp))
        Column(modifier = Modifier.weight(1f)) {
            Text(title, fontSize = 14.sp, fontWeight = FontWeight.Medium, color = ink)
            Spacer(Modifier.height(2.dp))
            Text(subtitle, fontSize = 10.5.sp, color = sub.copy(alpha = 0.62f))
        }
        Text("›", fontSize = 22.sp, color = sub.copy(alpha = 0.5f))
    }
}

@Composable
private fun QuickGlyph(glyph: String, accent: Color) {
    val shape = RoundedCornerShape(11.dp)
    Box(
        modifier = Modifier
            .size(34.dp)
            .clip(shape)
            .background(accent.copy(alpha = 0.12f))
            .border(1.dp, accent.copy(alpha = 0.22f), shape),
        contentAlignment = Alignment.Center,
    ) {
        Text(glyph, fontSize = 10.sp, fontWeight = FontWeight.Bold, color = accent)
    }
}

/** 从任意 Context 找到宿主 Activity（判断权限「是否还能再弹系统窗」需要） */
private fun Context.findActivity(): Activity? {
    var current: Context? = this
    while (current is ContextWrapper) {
        if (current is Activity) return current
        current = current.baseContext
    }
    return null
}

/** 严格判断麦克风是否可用：框架权限 + AppOps 都要允许（MIUI 会出现「权限已授予但 AppOps 仍 ignore」） */
private fun hasMicPermission(context: Context): Boolean {
    val granted = ContextCompat.checkSelfPermission(
        context,
        Manifest.permission.RECORD_AUDIO,
    ) == PackageManager.PERMISSION_GRANTED
    if (!granted) return false
    val appOps = context.getSystemService(Context.APP_OPS_SERVICE) as? AppOpsManager ?: return true
    val mode = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
        appOps.unsafeCheckOpNoThrow(
            AppOpsManager.OPSTR_RECORD_AUDIO,
            Process.myUid(),
            context.packageName,
        )
    } else {
        @Suppress("DEPRECATION")
        appOps.checkOpNoThrow(
            AppOpsManager.OPSTR_RECORD_AUDIO,
            Process.myUid(),
            context.packageName,
        )
    }
    return mode == AppOpsManager.MODE_ALLOWED || mode == AppOpsManager.MODE_DEFAULT
}

private fun openAppSettings(context: Context) {
    val intent = Intent(
        Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
        Uri.fromParts("package", context.packageName, null),
    ).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
    runCatching { context.startActivity(intent) }
}

@Composable
private fun ChatHeader(
    onBack: () -> Unit,
    onSettings: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .statusBarsPadding()
            .padding(horizontal = 12.dp, vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        BackTile(onBack = onBack, description = stringResource(R.string.chat_back))
        Spacer(Modifier.width(10.dp))
        YukiAvatar(size = 40.dp, ring = true)
        Spacer(Modifier.width(10.dp))
        Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
            Text(
                text = stringResource(R.string.chat_title),
                fontSize = 18.sp,
                fontWeight = FontWeight.Bold,
                color = Color(palette.textPrimary),
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            Row(verticalAlignment = Alignment.CenterVertically) {
                OnlineDot(size = 6.dp)
                Spacer(Modifier.width(5.dp))
                Text(
                    text = stringResource(R.string.chat_yuki_online),
                    fontSize = 11.sp,
                    color = Color(palette.textSecondary),
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
        Spacer(Modifier.width(8.dp))
        ChatSettingsTile(onClick = onSettings)
    }
}

@Composable
private fun ChatSettingsTile(onClick: () -> Unit) {
    val palette = LocalCatClawPalette.current
    val shape = RoundedCornerShape(14.dp)
    Box(
        modifier = Modifier
            .size(40.dp)
            .clip(shape)
            .background(Color(palette.textPrimary).copy(alpha = 0.09f))
            .border(1.dp, Color(palette.textPrimary).copy(alpha = 0.15f), shape)
            .clickable(onClickLabel = "AI 设置") { onClick() },
        contentAlignment = Alignment.Center,
    ) {
        Icon(
            painter = painterResource(R.drawable.ic_ai_settings),
            contentDescription = "AI 设置",
            tint = Color(palette.textPrimary).copy(alpha = 0.88f),
            modifier = Modifier.size(21.dp),
        )
    }
}

@Composable
private fun ChatMessageRow(
    bubble: Bubble,
    onPlay: (Song, List<Song>) -> Unit,
    onCopy: (String) -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val isUser = bubble.role == "user"
    if (isUser) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.End,
            verticalAlignment = Alignment.Top,
        ) {
            Column(
                modifier = Modifier
                    .widthIn(max = 296.dp)
                    .padding(top = 3.dp),
                horizontalAlignment = Alignment.End,
            ) {
                if (bubble.attachments.isNotEmpty()) {
                    ChatAttachments(attachments = bubble.attachments)
                    Spacer(Modifier.height(8.dp))
                }
                if (bubble.content.isNotEmpty()) {
                    Text(
                        text = bubble.content,
                        fontSize = 15.sp,
                        lineHeight = 23.sp,
                        color = Color(palette.textPrimary),
                    )
                }
            }
            Spacer(Modifier.width(9.dp))
            UserAvatar(size = 30.dp)
        }
        return
    }

    Row(modifier = Modifier.fillMaxWidth(), verticalAlignment = Alignment.Top) {
        YukiAvatar(size = 30.dp)
        Spacer(Modifier.width(9.dp))
        Column(modifier = Modifier.weight(1f)) {
            if (bubble.steps.isNotEmpty() || bubble.reasoning.isNotEmpty()) {
                ChatProgressLine(bubble = bubble)
                Spacer(Modifier.height(8.dp))
            }
            if (bubble.content.isNotEmpty()) {
                ChatMarkdown(
                    content = bubble.content,
                    body = Color(palette.textPrimary),
                    muted = Color(palette.textSecondary),
                    link = Color(palette.primary),
                )
            }
            if (bubble.attachments.isNotEmpty()) {
                Spacer(Modifier.height(10.dp))
                ChatAttachments(attachments = bubble.attachments)
            }
            if (bubble.songs.isNotEmpty()) {
                Spacer(Modifier.height(10.dp))
                ChatSongsCard(songs = bubble.songs, onPlay = onPlay)
            }
            if (bubble.content.isNotEmpty()) {
                Spacer(Modifier.height(6.dp))
                ChatMessageActions(
                    content = bubble.content,
                    onCopy = onCopy,
                )
            }
        }
    }
}

/** 聊天页底部的计划/任务卡：与 ＋ 面板同一套玻璃语言，不遮挡输入行。 */
@Composable
private fun ChatPlanCard(
    plan: AgentPlan,
    onApprove: () -> Unit,
    onRevise: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val sub = Color(palette.textSecondary)
    val accent = Color(highlightOnGlassCard(palette))
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 12.dp)
            .glassCard(palette = palette, corner = 18)
            .padding(horizontal = 14.dp, vertical = 11.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(
                text = stringResource(R.string.chat_plan_title),
                fontSize = 12.5.sp,
                fontWeight = FontWeight.SemiBold,
                color = ink,
            )
            Spacer(Modifier.weight(1f))
            Text(
                text = "${plan.completed}/${plan.steps.size}",
                fontSize = 11.sp,
                color = sub,
            )
        }
        if (plan.objective.isNotBlank()) {
            Spacer(Modifier.height(4.dp))
            Text(
                text = plan.objective,
                fontSize = 12.sp,
                lineHeight = 17.sp,
                color = sub,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
            )
        }
        plan.steps.take(4).forEach { step ->
            Spacer(Modifier.height(5.dp))
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    text = when (step.status) {
                        AgentPlanStepStatus.COMPLETED -> "✓"
                        AgentPlanStepStatus.IN_PROGRESS -> "●"
                        AgentPlanStepStatus.PENDING -> "○"
                    },
                    fontSize = 11.sp,
                    color = if (step.status == AgentPlanStepStatus.COMPLETED) accent else sub,
                )
                Spacer(Modifier.width(6.dp))
                Text(
                    text = step.title,
                    fontSize = 11.5.sp,
                    color = if (step.status == AgentPlanStepStatus.IN_PROGRESS) ink else sub,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
        if (plan.steps.size > 4) {
            Spacer(Modifier.height(4.dp))
            Text(
                text = "+${plan.steps.size - 4}",
                fontSize = 10.5.sp,
                color = sub.copy(alpha = 0.7f),
            )
        }
        if (plan.awaitingApproval) {
            Spacer(Modifier.height(9.dp))
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                PlanButton(
                    text = stringResource(R.string.chat_plan_approve),
                    primary = true,
                    onClick = onApprove,
                    modifier = Modifier.weight(1f),
                )
                PlanButton(
                    text = stringResource(R.string.chat_plan_revise),
                    primary = false,
                    onClick = onRevise,
                    modifier = Modifier.weight(1f),
                )
            }
        }
    }
}

@Composable
private fun PlanButton(
    text: String,
    primary: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    Box(
        modifier = modifier
            .height(36.dp)
            .clip(RoundedCornerShape(12.dp))
            .background(
                if (primary) Color(palette.primary).copy(alpha = 0.22f)
                else ink.copy(alpha = 0.07f),
            )
            .border(
                1.dp,
                if (primary) Color(palette.primary).copy(alpha = 0.45f) else ink.copy(alpha = 0.13f),
                RoundedCornerShape(12.dp),
            )
            .clickable(onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Text(text = text, fontSize = 12.sp, fontWeight = FontWeight.SemiBold, color = ink)
    }
}

/** 可展开的运行状态行：`✓ 已完成 · N 步`（点开看每一步 + 思考摘要） */
@Composable
private fun ChatProgressLine(bubble: Bubble) {
    val palette = LocalCatClawPalette.current
    var expanded by remember(bubble.id) { mutableStateOf(false) }
    val ink = Color(palette.textSecondary)
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(10.dp))
            .clickable { expanded = !expanded }
            .padding(vertical = 2.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(
                text = "✓",
                fontSize = 11.sp,
                color = Color(badgeTintOn(palette, palette.accent)),
                fontWeight = FontWeight.Bold,
            )
            Spacer(Modifier.width(6.dp))
            val doneText = stringResource(R.string.chat_done)
            val stepsText = if (bubble.steps.isNotEmpty()) {
                " · " + stringResource(R.string.chat_steps, bubble.steps.size)
            } else {
                ""
            }
            Text(
                text = doneText + stepsText,
                fontSize = 11.5.sp,
                color = ink,
            )
            Spacer(Modifier.weight(1f))
            Text(
                text = if (expanded) "⌃" else "⌄",
                fontSize = 12.sp,
                color = ink.copy(alpha = 0.7f),
            )
        }
        if (expanded) {
            Spacer(Modifier.height(6.dp))
            bubble.steps.forEach { step ->
                Text(
                    text = "· $step",
                    fontSize = 11.5.sp,
                    lineHeight = 17.sp,
                    color = ink.copy(alpha = 0.8f),
                )
            }
            if (bubble.reasoning.isNotEmpty()) {
                Spacer(Modifier.height(6.dp))
                Text(
                    text = bubble.reasoning,
                    fontSize = 11.5.sp,
                    lineHeight = 17.sp,
                    color = ink.copy(alpha = 0.6f),
                    maxLines = 10,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
    }
}

/** 歌曲结果卡：和 DSH Go 的工具结果卡同一种结构（标题 + 行 + 底部动作） */
@Composable
private fun ChatSongsCard(songs: List<Song>, onPlay: (Song, List<Song>) -> Unit) {
    val palette = LocalCatClawPalette.current
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(16.dp))
            .background(Color(palette.textPrimary).copy(alpha = 0.06f))
            .border(
                width = 1.dp,
                color = Color(palette.textPrimary).copy(alpha = 0.12f),
                shape = RoundedCornerShape(16.dp),
            ),
    ) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(start = 13.dp, end = 13.dp, top = 11.dp, bottom = 6.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Icon(
                painter = painterResource(R.drawable.ic_playlist),
                contentDescription = null,
                tint = Color(palette.primary),
                modifier = Modifier.size(15.dp),
            )
            Spacer(Modifier.width(7.dp))
            Text(
                text = stringResource(R.string.chat_found_songs, songs.size),
                fontSize = 12.5.sp,
                fontWeight = FontWeight.SemiBold,
                color = Color(palette.textPrimary),
            )
            Spacer(Modifier.weight(1f))
            Text(
                text = stringResource(R.string.chat_tap_to_play),
                fontSize = 10.5.sp,
                color = Color(palette.textSecondary),
            )
        }
        songs.forEachIndexed { index, song ->
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .clickable { onPlay(song, songs) }
                    .padding(horizontal = 10.dp, vertical = 6.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                CoverTile(
                    coverArtPath = song.coverArtPath,
                    audioPath = song.filePath,
                    songId = song.id,
                    maxPx = 96,
                    modifier = Modifier
                        .size(38.dp)
                        .clip(RoundedCornerShape(10.dp))
                        .background(Color(palette.primary)),
                ) {
                    Text(
                        text = song.title.take(1),
                        fontSize = 14.sp,
                        fontWeight = FontWeight.Bold,
                        color = Color(inkOn(palette.primary)),
                    )
                }
                Spacer(Modifier.width(9.dp))
                Column(modifier = Modifier.weight(1f)) {
                    Text(
                        text = song.title,
                        fontSize = 13.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = Color(palette.textPrimary),
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                    Text(
                        text = song.artist,
                        fontSize = 11.sp,
                        color = Color(palette.textSecondary),
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
                Text(
                    text = "${index + 1}",
                    fontSize = 11.sp,
                    color = Color(palette.textSecondary),
                )
                Spacer(Modifier.width(8.dp))
                Icon(
                    painter = painterResource(R.drawable.ic_play),
                    contentDescription = stringResource(R.string.chat_play_song),
                    tint = Color(palette.primary),
                    modifier = Modifier.size(15.dp),
                )
            }
        }
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .clickable { songs.firstOrNull()?.let { onPlay(it, songs) } }
                .padding(horizontal = 13.dp, vertical = 11.dp),
        ) {
            Text(
                text = stringResource(R.string.chat_play_all),
                fontSize = 12.5.sp,
                fontWeight = FontWeight.SemiBold,
                color = Color(highlightOnGlassCard(palette)),
            )
        }
    }
}

@Composable
private fun ChatMessageActions(content: String, onCopy: (String) -> Unit) {
    val palette = LocalCatClawPalette.current
    Row(
        modifier = Modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        Box(
            modifier = Modifier
                .clip(RoundedCornerShape(7.dp))
                .clickable { onCopy(content) }
                .padding(4.dp),
        ) {
            CopyGlyph(color = Color(palette.textSecondary).copy(alpha = 0.85f), size = 15.dp)
        }
    }
}

/** DSH Go 回复下方的「复制」小图标（两页叠纸，用 Canvas 画，省一个资源） */
@Composable
private fun CopyGlyph(color: Color, size: Dp) {
    Canvas(modifier = Modifier.size(size)) {
        val w = this.size.width
        val h = this.size.height
        val stroke = this.size.minDimension * 0.09f
        val r = CornerRadius(stroke * 1.2f, stroke * 1.2f)
        val back = Offset(w * 0.28f, h * 0.10f)
        val front = Offset(w * 0.10f, h * 0.28f)
        drawRoundRect(
            color = color,
            topLeft = back,
            size = Size(w * 0.62f, h * 0.72f),
            cornerRadius = r,
            style = androidx.compose.ui.graphics.drawscope.Stroke(width = stroke),
        )
        drawRoundRect(
            color = color,
            topLeft = front,
            size = Size(w * 0.62f, h * 0.72f),
            cornerRadius = r,
            style = androidx.compose.ui.graphics.drawscope.Stroke(width = stroke),
        )
    }
}

/** 正在回复：头像 + 三点动画 */
@Composable
private fun ThinkingRow() {
    val palette = LocalCatClawPalette.current
    Row(modifier = Modifier.fillMaxWidth(), verticalAlignment = Alignment.Top) {
        YukiAvatar(size = 30.dp)
        Spacer(Modifier.width(9.dp))
        Row(
            modifier = Modifier.padding(top = 5.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            CircularProgressIndicator(
                strokeWidth = 2.dp,
                color = Color(palette.textSecondary),
                modifier = Modifier.size(13.dp),
            )
            Spacer(Modifier.width(7.dp))
            Text(
                text = stringResource(R.string.chat_thinking),
                fontSize = 12.sp,
                color = Color(palette.textSecondary),
            )
        }
    }
}

/** 底部 dock：迷你播放器（输入框上方）+ 液态玻璃输入栏 */
@Composable
private fun ChatDock(
    text: String,
    thinking: Boolean,
    inputMode: InputMode,
    voicePhase: VoicePhase,
    attachments: List<ChatAttachment>,
    attachmentBusy: Boolean,
    onTextChange: (String) -> Unit,
    onRemoveAttachment: (ChatAttachment) -> Unit,
    onSend: () -> Unit,
    onStop: () -> Unit,
    onToggleMode: () -> Unit,
    onPlus: () -> Unit,
    onVoiceStart: () -> Unit,
    onVoiceMove: (Boolean) -> Unit,
    onVoiceEnd: (Boolean) -> Unit,
    onEditStart: () -> Unit,
    onEditMove: (Boolean) -> Unit,
    onEditEnd: (Boolean) -> Unit,
    playingViewModel: PlayingViewModel,
) {
    val palette = LocalCatClawPalette.current
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .alpha(if (voicePhase == VoicePhase.IDLE) 1f else 0f)
            .padding(horizontal = 12.dp)
            .padding(bottom = 8.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        ChatMiniPlayer(playingViewModel = playingViewModel)
        if (attachments.isNotEmpty() || attachmentBusy) {
            if (attachments.isNotEmpty()) {
                ChatAttachments(attachments = attachments, onRemove = onRemoveAttachment)
            }
            if (attachmentBusy) {
                Row(
                    modifier = Modifier.fillMaxWidth().padding(horizontal = 4.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    CircularProgressIndicator(
                        strokeWidth = 2.dp,
                        color = Color(palette.textSecondary),
                        modifier = Modifier.size(14.dp),
                    )
                    Spacer(Modifier.width(8.dp))
                    Text(stringResource(R.string.chat_attachment_loading), fontSize = 11.sp, color = Color(palette.textSecondary))
                }
            }
        }
        ChatComposer(
            text = text,
            thinking = thinking,
            inputMode = inputMode,
            voicePhase = voicePhase,
            hasAttachments = attachments.isNotEmpty(),
            onTextChange = onTextChange,
            onSend = onSend,
            onStop = onStop,
            onToggleMode = onToggleMode,
            onPlus = onPlus,
            onVoiceStart = onVoiceStart,
            onVoiceMove = onVoiceMove,
            onVoiceEnd = onVoiceEnd,
            onEditStart = onEditStart,
            onEditMove = onEditMove,
            onEditEnd = onEditEnd,
        )
    }
}

/** 语音状态：空闲 / 准备模型 / 录音中 */
private enum class VoicePhase { IDLE, PREPARING, RECORDING }

/** 语音入口：语音模式按住说话 / 文字模式长按输入框 */
private enum class VoiceKind { VOICE, EDIT }

/** 输入栏模式：文字 / 语音 */
private enum class InputMode { TEXT, VOICE }

/** ＋ 面板的四个入口 */
private enum class PlusTile { ALBUM, CAMERA, FILE, CALL }

private const val MAX_ATTACHMENTS = 6

/**
 * 聊天页里的迷你播放器：普通玻璃卡（非液态玻璃）。
 *
 * 这里**不能**用主页那份 `MiniPlayer` —— 它要求 `BackdropState` 由外壳录制层提供，
 * 而聊天页在覆盖层里，拿不到同一层录制（自己 remember 会采到空 layer）。所以这里
 * 用同一套排版、换一张半透明卡，播放控制与进度保持一致。
 *
 * 进度用 300ms 采样后在 Canvas 里绘制，不做 60fps 状态订阅：聊天页在录制层内部，
 * 避免每条进度帧都把整屏内容重新录制（主页那条注释里踩过这个坑）。
 */
@Composable
private fun ChatMiniPlayer(playingViewModel: PlayingViewModel) {
    val palette = LocalCatClawPalette.current
    val playState by playingViewModel.state.collectAsStateWithLifecycle()
    val song = playState.currentSong ?: return
    var fraction by remember { mutableFloatStateOf(0f) }

    DisposableEffect(Unit) {
        // 聊天页在前台时启用位置流（外壳默认只在播放页/歌词页置位）
        playingViewModel.setPlayingSurfaceVisible(true)
        onDispose { playingViewModel.setPlayingSurfaceVisible(false) }
    }
    LaunchedEffect(Unit) {
        while (isActive) {
            val duration = playingViewModel.state.value.durationMs
            val position = playingViewModel.positionMs.value
            fraction = if (duration > 0) (position.toFloat() / duration).coerceIn(0f, 1f) else 0f
            delay(300)
        }
    }

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(16.dp))
            .background(Color(palette.textPrimary).copy(alpha = 0.06f))
            .border(
                width = 1.dp,
                color = Color(palette.textPrimary).copy(alpha = 0.12f),
                shape = RoundedCornerShape(16.dp),
            ),
    ) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(start = 10.dp, end = 8.dp, top = 7.dp, bottom = 7.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            CoverTile(
                coverArtPath = song.coverArtPath,
                audioPath = song.filePath,
                songId = song.id,
                maxPx = 128,
                modifier = Modifier
                    .size(36.dp)
                    .clip(RoundedCornerShape(9.dp))
                    .background(Color(palette.primary)),
            ) {
                Text(
                    text = song.title.take(1),
                    fontSize = 13.sp,
                    fontWeight = FontWeight.Bold,
                    color = Color(inkOn(palette.primary)),
                )
            }
            Spacer(Modifier.width(9.dp))
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = song.title,
                    fontSize = 12.5.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = Color(palette.textPrimary),
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                Text(
                    text = song.artist,
                    fontSize = 10.5.sp,
                    color = Color(palette.textSecondary),
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            MiniControl(
                icon = R.drawable.ic_skip_previous,
                description = stringResource(R.string.chat_previous),
                onClick = playingViewModel::previous,
            )
            MiniControl(
                icon = if (playState.isPlaying) R.drawable.ic_pause else R.drawable.ic_play,
                description = stringResource(R.string.chat_toggle),
                onClick = playingViewModel::toggle,
            )
            MiniControl(
                icon = R.drawable.ic_skip_next,
                description = stringResource(R.string.chat_next),
                onClick = playingViewModel::next,
            )
        }
        val progressColor = Color(palette.primary).copy(alpha = 0.80f)
        Canvas(
            modifier = Modifier
                .fillMaxWidth()
                .height(2.dp),
        ) {
            drawRect(color = Color(palette.textPrimary).copy(alpha = 0.10f))
            drawRect(
                color = progressColor,
                size = Size(width = this.size.width * fraction, height = this.size.height),
            )
        }
    }
}

@Composable
private fun MiniControl(icon: Int, description: String, onClick: () -> Unit) {
    val palette = LocalCatClawPalette.current
    Box(
        modifier = Modifier
            .clip(CircleShape)
            .clickable(onClickLabel = description, onClick = onClick)
            .padding(horizontal = 7.dp, vertical = 6.dp),
    ) {
        Icon(
            painter = painterResource(icon),
            contentDescription = description,
            tint = Color(palette.textPrimary).copy(alpha = 0.9f),
            modifier = Modifier.size(16.dp),
        )
    }
}

/**
 * 液态玻璃输入栏（DSH Go / 微信式两种模式）：
 * - 文字模式：左语音图标、圆角输入框（长按说话）、右侧 ＋ 或绿色发送；
 * - 语音模式：左键盘图标、中间「按住 说话」胶囊、右侧 ＋。
 *
 * 聊天页在背景录制层内部，不能接 `liquidGlass`（会采到自己 → 真机 SIGSEGV），
 * 所以这里用「渐变 + 高光描边」的实心玻璃配方，和全 app 的 glassCard 保持一套语言。
 */
@Composable
private fun ChatComposer(
    text: String,
    thinking: Boolean,
    inputMode: InputMode,
    voicePhase: VoicePhase,
    hasAttachments: Boolean,
    onTextChange: (String) -> Unit,
    onSend: () -> Unit,
    onStop: () -> Unit,
    onToggleMode: () -> Unit,
    onPlus: () -> Unit,
    onVoiceStart: () -> Unit,
    onVoiceMove: (Boolean) -> Unit,
    onVoiceEnd: (Boolean) -> Unit,
    onEditStart: () -> Unit,
    onEditMove: (Boolean) -> Unit,
    onEditEnd: (Boolean) -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val recording = voicePhase != VoicePhase.IDLE
    val density = LocalDensity.current
    val cancelPx = with(density) { 64.dp.toPx() }
    val longPressHandler = remember { Handler(Looper.getMainLooper()) }
    val startEdit = rememberUpdatedState(onEditStart)
    val moveEdit = rememberUpdatedState(onEditMove)
    val endEdit = rememberUpdatedState(onEditEnd)
    val startVoice = rememberUpdatedState(onVoiceStart)
    val moveVoice = rememberUpdatedState(onVoiceMove)
    val endVoice = rememberUpdatedState(onVoiceEnd)

    Row(
        modifier = Modifier.fillMaxWidth(),
        verticalAlignment = Alignment.Bottom,
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        // 左：语音 / 键盘模式切换
        GlassCircleButton(
            icon = if (inputMode == InputMode.TEXT) R.drawable.ic_voice_wave else R.drawable.ic_keyboard,
            description = stringResource(
                if (inputMode == InputMode.TEXT) R.string.chat_voice_mode_entry else R.string.chat_keyboard_mode_entry,
            ),
            onClickLabel = stringResource(R.string.voice_mic),
            onClick = onToggleMode,
            enabled = !recording,
        )

        if (inputMode == InputMode.TEXT) {
            // 中：可长按说话的输入框
            Box(
                modifier = Modifier
                    .weight(1f)
                    .heightIn(min = 46.dp)
                    .clip(RoundedCornerShape(16.dp))
                    .background(
                        Brush.verticalGradient(
                            0f to ink.copy(alpha = 0.16f),
                            0.55f to ink.copy(alpha = 0.09f),
                            1f to ink.copy(alpha = 0.05f),
                        ),
                    )
                    .border(1.dp, ink.copy(alpha = 0.18f), RoundedCornerShape(16.dp))
                    .pointerInput(Unit) {
                        awaitEachGesture {
                            val down = awaitFirstDown(requireUnconsumed = false)
                            var started = false
                            var canceled = false
                            val timer = Runnable {
                                started = true
                                startEdit.value()
                            }
                            longPressHandler.postDelayed(timer, 300)
                            while (true) {
                                val event = awaitPointerEvent()
                                val change = event.changes.firstOrNull { it.id == down.id } ?: break
                                if (started) {
                                    canceled = (change.position.y - down.position.y) < -cancelPx
                                    moveEdit.value(canceled)
                                    change.consume()
                                }
                                if (!change.pressed) break
                            }
                            longPressHandler.removeCallbacks(timer)
                            if (started) endEdit.value(canceled)
                        }
                    },
                contentAlignment = Alignment.CenterStart,
            ) {
                BasicTextField(
                    value = text,
                    onValueChange = onTextChange,
                    enabled = !recording && !thinking,
                    textStyle = TextStyle(color = ink, fontSize = 15.sp, lineHeight = 21.sp),
                    cursorBrush = SolidColor(Color(palette.primary)),
                    maxLines = 5,
                    modifier = Modifier
                        .fillMaxWidth()
                        .heightIn(min = 46.dp)
                        .padding(horizontal = 14.dp, vertical = 12.dp),
                    decorationBox = { inner ->
                        Box {
                            if (text.isEmpty()) {
                                Text(
                                    text = stringResource(R.string.chat_placeholder_wechat),
                                    fontSize = 15.sp,
                                    color = Color(palette.textSecondary),
                                )
                            }
                            inner()
                        }
                    },
                )
            }
        } else {
            // 中：按住 说话（语音模式）
            Box(
                modifier = Modifier
                    .weight(1f)
                    .height(46.dp)
                    .clip(RoundedCornerShape(23.dp))
                    .background(
                        Brush.verticalGradient(
                            0f to ink.copy(alpha = 0.18f),
                            0.55f to ink.copy(alpha = 0.10f),
                            1f to ink.copy(alpha = 0.06f),
                        ),
                    )
                    .border(1.dp, ink.copy(alpha = 0.20f), RoundedCornerShape(23.dp))
                    .pointerInput(Unit) {
                        awaitEachGesture {
                            val down = awaitFirstDown(requireUnconsumed = false)
                            startVoice.value()
                            var canceled = false
                            while (true) {
                                val event = awaitPointerEvent()
                                val change = event.changes.firstOrNull { it.id == down.id } ?: break
                                canceled = (change.position.y - down.position.y) < -cancelPx
                                moveVoice.value(canceled)
                                if (!change.pressed) {
                                    change.consume()
                                    break
                                }
                            }
                            endVoice.value(canceled)
                        }
                    },
                contentAlignment = Alignment.Center,
            ) {
                Text(
                    text = stringResource(R.string.chat_hold_to_talk),
                    fontSize = 15.sp,
                    color = ink,
                    letterSpacing = 2.sp,
                )
            }
        }

        // 右：生成中停止 / 有字发送 / 空输入 ＋
        when {
            thinking -> GlassCircleButton(
                icon = R.drawable.ic_pause,
                description = stringResource(R.string.chat_stop),
                onClick = onStop,
            )

            inputMode == InputMode.TEXT && (text.isNotBlank() || hasAttachments) -> GlassSendButton(onClick = onSend)

            else -> GlassCircleButton(
                icon = R.drawable.ic_add,
                description = stringResource(R.string.chat_plus_open),
                onClick = onPlus,
            )
        }
    }
}

/** 圆形液态玻璃按钮：渐变面 + 高光描边 */
@Composable
private fun GlassCircleButton(
    icon: Int,
    description: String,
    onClick: () -> Unit,
    enabled: Boolean = true,
    onClickLabel: String? = null,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    Box(
        modifier = Modifier
            .size(46.dp)
            .clip(CircleShape)
            .background(
                Brush.verticalGradient(
                    0f to ink.copy(alpha = 0.18f),
                    0.55f to ink.copy(alpha = 0.10f),
                    1f to ink.copy(alpha = 0.05f),
                ),
            )
            .border(1.dp, ink.copy(alpha = 0.20f), CircleShape)
            .clickable(enabled = enabled, onClickLabel = onClickLabel ?: description, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Icon(
            painter = painterResource(icon),
            contentDescription = description,
            tint = ink.copy(alpha = if (enabled) 1f else 0.5f),
            modifier = Modifier.size(20.dp),
        )
    }
}

/** 绿色液态玻璃发送按钮（比圆形按钮矮一点、宽一点） */
@Composable
private fun GlassSendButton(onClick: () -> Unit) {
    val sendGreen = Color(0xFF2FBE6E)
    val onSend = Color.White
    Box(
        modifier = Modifier
            .width(64.dp)
            .height(40.dp)
            .clip(RoundedCornerShape(12.dp))
            .background(
                Brush.verticalGradient(
                    0f to sendGreen.copy(alpha = 0.95f),
                    1f to sendGreen.copy(alpha = 0.72f),
                ),
            )
            .border(1.dp, onSend.copy(alpha = 0.26f), RoundedCornerShape(12.dp))
            .clickable(onClickLabel = stringResource(R.string.chat_send), onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text = stringResource(R.string.chat_send),
            fontSize = 13.sp,
            fontWeight = FontWeight.SemiBold,
            color = onSend,
        )
    }
}

/**
 * 液态玻璃录音浮层：
 * - VOICE：绿色气泡 + 波形，下方「取消 / 转文字」两块玻璃；
 * - EDIT：键盘模式长按输入框，灰色气泡（有识别结果就显示文字），下方「取消 / 编辑」。
 * 上滑气泡变红（EDIT 保持灰）且左侧取消区点亮；松手正常则回填输入框。
 */
@Composable
private fun VoiceHoldOverlay(
    phase: VoicePhase,
    kind: VoiceKind,
    partial: String,
    level: Float,
    cancelArmed: Boolean,
    auto: Boolean = false,
    onAutoStop: () -> Unit = {},
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val onVoice = Color.White
    val green = Color(0xFF2FBE6E)
    val red = Color(0xFFFA5151)
    val editTint = Color(0xFF3A3A3C)
    val bubbleTint = when {
        cancelArmed && kind == VoiceKind.VOICE -> red
        kind == VoiceKind.EDIT -> editTint
        else -> green
    }
    val shape = RoundedCornerShape(18.dp)
    val showText = kind == VoiceKind.EDIT && partial.isNotBlank()
    val tapSource = remember { MutableInteractionSource() }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black.copy(alpha = 0.38f))
            .clickable(
                enabled = auto,
                interactionSource = tapSource,
                indication = null,
            ) { onAutoStop() },
    ) {
        Column(
            modifier = Modifier
                .align(Alignment.BottomCenter)
                .padding(bottom = 420.dp)
                .padding(horizontal = 24.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            if (phase == VoicePhase.PREPARING) {
                Row(
                    modifier = Modifier
                        .clip(RoundedCornerShape(20.dp))
                        .background(
                            Brush.verticalGradient(
                                0f to ink.copy(alpha = 0.20f),
                                1f to ink.copy(alpha = 0.08f),
                            ),
                        )
                        .border(1.dp, onVoice.copy(alpha = 0.22f), RoundedCornerShape(20.dp))
                        .padding(horizontal = 18.dp, vertical = 12.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    CircularProgressIndicator(
                        strokeWidth = 2.dp,
                        color = onVoice,
                        modifier = Modifier.size(16.dp),
                    )
                    Spacer(Modifier.width(10.dp))
                    Text(
                        text = stringResource(R.string.voice_preparing),
                        fontSize = 12.5.sp,
                        color = onVoice.copy(alpha = 0.9f),
                    )
                }
            } else {
                Box(
                    modifier = Modifier
                        .widthIn(min = 156.dp, max = 280.dp)
                        .height(if (showText) 88.dp else 58.dp)
                        .clip(shape)
                        .background(
                            Brush.verticalGradient(
                                0f to bubbleTint.copy(alpha = 0.92f),
                                1f to bubbleTint.copy(alpha = 0.58f),
                            ),
                        )
                        .border(1.dp, onVoice.copy(alpha = 0.30f), shape)
                        .padding(horizontal = 16.dp),
                    contentAlignment = Alignment.Center,
                ) {
                    if (showText) {
                        Text(
                            text = partial,
                            fontSize = 16.sp,
                            lineHeight = 22.sp,
                            color = onVoice,
                            maxLines = 3,
                            overflow = TextOverflow.Ellipsis,
                            textAlign = TextAlign.Center,
                        )
                    } else {
                        VoiceWaveform(level = level, color = onVoice)
                    }
                }
                Canvas(modifier = Modifier.size(width = 18.dp, height = 9.dp)) {
                    val path = Path().apply {
                        moveTo(0f, 0f)
                        lineTo(size.width, 0f)
                        lineTo(size.width / 2f, size.height)
                        close()
                    }
                    drawPath(path, bubbleTint.copy(alpha = 0.82f))
                }
                Spacer(Modifier.height(12.dp))
                Text(
                    text = if (auto) {
                        "点一下结束并发送 · 返回键取消"
                    } else {
                        stringResource(
                            when {
                                cancelArmed -> R.string.voice_hold_cancel_hint
                                kind == VoiceKind.EDIT -> R.string.voice_hint_edit
                                else -> R.string.voice_hold_hint
                            },
                        )
                    },
                    fontSize = 13.sp,
                    color = onVoice.copy(alpha = 0.9f),
                )
            }
        }

        if (!auto) {
            Row(
                modifier = Modifier
                    .align(Alignment.BottomCenter)
                    .navigationBarsPadding()
                    .fillMaxWidth()
                    .padding(horizontal = 20.dp)
                    .padding(bottom = 22.dp),
                horizontalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                VoiceZone(
                    label = stringResource(R.string.voice_zone_cancel),
                    active = cancelArmed,
                )
                VoiceZone(
                    label = stringResource(
                        if (kind == VoiceKind.EDIT) R.string.voice_zone_edit else R.string.voice_zone_transcribe,
                    ),
                    active = !cancelArmed,
                )
            }
        }
    }
}

@Composable
private fun RowScope.VoiceZone(label: String, active: Boolean) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val activeInk = Color(0xFF141416)
    val shape = RoundedCornerShape(26.dp)
    Box(
        modifier = Modifier
            .weight(1f)
            .height(54.dp)
            .clip(shape)
            .background(
                if (active) {
                    Brush.verticalGradient(
                        0f to Color.White.copy(alpha = 0.94f),
                        1f to Color.White.copy(alpha = 0.80f),
                    )
                } else {
                    Brush.verticalGradient(
                        0f to ink.copy(alpha = 0.16f),
                        1f to ink.copy(alpha = 0.08f),
                    )
                },
            )
            .border(1.dp, if (active) Color.Transparent else ink.copy(alpha = 0.18f), shape),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text = label,
            fontSize = 14.sp,
            color = if (active) activeInk else ink.copy(alpha = 0.86f),
        )
    }
}

/** 录音波形：13 根竖条，高度随音量抖动 */
@Composable
private fun VoiceWaveform(level: Float, color: Color) {
    val normalized = level.coerceIn(0f, 1f)
    Canvas(modifier = Modifier.width(116.dp).height(22.dp)) {
        val factors = listOf(0.34f, 0.62f, 0.9f, 0.5f, 0.78f, 0.42f, 0.86f, 0.55f, 0.7f, 0.4f, 0.8f, 0.5f, 0.64f)
        val gap = size.width * 0.045f
        val barWidth = (size.width - gap * (factors.size - 1)) / factors.size
        factors.forEachIndexed { index, factor ->
            val height = size.height * (0.16f + 0.84f * normalized * factor)
            drawRoundRect(
                color = color.copy(alpha = 0.92f),
                topLeft = Offset(index * (barWidth + gap), size.height - height),
                size = Size(barWidth, height),
                cornerRadius = CornerRadius(barWidth / 2f),
            )
        }
    }
}

/**
 * 录音权限引导弹窗：先说清楚用途（本机识别、不上传），再给「去开启 / 去系统设置」。
 * 用户要求点麦克风时没权限必须弹窗引导跳转，而不是只闪一条 Toast。
 */
@Composable
private fun VoicePermissionDialog(
    permanentlyDenied: Boolean,
    onConfirm: () -> Unit,
    onDismiss: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val sub = Color(palette.textSecondary)
    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black.copy(alpha = 0.50f))
            .clickable(onClickLabel = stringResource(R.string.voice_permission_cancel), onClick = onDismiss),
        contentAlignment = Alignment.Center,
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 28.dp)
                .clip(RoundedCornerShape(22.dp))
                .background(Color(palette.backgroundStops.last().argb).copy(alpha = 0.98f))
                .border(1.dp, Color(palette.textPrimary).copy(alpha = 0.14f), RoundedCornerShape(22.dp))
                .clickable(enabled = false) {}
                .padding(20.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Icon(
                    painter = painterResource(R.drawable.ic_mic),
                    contentDescription = null,
                    tint = ink,
                    modifier = Modifier.size(20.dp),
                )
                Spacer(Modifier.width(10.dp))
                Text(
                    text = stringResource(R.string.voice_permission_title),
                    fontSize = 16.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = ink,
                )
            }
            Text(
                text = stringResource(
                    if (permanentlyDenied) R.string.voice_permission_denied_hint
                    else R.string.voice_permission_rationale
                ),
                fontSize = 13.sp,
                lineHeight = 20.sp,
                color = sub,
            )
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.End,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Box(
                    modifier = Modifier
                        .clip(RoundedCornerShape(12.dp))
                        .clickable(onClick = onDismiss)
                        .padding(horizontal = 14.dp, vertical = 10.dp),
                ) {
                    Text(
                        text = stringResource(R.string.voice_permission_cancel),
                        fontSize = 13.sp,
                        color = sub,
                    )
                }
                Spacer(Modifier.width(8.dp))
                Box(
                    modifier = Modifier
                        .clip(RoundedCornerShape(12.dp))
                        .background(Color(palette.primary).copy(alpha = 0.92f))
                        .clickable(onClick = onConfirm)
                        .padding(horizontal = 16.dp, vertical = 10.dp),
                ) {
                    Text(
                        text = stringResource(
                            if (permanentlyDenied) R.string.voice_permission_settings
                            else R.string.voice_permission_go
                        ),
                        fontSize = 13.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = Color(inkOn(palette.primary)),
                    )
                }
            }
        }
    }
}

/** 听写时的音量条（3 根，随 RMS 抖动，让用户知道麦克风在工作） */
@Composable
private fun VoiceLevelBars(level: Float, color: Color) {
    Canvas(modifier = Modifier.size(width = 18.dp, height = 14.dp)) {
        val normalized = level.coerceIn(0f, 1f)
        val gap = size.width * 0.16f
        val barWidth = (size.width - gap * 2) / 3f
        repeat(3) { index ->
            val factor = listOf(0.45f, 1f, 0.7f)[index]
            val height = size.height * (0.18f + 0.82f * normalized * factor)
            drawRoundRect(
                color = color.copy(alpha = 0.75f),
                topLeft = Offset(index * (barWidth + gap), size.height - height),
                size = Size(barWidth, height),
                cornerRadius = CornerRadius(barWidth / 2f),
            )
        }
    }
}

/** 语音模型下载/管理面板（首次使用时从设置或麦克风入口打开） */
@Composable
private fun VoiceModelSheet(
    state: VoiceModelManager.State,
    onDismiss: () -> Unit,
    onDownload: () -> Unit,
    onCancelDownload: () -> Unit,
    onDelete: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val sub = Color(palette.textSecondary)
    val accentInk = Color(highlightOnGlassCard(palette))
    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black.copy(alpha = 0.42f))
            .clickable(onClickLabel = stringResource(R.string.GoBack), onClick = onDismiss),
        contentAlignment = Alignment.BottomCenter,
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .navigationBarsPadding()
                .padding(12.dp)
                .clip(RoundedCornerShape(24.dp))
                .background(Color(palette.backgroundStops.last().argb).copy(alpha = 0.97f))
                .border(1.dp, Color(palette.textPrimary).copy(alpha = 0.12f), RoundedCornerShape(24.dp))
                .clickable(enabled = false) {}
                .padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            Box(
                modifier = Modifier
                    .padding(bottom = 6.dp)
                    .size(width = 36.dp, height = 4.dp)
                    .clip(RoundedCornerShape(2.dp))
                    .background(Color(palette.textPrimary).copy(alpha = 0.18f))
                    .align(Alignment.CenterHorizontally),
            )
            Text(
                text = stringResource(R.string.voice_input_title),
                fontSize = 15.sp,
                fontWeight = FontWeight.SemiBold,
                color = ink,
            )
            Text(
                text = stringResource(R.string.voice_input_desc),
                fontSize = 12.5.sp,
                lineHeight = 19.sp,
                color = sub,
            )
            when (state.status) {
                VoiceModelManager.Status.READY -> {
                    Text(
                        text = stringResource(R.string.voice_model_ready),
                        fontSize = 12.5.sp,
                        color = accentInk,
                    )
                    VoiceTextButton(
                        label = stringResource(R.string.voice_model_delete),
                        color = sub,
                        onClick = onDelete,
                    )
                }

                VoiceModelManager.Status.DOWNLOADING -> {
                    Box(
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(6.dp)
                            .clip(RoundedCornerShape(3.dp))
                            .background(Color(palette.textPrimary).copy(alpha = 0.10f)),
                    ) {
                        Box(
                            modifier = Modifier
                                .fillMaxWidth(state.progress)
                                .height(6.dp)
                                .background(Color(palette.primary).copy(alpha = 0.85f)),
                        )
                    }
                    Text(
                        text = stringResource(
                            R.string.voice_model_downloading,
                            (state.progress * 100).toInt(),
                        ),
                        fontSize = 12.sp,
                        color = sub,
                    )
                    VoiceTextButton(
                        label = stringResource(R.string.voice_model_cancel),
                        color = sub,
                        onClick = onCancelDownload,
                    )
                }

                VoiceModelManager.Status.FAILED -> {
                    Text(
                        text = stringResource(
                            R.string.voice_model_failed,
                            state.error.orEmpty(),
                        ),
                        fontSize = 12.5.sp,
                        color = sub,
                    )
                    VoicePrimaryButton(
                        label = stringResource(R.string.voice_model_retry),
                        onClick = onDownload,
                    )
                }

                VoiceModelManager.Status.MISSING -> {
                    Text(
                        text = stringResource(R.string.voice_model_size),
                        fontSize = 12.5.sp,
                        color = sub,
                    )
                    VoicePrimaryButton(
                        label = stringResource(R.string.voice_model_download),
                        onClick = onDownload,
                    )
                }
            }
        }
    }
}

@Composable
private fun VoicePrimaryButton(label: String, onClick: () -> Unit) {
    val palette = LocalCatClawPalette.current
    Box(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(14.dp))
            .background(Color(palette.primary).copy(alpha = 0.90f))
            .clickable(onClick = onClick)
            .padding(vertical = 12.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text = label,
            fontSize = 13.5.sp,
            fontWeight = FontWeight.SemiBold,
            color = Color(inkOn(palette.primary)),
        )
    }
}

@Composable
private fun VoiceTextButton(label: String, color: Color, onClick: () -> Unit) {
    Box(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(12.dp))
            .clickable(onClick = onClick)
            .padding(vertical = 10.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(text = label, fontSize = 12.5.sp, color = color)
    }
}


/**
 * ＋ 面板：相册 / 拍照 / 文件 / 语音通话四个真实入口 + 本对话（权限 / 计划模式）。
 *
 * 面板由 [ChatPlusHost] 在 CatClawRoot 根层绘制，和播放页「更多」菜单同级；
 * 这里直接用那套 liquidGlass，不再自己录 backdrop / 拼模糊。
 */
@Composable
private fun PlusPanel(
    policy: AgentRunPolicy,
    onPermissionChange: (AgentPermission) -> Unit,
    onPlanChange: (Boolean) -> Unit,
    onTile: (PlusTile) -> Unit,
    onDismiss: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val sub = Color(palette.textSecondary)
    val accent = Color(highlightOnGlassCard(palette))
    val permissionLabels = mapOf(
        AgentPermission.FULL to stringResource(R.string.chat_plus_perm_full),
        AgentPermission.LIBRARY to stringResource(R.string.chat_plus_perm_workspace),
        AgentPermission.READ_ONLY to stringResource(R.string.chat_plus_perm_readonly),
    )
    val tiles = listOf(
        PlusTileSpec(PlusTile.ALBUM, R.drawable.ic_photo, R.string.chat_plus_album, palette.primary),
        PlusTileSpec(PlusTile.CAMERA, R.drawable.ic_camera, R.string.chat_plus_camera, palette.primaryLight),
        PlusTileSpec(PlusTile.FILE, R.drawable.ic_nav_folder, R.string.chat_plus_file, palette.accent),
        PlusTileSpec(PlusTile.CALL, R.drawable.ic_call, R.string.chat_plus_call, palette.primary),
    )
    var permissionOpen by remember { mutableStateOf(false) }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black.copy(alpha = 0.40f))
            .clickable(onClickLabel = stringResource(R.string.chat_back), onClick = onDismiss),
        contentAlignment = Alignment.BottomCenter,
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .navigationBarsPadding()
                .padding(horizontal = 10.dp, vertical = 12.dp)
                .liquidGlass(palette = palette, corner = 28)
                .clickable(enabled = false) {}
                .padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(2.dp),
        ) {
            Box(
                modifier = Modifier
                    .padding(bottom = 14.dp)
                    .size(width = 36.dp, height = 4.dp)
                    .clip(RoundedCornerShape(2.dp))
                    .background(ink.copy(alpha = 0.20f))
                    .align(Alignment.CenterHorizontally),
            )

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(4.dp),
            ) {
                tiles.forEach { spec ->
                    PlusTileItem(
                        spec = spec,
                        modifier = Modifier.weight(1f),
                        onClick = { onTile(spec.tile) },
                    )
                }
            }

            Text(
                text = stringResource(R.string.chat_plus_section_chat),
                fontSize = 12.sp,
                color = sub,
                modifier = Modifier.padding(top = 18.dp, bottom = 8.dp, start = 2.dp),
            )
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .glassCard(palette = palette, corner = 18),
            ) {
                PlusPanelRow(
                    label = stringResource(R.string.chat_plus_permission),
                    value = permissionLabels.getValue(policy.permission),
                    chevron = if (permissionOpen) "\u2303" else "\u2304",
                    onClick = { permissionOpen = !permissionOpen },
                )
                if (permissionOpen) {
                    Column(
                        modifier = Modifier
                            .fillMaxWidth()
                            .padding(start = 8.dp, end = 8.dp, bottom = 8.dp),
                    ) {
                        AgentPermission.entries.forEach { permission ->
                            val selected = permission == policy.permission
                            Row(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .clip(RoundedCornerShape(12.dp))
                                    .background(
                                        if (selected) Color(palette.primary).copy(alpha = 0.12f)
                                        else Color.Transparent,
                                    )
                                    .clickable {
                                        onPermissionChange(permission)
                                        permissionOpen = false
                                    }
                                    .padding(horizontal = 12.dp, vertical = 11.dp),
                                verticalAlignment = Alignment.CenterVertically,
                            ) {
                                Text(
                                    text = permissionLabels.getValue(permission),
                                    fontSize = 13.5.sp,
                                    fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal,
                                    color = if (selected) accent else ink,
                                )
                                Spacer(Modifier.weight(1f))
                                if (selected) Text("\u2713", fontSize = 13.sp, color = accent)
                            }
                        }
                    }
                }
                PlusPanelRow(
                    label = stringResource(R.string.chat_plus_plan),
                    value = null,
                    onClick = { onPlanChange(!policy.planMode) },
                    trailing = {
                        Switch(
                            checked = policy.planMode,
                            onCheckedChange = onPlanChange,
                            colors = SwitchDefaults.colors(
                                checkedThumbColor = Color(palette.primary),
                                checkedTrackColor = Color(palette.primary).copy(alpha = 0.32f),
                                uncheckedThumbColor = Color(palette.textSecondary),
                                uncheckedTrackColor = ink.copy(alpha = 0.18f),
                            ),
                        )
                    },
                )
            }

            Text(
                text = stringResource(R.string.chat_plus_local_note),
                fontSize = 10.5.sp,
                lineHeight = 15.sp,
                color = sub.copy(alpha = 0.75f),
                modifier = Modifier.padding(top = 12.dp, start = 2.dp, end = 2.dp),
            )
        }
    }
}

private data class PlusTileSpec(
    val tile: PlusTile,
    val icon: Int,
    val label: Int,
    val tint: Long,
)

@Composable
private fun PlusTileItem(spec: PlusTileSpec, modifier: Modifier, onClick: () -> Unit) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val tint = Color(spec.tint)
    val shape = RoundedCornerShape(18.dp)
    Column(
        modifier = modifier
            .clip(RoundedCornerShape(16.dp))
            .clickable(onClickLabel = stringResource(spec.label), onClick = onClick)
            .padding(vertical = 4.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Box(
            modifier = Modifier
                .size(56.dp)
                .clip(shape)
                .background(
                    Brush.linearGradient(
                        listOf(
                            tint.copy(alpha = 0.30f),
                            ink.copy(alpha = 0.05f),
                            tint.copy(alpha = 0.10f),
                        ),
                    ),
                )
                .background(
                    Brush.verticalGradient(
                        0f to ink.copy(alpha = 0.16f),
                        0.45f to Color.Transparent,
                    ),
                )
                .border(
                    1.dp,
                    Brush.linearGradient(
                        listOf(
                            ink.copy(alpha = 0.30f),
                            tint.copy(alpha = 0.22f),
                            ink.copy(alpha = 0.06f),
                        ),
                    ),
                    shape,
                ),
            contentAlignment = Alignment.Center,
        ) {
            Icon(
                painter = painterResource(spec.icon),
                contentDescription = stringResource(spec.label),
                tint = ink,
                modifier = Modifier.size(24.dp),
            )
        }
        Spacer(Modifier.height(7.dp))
        Text(
            text = stringResource(spec.label),
            fontSize = 11.5.sp,
            color = ink,
            maxLines = 1,
        )
    }
}

@Composable
private fun PlusPanelRow(
    label: String,
    value: String?,
    onClick: () -> Unit,
    chevron: String = "›",
    trailing: (@Composable () -> Unit)? = null,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val sub = Color(palette.textSecondary)
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clickable(onClick = onClick)
            .padding(horizontal = 14.dp, vertical = 15.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(text = label, fontSize = 15.sp, color = ink)
        Spacer(Modifier.weight(1f))
        if (value != null) {
            Text(text = value, fontSize = 12.5.sp, color = sub)
            Spacer(Modifier.width(4.dp))
            Text(text = chevron, fontSize = 16.sp, color = sub.copy(alpha = 0.7f))
        } else {
            trailing?.invoke()
        }
    }
}

private fun copyToClipboard(context: Context, content: String) {
    val manager = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
    manager.setPrimaryClip(ClipData.newPlainText("Yuki", content))
    Toast.makeText(context, context.getString(R.string.chat_copied), Toast.LENGTH_SHORT).show()
}
