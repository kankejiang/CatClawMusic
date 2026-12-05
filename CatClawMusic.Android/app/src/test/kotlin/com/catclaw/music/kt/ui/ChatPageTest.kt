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

    /** ＋ 面板的五个入口与三项策略都必须是真实能力，不能再弹「暂未接入」或保存无效开关。 */
    @Test
    fun `加号面板全部接入真实功能`() {
        assertTrue("相册应走系统选择器", chatScreen.contains("ActivityResultContracts.GetContent()"))
        assertTrue("拍照应走相机预览结果", chatScreen.contains("ActivityResultContracts.TakePicturePreview()"))
        assertTrue("文件应走 SAF", chatScreen.contains("ActivityResultContracts.OpenDocument()"))
        assertTrue("生成应打开图片生成面板", chatScreen.contains("GenerateImageSheet("))
        assertTrue("通话应创建语音通话会话", chatScreen.contains("VoiceCallSession("))
        assertTrue("权限应写入 Agent 策略", chatScreen.contains("viewModel::setPermission"))
        assertTrue("计划模式应写入 Agent 策略", chatScreen.contains("viewModel::setPlanMode"))
        assertTrue("确认方式应写入 Agent 策略", chatScreen.contains("viewModel::setConfirmation"))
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
    fun `Yuki 新头像资源已替换`() {
        val png = File(root, "app/src/main/res/drawable-nodpi/avatar_yuki.png")
        assertTrue("Yuki 头像资源不存在", png.isFile)
        // 新头像是 512×512 插画，压缩后也远大于旧版的小图标；防止又被换回占位图
        assertTrue("Yuki 头像资源太小，可能被换回旧图/占位图", png.length() > 100_000)
        assertTrue("聊天页要引用 avatar_yuki", chatScreen.contains("R.drawable.avatar_yuki") || source("app/src/main/kotlin/com/catclaw/music/kt/ui/chat/ChatAvatar.kt").contains("R.drawable.avatar_yuki"))
    }
}
