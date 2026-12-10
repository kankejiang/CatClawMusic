package com.catclaw.music.kt.ui

import java.io.File
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * 聊天页重构（2026-12，参考 DSH Go 的文档式对话）的源码门禁。
 *
 * 用户当时的三个明确要求：
 *  1. 双方都要有头像，Yuki 换新头像；
 *  2. 迷你播放器放在输入框上方；
 *  3. 用户自定义头像后续再做（数据通路先留着）。
 * 这三条都属于「只有真机看截图才能发现」的视觉/结构约定，写成测试防止以后重构时悄悄丢掉。
 */
class ChatPageTest {

    private val root: File by lazy {
        var dir: File? = File(".").absoluteFile
        while (dir != null && !File(dir, "app/src/main/kotlin").isDirectory) dir = dir.parentFile
        require(dir != null) { "从 ${File(".").absolutePath} 往上找不到仓库根" }
        dir
    }

    private fun source(relative: String) = File(root, relative).readText()

    private val chatScreen by lazy {
        source("app/src/main/kotlin/com/catclaw/music/kt/ui/chat/ChatScreen.kt")
    }

    @Test
    fun `聊天页双方都有头像`() {
        assertTrue("Yuki 侧头像（新头像）丢了", chatScreen.contains("YukiAvatar("))
        assertTrue("用户侧头像丢了（用户要求双方都有头像）", chatScreen.contains("UserAvatar("))
        // 头像要分别出现在「消息行」和「顶栏」里，而不是只在一处
        assertTrue(
            "消息行里 Yuki 头像应至少出现一次",
            chatScreen.substringAfter("private fun ChatMessageRow").contains("YukiAvatar("),
        )
        assertTrue(
            "消息行里用户头像应至少出现一次",
            chatScreen.substringAfter("private fun ChatMessageRow").contains("UserAvatar("),
        )
    }

    @Test
    fun `迷你播放器在输入框上方`() {
        val dock = chatScreen.substringAfter("private fun ChatDock(")
        val miniAt = dock.indexOf("ChatMiniPlayer(")
        val composerAt = dock.indexOf("ChatComposer(")
        assertTrue("聊天页要带迷你播放器", miniAt >= 0)
        assertTrue("聊天页要有输入框", composerAt >= 0)
        assertTrue("迷你播放器必须在输入框上方（先声明先布局）", miniAt < composerAt)
    }

    /**
     * 语音输入（2026-12，抄 DSH Go）：输入框为空时发送键变麦克风、模型首次下载、
     * 下载面板和设置卡都在。素材缺失或忘记接某处时这条会报。
     */
    @Test
    fun `语音输入入口与模型下载链路齐全`() {
        assertTrue("聊天页要有麦克风入口", chatScreen.contains("R.string.voice_mic"))
        assertTrue("要有语音模型下载面板", chatScreen.contains("VoiceModelSheet("))
        assertTrue("要把识别结果回填输入框", chatScreen.contains("voicePartial"))

        val model = File(root, "app/src/main/kotlin/com/catclaw/music/kt/ui/chat/voice/VoiceModelManager.kt").readText()
        assertTrue("模型下载源要指向可用的镜像", model.contains("hf-mirror.com"))
        assertTrue("sherpa-onnx streaming zipformer 模型", model.contains("encoder-epoch-99-avg-1.int8.onnx"))
        assertTrue("要支持断点续传", model.contains("Range"))
        assertTrue("要能删除模型", model.contains("fun delete()"))

        val controller = File(root, "app/src/main/kotlin/com/catclaw/music/kt/ui/chat/voice/VoiceInputController.kt").readText()
        assertTrue("要用 sherpa 在线识别器", controller.contains("OnlineRecognizer("))
        assertTrue("录音采样率必须是 16000", controller.contains("SAMPLE_RATE = 16000"))

        val settings = File(root, "app/src/main/kotlin/com/catclaw/music/kt/ui/settings/AiSettingsScreen.kt").readText()
        assertTrue("设置里要有语音模型卡", settings.contains("VoiceInputCard("))
    }

