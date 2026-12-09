package com.catclaw.music.kt.core.ai

import com.catclaw.music.kt.core.model.Song
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope

enum class AgentToolGroup {
    CORE,
    PLAYBACK,
    LIBRARY,
    WEB,
    DOWNLOAD,
    SOURCE,
    PLAN,
    SKILL,
    LYRICS,
    COVER,
    METADATA,
    ONLINE,
    MEMORY,
}

/**
 * 工具的风险等级。写操作/外部副作用不再靠工具名硬编码判断：
 * READ 可并行、可只读模式；WRITE 改本地状态；EXTERNAL 会下载文件、改音源或产生外部可见结果。
 */
enum class AgentToolRisk {
    READ,
    WRITE,
    EXTERNAL,
}

/** 一个可被模型调用的工具。[isReadOnly] 决定它能否与同轮的其他只读工具并行执行 */
interface AgentTool {
    val name: String
    val description: String
    val properties: Map<String, ToolParamSchema>
    val required: List<String>
    val isReadOnly: Boolean

    /** 工具分组；用于按能力和技能动态暴露工具，不把 26 个 schema 每轮都发给模型。 */
    val group: AgentToolGroup get() = AgentToolGroup.CORE

    /** 风险等级；权限判断从它推导，不再维护工具名白名单。 */
    val risk: AgentToolRisk get() = if (isReadOnly) AgentToolRisk.READ else AgentToolRisk.WRITE

    /**
     * 调用成功后结束本轮工具循环（如计划模式的 exit_plan_mode）。
     * 默认 false；普通工具不能因为返回一句话就擅自停掉循环。
     */
    val terminal: Boolean get() = false

    suspend fun execute(argumentsJson: String): String

    fun definition() = ToolDefinition(
        name = name,
        description = description,
        properties = properties,
        required = required,
    )
}

/**
 * Agent 主循环，逐条对齐 C# `AgentService.SendMessageAsync`（:393-644）。
 *
 * 三处行为是踩过坑才定下来的，别在"顺手优化"时改掉：
 * ① **死循环检测**：同一工具 + 完全相同参数连续 3 次就中断 —— 抓反爬页面反复失败这类
 *    无效重试会白烧轮次，最后报"步骤过多"却什么都没做；
 * ② **只读工具并行、写/控制类串行**：网络等待重叠提速，但状态变更必须保序；
 * ③ **tool 消息按调用顺序回填**，不是按完成顺序，否则模型看到的配对会错乱。
 */