    /** ＋ 面板的四个入口与两项策略都必须是真实能力；生成与手机操控已按需求移除。 */
    @Test
    fun `加号面板全部接入真实功能`() {
        assertTrue("相册应走系统选择器", chatScreen.contains("ActivityResultContracts.GetContent()"))
        assertTrue("拍照应走相机预览结果", chatScreen.contains("ActivityResultContracts.TakePicturePreview()"))
        assertTrue("文件应走 SAF", chatScreen.contains("ActivityResultContracts.OpenDocument()"))
        assertFalse("生成功能应已移除", chatScreen.contains("GenerateImageSheet("))
        assertTrue("通话应创建语音通话会话", chatScreen.contains("VoiceCallSession("))
        assertTrue("权限应写入 Agent 策略", chatScreen.contains("viewModel::setPermission"))
        assertTrue("计划模式应写入 Agent 策略", chatScreen.contains("viewModel::setPlanMode"))
        assertFalse("手机操控/确认方式应已移除", chatScreen.contains("chat_plus_section_phone"))
        assertTrue("权限应展开下拉菜单", chatScreen.contains("permissionOpen"))
        assertTrue("面板应登记到根层", chatScreen.contains("setChatPlusRequest"))
        assertTrue("根层应渲染 ChatPlusHost", source("app/src/main/kotlin/com/catclaw/music/kt/ui/CatClawRoot.kt").contains("ChatPlusHost()"))
        assertTrue("计划卡应显示在聊天页", chatScreen.contains("ChatPlanCard("))
        assertTrue("计划批准应走 ViewModel", chatScreen.contains("viewModel::approvePlan"))
        assertFalse("权限不应再点击循环切换", chatScreen.contains("values.indexOf(policy.permission) + 1"))
        assertFalse("不能再保留未接入 Toast", chatScreen.contains("chat_plus_unsupported"))
        assertFalse("不能再保留未接入角标", chatScreen.contains("chat_plus_unavailable_badge"))

        val loader = source("app/src/main/kotlin/com/catclaw/music/kt/ui/chat/ChatAttachmentLoader.kt")
        assertTrue("图片应转成 data URL", loader.contains("data:image/jpeg;base64"))
        assertTrue("PDF 应渲染页面", loader.contains("PdfRenderer("))
        assertTrue("Office 文档应提取正文", loader.contains("ZipInputStream("))
    }

    /** 写操作确认必须真的卡住工具执行，而不是只改一个本地 UI 状态。 */
    @Test
    fun `工具确认会挂起等待用户决定`() {
        val viewModel = source("app/src/main/kotlin/com/catclaw/music/kt/ui/chat/ChatViewModel.kt")
        assertTrue("Agent 应提供确认回调", viewModel.contains("agent.approvalHandler ="))
        assertTrue("确认结果应完成等待中的请求", viewModel.contains("approvalResult?.complete(approved)"))
        assertTrue("聊天页应展示确认面板", chatScreen.contains("ToolApprovalSheet("))

        val policy = source("core/src/main/kotlin/com/catclaw/music/kt/core/ai/AgentRunPolicy.kt")
        assertTrue("权限应真实过滤工具", policy.contains("fun allows(tool: AgentTool)"))
        assertTrue("确认方式应区分每次与本任务", policy.contains("enum class AgentConfirmation") && policy.contains("TASK,"))
    }

    @Test
    fun `用户自定义头像的数据通路已预留`() {
        val avatar = source("app/src/main/kotlin/com/catclaw/music/kt/ui/chat/ChatAvatar.kt")
        assertTrue("要有用户头像 URI 的持久化存储", avatar.contains("class ChatAvatarStore") || avatar.contains("object ChatAvatarStore"))
        assertTrue("要有 save(context, uri) 给后续设置页调用", avatar.contains("fun save(context: Context, uri: String?)"))
        assertTrue("默认头像要能回落到程序画的占位", avatar.contains("DefaultUserAvatar"))
    }

    @Test
    fun `全局悬浮球由同一个系统窗口承载`() {
        val rootScreen = source("app/src/main/kotlin/com/catclaw/music/kt/ui/CatClawRoot.kt")
        val overlay = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallOverlay.kt")
        val face = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallFace.kt")
        assertFalse("不能再挂第二颗应用内悬浮球", rootScreen.contains("FloatingAssistantBallHost("))
        assertTrue("全局球使用同一份 EVA 贴纸资源", overlay.contains("AnimatedImageDrawable") && face.contains("eva_idle_left"))
        assertTrue("进入前台也要显示全局球", overlay.contains("fun onAppForeground()") && overlay.contains("show(context)"))
        assertTrue("全局球必须是系统悬浮窗", overlay.contains("TYPE_APPLICATION_OVERLAY"))
        assertTrue("聊天页仍共用同一个 ChatViewModel", rootScreen.contains("val chatViewModel: ChatViewModel = hiltViewModel()"))
        val search = source("app/src/main/kotlin/com/catclaw/music/kt/ui/screen/SearchScreen.kt")
        assertTrue("聊天页要接收共享 ViewModel", search.contains("ChatScreen(onBack = { chatMode = false }, viewModel = chatViewModel)"))
    }

    @Test
    fun `应用外录音要有麦克风前台服务`() {
        val manifest = File(root, "app/src/main/AndroidManifest.xml").readText()
        val service = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallOverlayService.kt")
        val overlay = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingVoiceOverlay.kt")
        assertTrue("要声明麦克风前台服务权限", manifest.contains("FOREGROUND_SERVICE_MICROPHONE"))
        assertTrue("要注册 microphone 类型服务", manifest.contains("FloatingBallOverlayService") && manifest.contains("foregroundServiceType=\"microphone\""))
        assertTrue("服务要调用 startForeground 和 microphone 类型", service.contains("ServiceCompat.startForeground") && service.contains("FOREGROUND_SERVICE_TYPE_MICROPHONE"))
        assertTrue("开悬浮窗时启动保活服务", service.contains("fun sync(") && overlay.contains("FloatingBallOverlayService.sync(app)"))
    }

    @Test
    fun `全局悬浮球支持长按进语音`() {
        val overlay = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallOverlay.kt")
        val activity = source("app/src/main/kotlin/com/catclaw/music/kt/MainActivity.kt")
        val chat = source("app/src/main/kotlin/com/catclaw/music/kt/ui/chat/ChatScreen.kt")
        assertTrue("系统悬浮球要单独识别长按", overlay.contains("postDelayed") && overlay.contains("LONG_PRESS"))
        val voice = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingVoiceOverlay.kt")
        assertTrue("长按要开半圆语音菜单", overlay.contains("startVoiceMenu(") && overlay.contains("FloatingVoiceRadialMenu.show("))
        assertTrue("语音页必须是半透明系统悬浮窗", voice.contains("TYPE_APPLICATION_OVERLAY") && voice.contains("PANEL_ALPHA"))
        assertTrue("语音页要有听写和对话链路", voice.contains("renderListening") && voice.contains("askAi"))
        assertTrue("外部语音 Agent 要能注入", File(root, "app/src/main/kotlin/com/catclaw/music/kt/di/FloatingVoiceAgentModule.kt").isFile)
    }

    @Test
    fun `AI 设置里能开启全局悬浮球并申请悬浮窗权限`() {
        val manifest = File(root, "app/src/main/AndroidManifest.xml").readText()
        val overlay = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallOverlay.kt")
        val setting = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallOverlaySetting.kt")
        val ai = source("app/src/main/kotlin/com/catclaw/music/kt/ui/settings/AiSettingsScreen.kt")
        val chat = source("app/src/main/kotlin/com/catclaw/music/kt/ui/chat/ChatScreen.kt")
        val prefs = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallPreferences.kt")
        assertTrue("要声明 SYSTEM_ALERT_WINDOW", manifest.contains("SYSTEM_ALERT_WINDOW"))
        assertTrue("要用系统悬浮窗", overlay.contains("TYPE_APPLICATION_OVERLAY") && overlay.contains("OverlayPermission.granted"))
        assertTrue("应用外悬浮球要能拖动吸附", overlay.contains("snapToEdge") && overlay.contains("ACTION_MOVE"))
        assertTrue("前台后台都要显示同一颗全局球", overlay.contains("onAppBackground") && overlay.contains("onAppForeground") && overlay.contains("FloatingBallPreferences.enabled.value"))
        assertTrue("开关要申请悬浮窗权限", setting.contains("OverlayPermission.requestIntent") && setting.contains("setSystemEnabled"))
        assertTrue("AI 设置里要有这个功能", ai.contains("SystemFloatingBallSettingRow(card = true)"))
        assertTrue("快捷设置里也能开关", chat.contains("SystemFloatingBallSettingRow()"))
        assertTrue("系统悬浮球开关要持久化", prefs.contains("systemEnabled") && prefs.contains("KEY_SYSTEM_ENABLED"))
    }

    @Test
    fun `聊天页右上角有 AI 快捷设置和悬浮球开关`() {
        val chat = source("app/src/main/kotlin/com/catclaw/music/kt/ui/chat/ChatScreen.kt")
        val prefs = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallPreferences.kt")
        val overlay = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallOverlay.kt")
        assertTrue("聊天页要有设置入口", chat.contains("ChatSettingsTile") && chat.contains("AiQuickSettingsDialog"))
        assertTrue("快捷设置要能开关悬浮球", chat.contains("悬浮球") && chat.contains("FloatingBallPreferences.setEnabled"))
        assertTrue("设置入口要能进 AI 设置", chat.contains("AiSettingsScreen") && chat.contains("AI 服务与模型"))
        assertTrue("设置入口要能进语音模型", chat.contains("语音模型") && chat.contains("voiceSheet = true"))
        assertTrue("悬浮球开关要持久化", prefs.contains("SharedPreferences") && prefs.contains("fun setEnabled"))
        assertTrue("根层不再挂第二颗球", !source("app/src/main/kotlin/com/catclaw/music/kt/ui/CatClawRoot.kt").contains("FloatingAssistantBallHost("))
        assertTrue("全局球按同一个开关显示", overlay.contains("FloatingBallPreferences.enabled.value"))
    }