class AgentService(
    /**
     * 注入成函数而不是具体客户端，才能用脚本化的假响应测循环本身（死循环、轮数上限、并行序）。
     * 必须是 suspend：C# 在 `ChatWithConfigAsync` 里专门注释过，Android 的 HttpClient 底层
     * HttpURLConnection 会在调用线程同步建连，从 UI 线程直接发请求会抛 NetworkOnMainThreadException。
     */
    private val chat: suspend (
        messages: List<ChatMessage>,
        tools: List<ToolDefinition>?,
        onDelta: ((LlmStreamDelta) -> Unit)?,
    ) -> LlmResponse,
    /** 可选的带 effort 覆盖的通道；语音通话关闭思考时用它传 disabled。 */
    private val chatWithEffort: (suspend (
        messages: List<ChatMessage>,
        tools: List<ToolDefinition>?,
        onDelta: ((LlmStreamDelta) -> Unit)?,
        effortOverride: String?,
    ) -> LlmResponse)? = null,
    private val tools: List<AgentTool>,
    private val systemPrompt: () -> String,
    private val maxToolRounds: () -> Int = { AgentRunSettings.DEFAULT_MAX_TOOL_ROUNDS },
    private val personalityKnowledge: suspend () -> String = { "" },
    private val memoryProvider: () -> String = { "" },
    /** 音乐库快照。必须是 suspend：本端是现查库拼的（C# 读的是提前写好的文件，所以能同步读） */
    private val librarySnapshotProvider: suspend () -> String = { "" },
    /** 未配置模型时的本地搜索（C# 直接调 IMusicLibraryService.SearchAsync） */
    private val searchSongs: suspend (keyword: String) -> List<Song> = { emptyList() },
    /** 当前音量百分比，本地音量命令要在它基础上 ±10 */
    private val volumePercent: () -> Int = { 100 },
    /** 模型上下文窗口；0 = 使用保守默认值 */
    private val contextWindowTokens: () -> Int = { 0 },
    /** 输出预留；0 = 使用默认值 */
    private val maxOutputTokens: () -> Int = { 0 },
    /**
     * 旧对话摘要器。默认用当前 chat 通道做一次无工具请求；单测可注入假实现。
     * 返回 null/空串表示摘要不可用，调用方会退回确定性裁剪。
     */
    private val summarizer: suspend (String) -> String? = { transcript ->
        runCatching {
            chat(
                listOf(
                    ChatMessage("system", COMPACTION_SYSTEM_PROMPT),
                    ChatMessage("user", transcript),
                ),
                null,
                null,
            ).content
        }.getOrNull()?.trim()?.takeIf { it.isNotEmpty() }
    },
    private val log: (String) -> Unit = {},
) {
    /**
     * 工具名查找表**忽略大小写**：模型偶发写出 `Web_Search` / `websearch` 这类变体，
     * 严格匹配会直接落到「未知工具」并白烧一轮（C# 用 StringComparer.OrdinalIgnoreCase 做同样的修复）。
     */
    private val toolMap: Map<String, AgentTool> =
        tools.associateBy({ it.name.lowercase() }, { it })

    /** ＋ 面板设置的实时策略；每一轮开始时读取，切换后立即影响下一次发送。 */
    @Volatile
    var runPolicy: AgentRunPolicy = AgentRunPolicy()

    /** 写操作确认口。默认放行，聊天页会换成挂起等待用户决定的实现。 */
    @Volatile
    var approvalHandler: suspend (ToolApprovalRequest) -> Boolean = { true }

    private val approvedForTask = java.util.Collections.synchronizedSet(mutableSetOf<String>())

    /** 最近一轮的执行轨迹，供诊断/测试读取 */
    var lastTrace: AgentTrace? = null
        private set(value) {
            field = value
            AgentTraceLog.record(value)
        }

    /** 同一旧历史前缀只摘要一次；下一轮用户消息后边界变化会重新计算 */
    private var compactionCache: CompactionCache? = null

    /** 本会话已加载的技能；下载/音源类工具在加载对应技能后才暴露，减少常驻 schema。 */
    private val loadedSkills = java.util.Collections.synchronizedSet(mutableSetOf<String>())

    val history = mutableListOf<ChatMessage>()

    fun clearConversation() {
        history.clear()
        loadedSkills.clear()
        compactionCache = null
        lastTrace = null
    }

    /** 把已经落库的历史重新装回模型上下文；只接收 user/assistant，避免把 UI 摘要当成工具协议。 */
    suspend fun restoreConversation(messages: List<ChatMessage>) {
        if (history.isNotEmpty() || messages.isEmpty()) return
        awaitFixedPrefix()
        history.addAll(messages.filter { it.role == "user" || it.role == "assistant" })
        Conversation.trimConversation(history)
    }

    /** 旁路能力（如图片生成）产生的一问一答也进入后续模型上下文。 */
    suspend fun recordExchange(userText: String, assistantText: String) {
        if (history.isEmpty()) awaitFixedPrefix()
        history.add(ChatMessage(role = "user", content = userText))
        history.add(ChatMessage(role = "assistant", content = assistantText))
        Conversation.trimConversation(history)
    }

    data class Reply(val message: ChatMessage, val toolResults: List<ChatMessage>)

    suspend fun sendMessage(
        userMessage: String,
        onPartial: (ChatMessage) -> Unit = {},
    ): ChatMessage = sendMessage(userMessage, emptyList(), onPartial)

    /** 带附件的发送：图片进入多模态内容块，文本文件由客户端并入 user 正文。 */
    suspend fun sendMessage(
        userMessage: String,
        attachments: List<ChatAttachment>,
        onPartial: (ChatMessage) -> Unit = {},
        /** 非空表示语音通话：加通话风格提示并可按开关禁用思考。 */
        voice: AgentVoiceOptions? = null,
    ): ChatMessage {
        if (history.isEmpty()) awaitFixedPrefix()
        history.add(ChatMessage(role = "user", content = userMessage, attachments = attachments))
        approvedForTask.clear()

        Conversation.trimConversation(history)

        val configured = maxToolRounds()
        val rounds = if (configured <= 0) Int.MAX_VALUE else configured
        val reasoning = StringBuilder()

        var lastToolKey: String? = null
        var lastToolRepeat = 0
        val budget = AgentContextBudget.resolve(contextWindowTokens(), maxOutputTokens())
        val trace = AgentTrace(estimatedTokens = Conversation.estimateTokens(history))

        fun onDelta(delta: LlmStreamDelta) {
            if (delta.content.isEmpty() && delta.reasoningContent.isEmpty()) return
            onPartial(ChatMessage(role = "assistant", content = delta.content, reasoningContent = delta.reasoningContent))
        }

        // 语音默认关思考：只覆盖本次请求，不写回全局配置。
        val effortOverride = if (voice != null && !voice.thinkingEnabled) "disabled" else null
        val callChat: suspend (List<ChatMessage>) -> LlmResponse = { req ->
            chatWithEffort?.invoke(req, availableToolDefs(), ::onDelta, effortOverride)
                ?: chat(req, availableToolDefs(), ::onDelta)
        }

        for (round in 0 until rounds) {
            trace.rounds = round + 1
            var request = try {
                prepareRequest(budget, voice = voice)
            } catch (cancelled: kotlinx.coroutines.CancellationException) {
                throw cancelled
            } catch (error: Exception) {
                log("上下文准备失败: ${error.message}")
                return addAssistant("抱歉，AI 服务请求失败：${error.message}")
            }
            val response = try {
                try {
                    callChat(request)
                } catch (error: Exception) {
                    if (isContextOverflow(error)) {
                        log("检测到上下文超限，压缩后重试一次: ${error.message}")
                        trace.compactions += 1
                        request = prepareRequest(budget, forceCompact = true, voice = voice)
                        callChat(request)
                    } else {
                        throw error
                    }
                }
                    .also { log("LLM 响应 content='${it.content.take(200)}' toolCalls=${it.toolCalls.size} finish=${it.finishReason}") }
            } catch (cancelled: kotlinx.coroutines.CancellationException) {
                // 用户主动中断不算失败，原样上抛交给 UI
                throw cancelled
            } catch (error: Exception) {
                log("LLM 请求失败: ${error.message}")
                trace.stopReason = "error"
                lastTrace = trace
                return addAssistant("抱歉，AI 服务请求失败：${error.message}")
            }

            if (response.reasoningContent.isNotEmpty()) {
                if (reasoning.isNotEmpty()) reasoning.append('\n')
                reasoning.append(response.reasoningContent)
            }

            if (response.toolCalls.isEmpty()) {
                trace.stopReason = "assistant"
                lastTrace = trace
                return ChatMessage(
                    role = "assistant",
                    content = response.content,
                    reasoningContent = reasoning.toString().ifEmpty { null },
                ).also { history.add(it) }
            }
            trace.toolCalls += response.toolCalls.size

            val assistantMsg = ChatMessage(
                role = "assistant",
                content = response.content,
                toolCalls = response.toolCalls,
            )
            history.add(assistantMsg)
            onPartial(assistantMsg)

            // 只看本轮首个工具：与上一轮「名字 + 参数」完全一致就算一次重复
            val firstToolKey = "${response.toolCalls[0].name.lowercase()}|${response.toolCalls[0].arguments}"
            if (firstToolKey == lastToolKey) lastToolRepeat++ else {
                lastToolKey = firstToolKey
                lastToolRepeat = 1
            }
            if (lastToolRepeat >= DEAD_LOOP_REPEATS) {
                val name = response.toolCalls[0].name
                log("工具 $name 连续重复调用 $DEAD_LOOP_REPEATS 次，判定死循环，中断")
                trace.stopReason = "dead_loop"
                lastTrace = trace
                return addAssistant(
                    "抱歉喵，$name 连续多次没有返回有效结果，我换个方式处理一下：${response.content.ifEmpty { "请稍后再试" }}",
                )
            }

            val results = executeTools(response.toolCalls)
            val terminalCall = response.toolCalls.firstOrNull { call ->
                val tool = toolMap[call.name.lowercase()]
                tool?.terminal == true && results[call.id]?.contains("\"success\":true") == true
            }
            if (terminalCall != null) {
                trace.stopReason = "plan_review"
                lastTrace = trace
                return addAssistant(response.content.ifBlank { "计划已整理好，等大人确认后我再开始执行喵。" })
            }
            for (call in response.toolCalls) {
                val toolMsg = ChatMessage(
                    role = "tool",
                    content = results[call.id].orEmpty(),
                    toolCallId = call.id,
                )
                history.add(toolMsg)
                onPartial(toolMsg)
            }
        }

        trace.stopReason = "max_rounds"
        lastTrace = trace
        return addAssistant("操作步骤过多，已停止执行。请尝试简化你的请求。")
    }

    /** 一次性快速问答：独立临时对话，不污染主历史，也不注入音乐库/记忆 */
    suspend fun quickAsk(systemPromptText: String, userPrompt: String): String =
        runCatching { chat(listOf(ChatMessage(role = "system", content = systemPromptText), ChatMessage(role = "user", content = userPrompt)), null, null).content }
            .getOrDefault("")

    /**
     * 固定前缀按「最稳定 → 最易变」排序，各自独立成 system 消息以提高服务端前缀缓存命中：
     * 系统提示 → 人格词库 → 记忆 → 音乐库。
     */
    private suspend fun awaitFixedPrefix() {
        history.add(ChatMessage(role = "system", content = systemPrompt()))

        runCatching {
            val personality = personalityKnowledge()
            if (personality.isNotEmpty()) {
                history.add(
                    ChatMessage(
                        role = "system",
                        content = if (personality.length > PERSONALITY_MAX) personality.take(PERSONALITY_MAX) + "\n.." else personality,
                    ),
                )
            }
        }

        runCatching {
            val memory = memoryProvider()
            if (memory.isNotEmpty()) {
                val recent = memory.lines().filter { it.isNotBlank() }.takeLast(MEMORY_LINES).joinToString("\n")
                history.add(
                    ChatMessage(
                        role = "system",
                        content = "[记忆]\n" + if (recent.length > MEMORY_MAX) recent.takeLast(MEMORY_MAX) else recent,
                    ),
                )
            }
            val library = librarySnapshotProvider()
            if (library.isNotEmpty()) {
                history.add(
                    ChatMessage(
                        role = "system",
                        content = "[音乐库]\n" + if (library.length > LIBRARY_MAX) library.take(LIBRARY_MAX) + ".." else library,
                    ),
                )
            }
        }
    }

    private fun availableToolDefs(): List<ToolDefinition> =
        tools.filter { tool ->
            runPolicy.allows(tool) &&
                (tool.name != "exit_plan_mode" || runPolicy.planMode) &&
                exposedBySkill(tool)
        }.map { it.definition() }

    /** 下载/音源类工具默认收起；模型必须先用 load_skill 读取流程，下一步才看得到这些工具。 */
    private fun exposedBySkill(tool: AgentTool): Boolean = when (tool.group) {
        AgentToolGroup.DOWNLOAD ->
            "download-workflow" in loadedSkills || "music-source-repair" in loadedSkills
        AgentToolGroup.SOURCE -> "music-source-repair" in loadedSkills
        AgentToolGroup.LYRICS, AgentToolGroup.COVER, AgentToolGroup.METADATA ->
            tool.risk == AgentToolRisk.READ || "media-metadata" in loadedSkills
        AgentToolGroup.ONLINE ->
            tool.risk == AgentToolRisk.READ || "online-music" in loadedSkills
        else -> true
    }

    /** 计划模式只在本次请求里加约束，不污染持久历史；下一轮关闭计划模式后立刻恢复执行。 */
    private fun buildPolicyRequest(
        messages: List<ChatMessage>,
        voice: AgentVoiceOptions? = null,
    ): List<ChatMessage> {
        val request = messages.toMutableList()
        if (runPolicy.planMode) {
            request.add(
                0,
                ChatMessage(
                    role = "system",
                    content = "当前是计划模式：只允许使用只读工具收集信息，不得修改歌单、收藏、队列、播放器或下载文件。" +
                        "请先用 update_plan 维护步骤，完成后调用 exit_plan_mode 提交计划；等待用户批准，不要执行写操作。",
                ),
            )
        }
        if (voice != null) {
            val extra = voice.extraPrompt.trim().take(VOICE_EXTRA_PROMPT_MAX)
            request.add(
                0,
                ChatMessage(
                    role = "system",
                    content = buildString {
                        append(VOICE_CALL_PROMPT)
                        if (!voice.thinkingEnabled) append("\n本次不要展开推理过程，直接给最终回答。")
                        if (extra.isNotEmpty()) append("\n\n用户对本次语音通话的额外要求：\n").append(extra)
                    },
                ),
            )
        }
        return request
    }

    /**
     * 请求前准备：先按压力裁剪工具结果，再用“固定当前 user”的规则组装；
     * 仍然超过触发线时，把当前 user 之前的旧段摘要掉。摘要失败就退回确定性裁剪。
     */
    private suspend fun prepareRequest(
        budget: AgentContextBudget.Budget,
        forceCompact: Boolean = false,
        voice: AgentVoiceOptions? = null,
    ): List<ChatMessage> {
        val pressure = forceCompact || Conversation.estimateTokens(history) > budget.triggerTokens
        if (pressure) pruneToolResults()
        val base = Conversation.buildRequestMessages(history, budget.budgetTokens)
        if (!pressure) return buildPolicyRequest(base, voice)

        val compacted = compactOldHistory(budget, forceCompact)
        val chosen = compacted ?: base
        return buildPolicyRequest(chosen, voice)
    }

    /** 工具结果超阈值才裁；不改变用户/assistant 文本，也不改变 tool 配对 */
    private fun pruneToolResults() {
        for (i in history.indices) {
            val message = history[i]
            if (message.role == "tool" && message.content.length > ToolResultPruner.THRESHOLD_CHARS) {
                history[i] = message.copy(content = ToolResultPruner.prune(message.content))
            }
        }
    }

    private suspend fun compactOldHistory(
        budget: AgentContextBudget.Budget,
        force: Boolean,
    ): List<ChatMessage>? {
        val currentUser = history.indexOfLast { it.role == "user" }
        if (currentUser <= 0) return null
        val old = history.subList(0, currentUser).filter { it.role != "system" }
        if (old.isEmpty()) return null

        val prefixHash = old.hashCode()
        val cached = compactionCache
        val summary = if (!force && cached != null && cached.boundary == currentUser && cached.prefixHash == prefixHash) {
            cached.summary
        } else {
            val transcript = buildTranscript(old)
            val generated = summarizer(transcript)?.takeIf { it.isNotBlank() } ?: return null
            compactionCache = CompactionCache(currentUser, prefixHash, generated)
            generated
        }

        val messages = ArrayList<ChatMessage>(history.size)
        messages.addAll(history.filter { it.role == "system" })
        messages.add(ChatMessage("system", "[较早对话摘要]\n$summary"))
        messages.addAll(history.subList(currentUser, history.size))
        Conversation.sanitizeToolMessagePairs(messages)
        return Conversation.buildRequestMessages(messages, budget.budgetTokens)
    }

    private fun buildTranscript(messages: List<ChatMessage>): String {
        val builder = StringBuilder()
        for (message in messages) {
            val who = when (message.role) {
                "assistant" -> "Yuki"
                "tool" -> "工具"
                else -> "用户"
            }
            if (message.content.isNotBlank()) {
                if (builder.isNotEmpty()) builder.append('\n')
                builder.append(who).append(": ").append(message.content)
            }
            message.toolCalls?.forEach { call ->
                if (builder.isNotEmpty()) builder.append('\n')
                builder.append("Yuki 调用工具: ").append(call.name).append(' ').append(call.arguments.take(500))
            }
            if (builder.length >= COMPACTION_INPUT_MAX) break
        }
        return if (builder.length > COMPACTION_INPUT_MAX) builder.substring(0, COMPACTION_INPUT_MAX) else builder.toString()
    }

    private fun parseLoadedSkillName(arguments: String): String? = runCatching {
        val obj = kotlinx.serialization.json.Json.parseToJsonElement(arguments) as? kotlinx.serialization.json.JsonObject
        (obj?.get("name") as? kotlinx.serialization.json.JsonPrimitive)?.content?.trim()?.takeIf { it.isNotEmpty() }
    }.getOrNull()

    private fun isContextOverflow(error: Throwable): Boolean {
        val text = error.message.orEmpty().lowercase()
        return listOf(
            "context length", "context window", "maximum context", "too many tokens",
            "reduce the length", "token limit", "prompt is too long",
        ).any { it in text }
    }

    private suspend fun executeTools(calls: List<ToolCall>): Map<String, String> = coroutineScope {
        val out = java.util.concurrent.ConcurrentHashMap<String, String>()

        suspend fun run(call: ToolCall) {
            val tool = toolMap[call.name.lowercase()]
            if (tool == null) {
                log("调用了未知工具 ${call.name}")
                out[call.id] = """{"error":"未知工具: ${escape(call.name)}",""" +
                    """"hint":"可用工具: ${toolMap.keys.joinToString(", ")}。请使用正确的工具名重新调用"}"""
                return
            }
            if (!runPolicy.allows(tool)) {
                log("权限策略拒绝工具 ${tool.name}")
                out[call.id] = """{"error":"当前权限不允许调用 ${escape(tool.name)}",""" +
                    """"hint":"请让用户切换＋面板里的权限，或改用只读方式完成"}"""
                return
            }
            if (tool.terminal && !runPolicy.planMode) {
                out[call.id] = """{"error":"exit_plan_mode 只能在计划模式使用"}"""
                return
            }
            if (!exposedBySkill(tool)) {
                out[call.id] = """{"error":"该工具需要先加载对应技能",""" +
                    """"hint":"请先调用 load_skill，例如 download-workflow 或 music-source-repair"}"""
                return
            }
            if (runPolicy.needsApproval(tool)) {
                val key = tool.name.lowercase()
                val approved = when (runPolicy.confirmation) {
                    AgentConfirmation.ALWAYS -> true
                    AgentConfirmation.ASK -> approvalHandler(
                        ToolApprovalRequest(tool.name, tool.description, call.arguments),
                    )
                    AgentConfirmation.TASK -> approvedForTask.contains(key) || approvalHandler(
                        ToolApprovalRequest(tool.name, tool.description, call.arguments),
                    ).also { if (it) approvedForTask += key }
                }
                if (!approved) {
                    out[call.id] = """{"error":"用户拒绝了 ${escape(tool.name)}",""" +
                        """"hint":"不要重试该操作，请说明需要用户手动完成什么"}"""
                    return
                }
            }
            // 分派前先校验必填项：缺参数的调用让工具自己跑只会抛一句模型看不懂的异常，
            // 白烧一轮；直接把 schema 回给它才有机会改对（C# 同一位置同一动机）
            val invalid = validateArguments(tool, call.arguments)
            if (invalid != null) {
                log("工具 ${tool.name} 参数校验失败")
                out[call.id] = invalid
                return
            }
            val rawResult = runCatching { tool.execute(call.arguments) }
            if (tool.name == "load_skill" && rawResult.isSuccess &&
                rawResult.getOrNull()?.contains("\"error\"") != true
            ) {
                parseLoadedSkillName(call.arguments)?.let { loadedSkills.add(it) }
            }
            out[call.id] = rawResult
                .getOrElse { """{"error":"工具执行失败: ${escape(it.message.orEmpty())}"}""" }
                .let { ToolResultPruner.prune(it) }
        }

        // 纯只读调用并行；写操作、下载与需要确认的调用逐个串行，避免同时弹多个确认窗。
        calls.filter { call ->
            val tool = toolMap[call.name.lowercase()]
            tool?.isReadOnly == true && !runPolicy.needsApproval(tool)
        }.map { async { run(it) } }.awaitAll()
        calls.filterNot { call ->
            val tool = toolMap[call.name.lowercase()]
            tool?.isReadOnly == true && !runPolicy.needsApproval(tool)
        }.forEach { run(it) }

        out.toMap()
    }

    private fun addAssistant(content: String): ChatMessage =
        ChatMessage(role = "assistant", content = content).also { history.add(it) }

    /**
     * 不走模型的基础指令，对齐 C# `AgentService.TryLocalCommandAsync`（:75-164）：
     * 没配 API Key 时 Yuki 也得能暂停/切歌/报当前曲/调音量/搜歌。
     * 命中返回回复，未命中返回 null 交给上层（词库/未配置提示）。
     *
     * ⚠ 判定顺序照抄 C#：`播放` 先被当作 resume 消费掉，所以"播放"两个字不会走到下面的
     * 搜索分支（否则用户说"播放"会得到一列表格，而不是继续放当前歌）。
     */
    suspend fun tryLocalCommand(userMessage: String): ChatMessage? {
        val text = userMessage.trim()
        if (text.isEmpty()) return null

        val action = when {
            containsAny(text, "暂停") -> "pause"
            containsAny(text, "下一首", "下一曲", "切歌", "切到下一") -> "next"
            containsAny(text, "上一首", "上一曲", "切到上一") -> "previous"
            containsAny(text, "停止") -> "stop"
            containsAny(text, "继续", "恢复") ||
                text.equals("播放", ignoreCase = true) ||
                text.equals("resume", ignoreCase = true) ||
                text.equals("play", ignoreCase = true) -> "resume"
            else -> null
        }
        toolMap["control_playback"]?.let { control ->
            if (action != null) {
                val result = control.execute("""{"action":"$action"}""")
                return ChatMessage(role = "assistant", content = messageOf(result))
            }

            // ── 音量：静音 / 大点声 / 小点声（±10 个百分点，需读当前音量所以留在服务层）──
            // ⚠ current 必须在 execute 之前取：设完音量再读就是新值，"调小"会被判成"调大"
            val current = volumePercent()
            val muted = containsAny(text, "静音")
            val target = when {
                muted -> 0
                containsAny(text, "大点声", "大声", "音量调大", "音量加大", "调大音量", "声音大") ->
                    (current + 10).coerceIn(0, 100)
                containsAny(text, "小点声", "小声", "音量调小", "音量减小", "调小音量", "声音小") ->
                    (current - 10).coerceIn(0, 100)
                else -> null
            }
            if (target != null) {
                control.execute("""{"volume":$target}""")
                val reply = when {
                    muted -> "已静音"
                    target >= current -> "音量已调大到 $target"
                    else -> "音量已调小到 $target"
                }
                return ChatMessage(role = "assistant", content = reply)
            }
        }

        if (containsAny(text, "当前歌曲", "当前播放", "在放什么", "正在播放什么", "放的什么", "在听什么", "什么歌")) {
            toolMap["get_current_song"]?.let {
                return ChatMessage(role = "assistant", content = messageOf(it.execute("{}")))
            }
        }

        // ── 搜索：无模型也能搜，结果作为可点歌卡片 ──
        val keyword = extractSearchKeyword(text)
        if (keyword != null) {
            val songs = runCatching { searchSongs(keyword) }.getOrDefault(emptyList())
            if (songs.isNotEmpty()) {
                val top = songs.take(10)
                val more = if (songs.size > top.size) "，还有 ${songs.size - top.size} 首未显示" else ""
                return ChatMessage(
                    role = "assistant",
                    content = "找到 ${songs.size} 首和「$keyword」相关的歌曲喵$more，点一下就能播放~",
                    songs = top,
                )
            }
        }

        return null
    }

    private data class CompactionCache(val boundary: Int, val prefixHash: Int, val summary: String)

    private companion object {
        const val COMPACTION_INPUT_MAX = 24_000
        const val VOICE_CALL_PROMPT =
            "当前是语音通话，回答会立刻被朗读出来：像打电话一样口语化，通常 1-2 句，先给结论；不要 Markdown、列表、链接、代码块；不要念工具名或执行步骤。需要工具时直接调用，不要用长句解释。"
        const val VOICE_EXTRA_PROMPT_MAX = 1_200
        const val COMPACTION_SYSTEM_PROMPT = "你是对话压缩器。请把较早的对话压成一段给后续模型看的事实摘要：保留用户目标、已确认事实、已经执行过的动作、失败原因和待办；删除寒暄、重复和无关细节；不超过 600 字，不要编造。"
        const val DEAD_LOOP_REPEATS = 3
        const val PERSONALITY_MAX = 2000
        const val MEMORY_LINES = 15
        const val MEMORY_MAX = 300
        const val LIBRARY_MAX = 600

        /** 搜索动词按长度降序，先匹长的（"搜一下" 不该被 "搜" 截断成剩余 "一下"） */
        val SEARCH_VERBS = listOf(
            "搜一下", "查找", "找一下", "我想听", "来一首", "帮我搜", "帮我找", "搜索", "播放", "搜", "找", "放", "听",
        )
        val SEARCH_QUALIFIERS = listOf("歌曲", "音乐", "专辑", "歌手", "一下", "歌")

        fun containsAny(text: String, vararg keywords: String) = keywords.any { text.contains(it, ignoreCase = true) }

        /** 取最靠前的搜索动词之后的内容，剔掉限定词；无搜索意图返回 null */
        fun extractSearchKeyword(text: String): String? {
            var bestIdx = Int.MAX_VALUE
            var bestEnd = -1
            for (verb in SEARCH_VERBS) {
                val idx = text.indexOf(verb, ignoreCase = true)
                if (idx in 0 until bestIdx) {
                    bestIdx = idx
                    bestEnd = idx + verb.length
                }
            }
            if (bestEnd < 0) return null
            var keyword = text.substring(bestEnd).trim()
            for (q in SEARCH_QUALIFIERS) keyword = keyword.replace(q, "")
            return keyword.trim().takeIf { it.isNotEmpty() }
        }

        private val JSON = kotlinx.serialization.json.Json { ignoreUnknownKeys = true }

        /** 工具返回的是 JSON，取其中的 message 字段作为人话；解析失败原样返回 */
        fun messageOf(result: String): String = runCatching {
            val obj = JSON.parseToJsonElement(result) as? kotlinx.serialization.json.JsonObject
            (obj?.get("message") as? kotlinx.serialization.json.JsonPrimitive)?.content
        }.getOrNull() ?: result

        fun escape(value: String): String = value.replace("\\", "\\\\").replace("\"", "\\\"")

    }
}