    @Test
    fun `全局 EVA 悬浮球会按播放状态换表情并吸附边缘`() {
        val overlay = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallOverlay.kt")
        val face = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallFace.kt")
        assertTrue("要用 AnimatedImageDrawable 播放 GIF", overlay.contains("AnimatedImageDrawable"))
        assertTrue("GIF 要从 drawable 解码", overlay.contains("ImageDecoder.decodeDrawable"))
        assertTrue("悬浮球要缩小到 46dp", overlay.contains("SIZE_DP = 46"))
        assertTrue("全局球拖完要吸附屏幕边缘", overlay.contains("snapToEdge") && overlay.contains("ValueAnimator"))
        assertTrue("左右位置要运行时镜像", overlay.contains("image.scaleX"))
        assertTrue("上下文表情资源都要存在", listOf("eva_idle_left", "eva_listen_left", "eva_connecting", "eva_happy", "eva_greet_left", "eva_music", "eva_announce", "eva_look_left_right").all { File(root, "app/src/main/res/drawable-nodpi/$it.gif").isFile })
    }

    @Test
    fun `Yuki 新头像资源已替换`() {
        val png = File(root, "app/src/main/res/drawable-nodpi/avatar_yuki.png")
        assertTrue("Yuki 头像资源不存在", png.isFile)
        // 新头像是 512×512 插画，压缩后也远大于旧版的小图标；防止又被换回占位图
        assertTrue("Yuki 头像资源太小，可能被换回旧图/占位图", png.length() > 100_000)
        assertTrue("聊天页要引用 avatar_yuki", chatScreen.contains("R.drawable.avatar_yuki") || source("app/src/main/kotlin/com/catclaw/music/kt/ui/chat/ChatAvatar.kt").contains("R.drawable.avatar_yuki"))
    }

    @Test
    fun `全局球会使用全部 EVA 表情`() {
        val face = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallFace.kt")
        val overlay = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallOverlay.kt")
        val viewModel = source("app/src/main/kotlin/com/catclaw/music/kt/ui/chat/ChatViewModel.kt")
        val files = File(root, "app/src/main/res/drawable-nodpi")
            .listFiles { f -> f.name.startsWith("eva_") && f.name.endsWith(".gif") }
            .orEmpty()
        assertTrue("应打包 35 张 eva-36 表情，实际 ${files.size}", files.size == 35)
        files.forEach { file ->
            val res = file.nameWithoutExtension
            assertTrue("表情资源没有接进状态机：$res", face.contains("R.drawable.$res"))
        }
        assertTrue("点击只随机换情绪表情，不打开聊天", overlay.contains("FloatingBallFace.randomEmotion()") && !overlay.contains("postDelayed({ openChat(context, startVoice = false) }"))
        assertTrue("长按要换倾听表情", overlay.contains("FloatingBallFace.listen("))
        assertTrue("播放中要换音乐表情", overlay.contains("EvaMoods.MUSIC"))
        assertTrue("左右方向要运行时镜像", overlay.contains("image.scaleX"))
        assertTrue("待机要随机轮换全部表情", face.contains("randomVariation") && overlay.contains("randomVariation"))
        assertTrue("聊天思考/回复要驱动表情", viewModel.contains("FloatingBallFace.thinking()") && viewModel.contains("FloatingBallFace.happy()"))
    }

    @Test
    fun `全局球在应用内外共用同一份位置`() {
        val overlay = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallOverlay.kt")
        val prefs = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallPreferences.kt")
        val face = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallFace.kt")
        assertTrue("全局球必须复用 EVA 贴纸资源", overlay.contains("AnimatedImageDrawable") && face.contains("eva_idle_left"))
        assertTrue("全局球读取同一份位置", overlay.contains("FloatingBallPreferences.systemPosition(app)"))
        assertTrue("拖动/退出时写回同一份位置", overlay.contains("savePosition(") && overlay.contains("FloatingBallPreferences.saveSystemPosition"))
        assertTrue("位置持久化键存在", prefs.contains("KEY_X_RATIO") && prefs.contains("KEY_Y_RATIO"))
    }

    @Test
    fun `全局悬浮球记住上次位置`() {
        val overlay = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallOverlay.kt")
        val prefs = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallPreferences.kt")
        assertTrue("悬浮球打开时没有读取保存位置", overlay.contains("FloatingBallPreferences.systemPosition(app)"))
        assertTrue("拖动/隐藏时没有保存位置", overlay.contains("savePosition(") && overlay.contains("FloatingBallPreferences.saveSystemPosition"))
        assertTrue("位置没有持久化键", prefs.contains("KEY_X_RATIO") && prefs.contains("KEY_Y_RATIO"))
        assertTrue("吸附后没有保存目标位置", overlay.contains("val startX = lp.x") && overlay.contains("lp.x = target"))
    }

    @Test
    fun `切换 tab 不会重复弹聊天`() {
        val search = source("app/src/main/kotlin/com/catclaw/music/kt/ui/screen/SearchScreen.kt")
        val launcher = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingAssistantBall.kt")
        assertTrue("聊天请求必须被消费掉", search.contains("FloatingAssistantLauncher.consumeChatRequest()"))
        assertTrue("离开发现页要关掉聊天态", search.contains("if (!active) chatMode = false"))
        assertTrue("launcher 要能清空一次性请求", launcher.contains("fun consumeChatRequest()"))
    }

    @Test
    fun `长按语音菜单是七个动作且按半圆对齐`() {
        val menu = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingVoiceRadialMenu.kt")
        val overlay = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallOverlay.kt")
        listOf("CANCEL", "EDIT", "PREVIOUS", "PLAY_PAUSE", "NEXT", "FAVORITE", "RECOGNIZE").forEach {
            assertTrue("缺少菜单动作 $it", menu.contains(it))
        }
        assertTrue("取消/识曲要在 270/90 垂直线上", menu.contains("270f") && menu.contains("90f"))
        assertTrue("播放在 180 水平线上", menu.contains("180f"))
        assertTrue("长按要启动半圆菜单", overlay.contains("FloatingVoiceRadialMenu.show("))
        assertTrue("松手要按选中项执行", overlay.contains("FloatingVoiceRadialMenu.selectedAction()"))
        assertTrue("未选中要直接发送语音", overlay.contains("sendVoiceText(") && overlay.contains("pendingSend"))
    }

    @Test
    fun `语音发送和编辑草稿都能进聊天`() {
        val root = source("app/src/main/kotlin/com/catclaw/music/kt/ui/CatClawRoot.kt")
        val launcher = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingAssistantBall.kt")
        val overlay = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallOverlay.kt")
        val menu = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingVoiceRadialMenu.kt")
        assertTrue("要消费一次性语音文本并等完整回复", root.contains("pendingVoiceText") && root.contains("chatViewModel.sendAndAwait(text)"))
        assertTrue("编辑要在悬浮层内弹输入框", overlay.contains("FloatingVoiceRadialMenu.showEditor(") && menu.contains("fun showEditor("))
        assertTrue("launcher 要留语音入口", launcher.contains("fun sendVoiceText("))
        assertTrue("回复要能送回悬浮球", launcher.contains("setVoiceReplyListener") && launcher.contains("deliverVoiceReply"))
        assertFalse("编辑不能再回填聊天草稿", launcher.contains("fun editDraft("))
        val voiceEffect = root.substringAfter("LaunchedEffect(FloatingAssistantLauncher.pendingVoiceText)")
            .substringBefore("LaunchedEffect(FloatingAssistantLauncher.lyricsRequest)")
        assertFalse("发送语音后不能自动打开聊天页", voiceEffect.contains("openChat()"))
        val sendBlock = overlay.substringAfter("private fun sendVoiceText(text: String)").substringBefore("private fun showVoiceEditor")
        assertFalse("发送语音后不能启动聊天 Activity", sendBlock.contains("openChat(context"))
    }


    @Test
    fun `语音回复气泡在 TTS 结束后自动关闭`() {
        val bubble = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingReplyBubble.kt")
        val overlay = source("app/src/main/kotlin/com/catclaw/music/kt/ui/FloatingBallOverlay.kt")
        assertTrue("气泡窗口不能抢触摸", bubble.contains("FLAG_NOT_TOUCHABLE"))
        assertTrue("回复文本要进入 TTS", bubble.contains("engine.speak(value)"))
        assertTrue("TTS 结束要关闭气泡", bubble.contains("withTimeoutOrNull") && bubble.contains("close()"))
        assertTrue("发送后要保持悬浮球", overlay.contains("showReplyBubble(context, text)"))
        assertTrue("回复要由 launcher 送回气泡", overlay.contains("FloatingAssistantLauncher.setVoiceReplyListener"))
    }

}
