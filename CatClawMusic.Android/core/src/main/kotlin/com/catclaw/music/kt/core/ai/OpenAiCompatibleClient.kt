package com.catclaw.music.kt.core.ai

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonArray
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put

/** 一次 HTTP 调用的结果：状态码 + 响应体；流式时 [forEachLine] 逐行回调 SSE */
data class LlmHttpResult(val status: Int, val body: String)

/** 图片生成返回远程 URL 时用它把二进制拉回来；默认实现明确报不支持，测试 transport 不必补方法。 */
data class LlmBinaryResult(val status: Int, val mimeType: String, val bytes: ByteArray)

/**
 * 传输口子：单测塞假实现即可覆盖 URL/请求体/SSE/退回链，真机走 :data 的 okhttp 实现。
 * [forEachLine] 每收到一行就回调（含空行），实现方负责按 UTF-8 解。
 */
interface LlmTransport {
    fun post(url: String, headers: Map<String, String>, body: String, forEachLine: (String) -> Unit): LlmHttpResult
    fun get(url: String, headers: Map<String, String>): LlmHttpResult
    fun getBytes(url: String, headers: Map<String, String> = emptyMap()): LlmBinaryResult =
        throw UnsupportedOperationException("当前传输层不支持下载二进制响应")
}

private val LlmJson = Json { ignoreUnknownKeys = true }

class OpenAiCompatibleClient(
    private val transport: LlmTransport,
    private val configProvider: () -> LlmConfig,
    private val fallbackProvider: () -> List<LlmConfig> = { emptyList() },
    /** C# 里由 AgentService.GetReasoningEffort() 提供的全局档位 */
    private val globalReasoningEffort: () -> String = { "" },
) {

    class LlmApiException(message: String) : RuntimeException(message)


    fun chat(
        messages: List<ChatMessage>,
        tools: List<ToolDefinition>? = null,
        onDelta: ((LlmStreamDelta) -> Unit)? = null,
        effortOverride: String? = null,
    ): LlmResponse {
        var config = configProvider()
        if (!effortOverride.isNullOrEmpty()) config = config.copy(reasoningEffort = effortOverride)
        if (config.apiUrl.isBlank() || config.apiKey.isBlank()) {
            throw LlmApiException("AI 服务未配置，请先在设置中配置 API 信息")
        }

        return try {
            call(config, messages, tools, onDelta)
        } catch (primary: Exception) {
            val fallbacks = fallbackProvider().filter { it.fallbackEnabled }
            if (fallbacks.isEmpty()) throw primary
            var last = primary
            for (fb in fallbacks) {
                try {
                    return call(fb, messages, tools, onDelta)
                } catch (fbEx: Exception) {
                    last = fbEx
                }
            }
            // 聚合抛出：只报主模型异常的话，上层无法确认备用是否真被试过
            throw LlmApiException(
                "主模型 ${config.displayName()} 及 ${fallbacks.size} 个备用模型均调用失败，最后错误: ${last.message}",
            )
        }
    }


    /**
     * 各家网关偶尔要额外请求头，而 OpenAI 兼容协议本身没这一栏。
     *
     * 目前只有 OpenCode Go 强制要 `x-opencode-session`（缺了直接 400 MissingSessionID），
     * 值是任意字符串即可，这里用一个**进程内稳定**的随机值：同一场对话复用同一个 session，
     * 换进程就换新的，避免服务端把不相关的请求并到同一个会话里。
     */
    private fun headersFor(config: LlmConfig, json: Boolean): Map<String, String> {
        val base = mutableMapOf("Authorization" to "Bearer " + config.apiKey)
        if (json) base["Content-Type"] = "application/json"
        if (config.provider == "opencodego") {
            base["x-opencode-session"] = OPENCODE_SESSION_ID
        }
        return base
    }
    private fun call(
        config: LlmConfig,
        messages: List<ChatMessage>,
        tools: List<ToolDefinition>?,
        onDelta: ((LlmStreamDelta) -> Unit)?,
    ): LlmResponse {
        val url = buildChatUrl(config.apiUrl)
        val body = buildRequestBody(messages, tools, config, stream = onDelta != null, globalReasoningEffort = globalReasoningEffort())
        val parser = SseStreamParser()
        val result = transport.post(
            url,
            headersFor(config, json = true),
            body,
        ) { line ->
            parser.feedLine(line)?.let { delta -> onDelta?.invoke(delta) }
        }
        if (result.status !in 200..299) {
            throw LlmApiException("API 请求失败 (${result.status}): ${truncate(result.body, 500)}")
        }
        return if (onDelta != null) {
            // 流式时响应体已被逐行消费掉；若传输层没回调过（例如服务端没带 SSE 头），
            // 退回按普通 JSON 解一次，行为与 C# 的「有 onDelta 才走流」等价
            parser.result().takeIf { it.content.isNotEmpty() || it.toolCalls.isNotEmpty() }
                ?: parseResponse(result.body)
        } else {
            parseResponse(result.body)
        }
    }

    /** 非流式响应解析：choices[0].message 里的 content / reasoning / tool_calls */
    fun parseResponse(body: String): LlmResponse {
        val root = runCatching { LlmJson.parseToJsonElement(body).jsonObject }.getOrNull()
            ?: return LlmResponse()
        val choices = root["choices"] as? JsonArray ?: return LlmResponse()
        val choice = choices.firstOrNull() as? JsonObject ?: return LlmResponse()
        val message = choice["message"] as? JsonObject ?: return LlmResponse()
        val calls = (message["tool_calls"] as? JsonArray)?.mapNotNull { element ->
            val tc = element as? JsonObject ?: return@mapNotNull null
            val fn = tc["function"] as? JsonObject
            ToolCall(
                id = tc.str("id").orEmpty(),
                type = tc.str("type") ?: "function",
                name = fn?.str("name").orEmpty(),
                arguments = fn?.str("arguments").orEmpty(),
            )
        } ?: emptyList()
        return LlmResponse(
            content = message.str("content").orEmpty(),
            reasoningContent = message.str("reasoning_content") ?: message.str("reasoning") ?: "",
            toolCalls = calls,
            finishReason = choice.str("finish_reason").orEmpty(),
        )
    }

    private fun JsonObject.str(key: String): String? =
        (this[key] as? kotlinx.serialization.json.JsonPrimitive)?.takeIf { it.isString }?.content

    fun testConnection(): Boolean = runCatching {
        val config = configProvider()
        if (config.apiUrl.isBlank() || config.apiKey.isBlank()) return false
        val url = buildChatUrl(config.apiUrl)
        val body = buildRequestBody(
            listOf(ChatMessage(role = "user", content = "ping")),
            null,
            config.copy(maxTokens = 1, temperature = 0.0),
            stream = false,
        )
        transport.post(url, headersFor(config, json = true), body) {}.status in 200..299
    }.getOrDefault(false)

    /** 拉取「当前生效配置」那个账号的模型列表 */
    fun listModels(): List<String> = listModels(configProvider())

    /**
     * 调用 OpenAI 兼容的 `/images/generations` 生成一张图。
     * 统一返回 data URL，UI 不需要再区分服务端给的是 b64_json 还是临时图片 URL。
     */
    fun generateImage(prompt: String, size: String = "1024x1024"): String {
        val config = configProvider()
        if (config.apiUrl.isBlank() || config.apiKey.isBlank()) {
            throw LlmApiException("AI 服务未配置，请先在设置中配置 API 信息")
        }
        val body = LlmJson.encodeToString(
            JsonElement.serializer(),
            buildJsonObject {
                put("model", config.imageModel.ifBlank { config.model })
                put("prompt", prompt)
                put("n", 1)
                put("size", size)
            },
        )
        val result = transport.post(buildImagesUrl(config.apiUrl), headersFor(config, json = true), body) {}
        if (result.status !in 200..299) {
            throw LlmApiException("图片生成失败 (${result.status}): ${truncate(result.body, 500)}")
        }
        val root = runCatching { LlmJson.parseToJsonElement(result.body).jsonObject }.getOrNull()
        val first = ((root?.get("data") as? JsonArray)?.firstOrNull() as? JsonObject)
            ?: throw LlmApiException("图片生成响应缺少 data[0]")
        val base64 = first.str("b64_json")
        if (!base64.isNullOrBlank()) return "data:image/png;base64,$base64"
        val remote = first.str("url")
        if (!remote.isNullOrBlank()) {
            val binary = transport.getBytes(remote)
            if (binary.status !in 200..299 || binary.bytes.isEmpty()) {
                throw LlmApiException("图片下载失败 (${binary.status})")
            }
            return "data:${binary.mimeType};base64," + java.util.Base64.getEncoder().encodeToString(binary.bytes)
        }
        throw LlmApiException("图片生成响应既没有 b64_json 也没有 url")
    }

    /**
     * 用**给定**的配置去拉。设置页正在编辑的草稿通常还没保存，
     * 只读当前生效的那份会让按钮显示成另一个账号的模型 —— 用户点了就填错模型名。
     */
    fun listModels(config: LlmConfig): List<String> = runCatching {
        if (config.apiUrl.isBlank()) return emptyList()
        val res = transport.get(modelsUrl(config.apiUrl), headersFor(config, json = false))
        if (res.status !in 200..299) return emptyList()
        parseModels(res.body)
    }.getOrDefault(emptyList())

    /** 目录响应只认 `data[].id`；错误页 / HTML / 缺字段一律给空列表而不是抛出去 */
    fun parseModels(body: String): List<String> {
        val root = runCatching { LlmJson.parseToJsonElement(body).jsonObject }.getOrNull() ?: return emptyList()
        return (root["data"] as? JsonArray)?.mapNotNull { item ->
            (item as? JsonObject)?.get("id")?.jsonPrimitive?.contentOrNullSafe()
        } ?: emptyList()
    }

    companion object {
        /** OpenCode Go 要的会话 id：进程内稳定、随机，避免与服务端别人的会话撞车 */
        private val OPENCODE_SESSION_ID: String = java.util.UUID.randomUUID().toString()
        private val VERSION_TAIL = Regex("/v\\d+$")

        /**
         * 端点拼接规则照抄 C# `BuildChatUrl`：
         * 已带 /chat/completions 原样；/v1 或 /v1/ 直接接；
         * **其他版本段（智谱 /v4 等）接 /chat/completions 而不是 /v1/chat/completions**，
         * 否则会被拼成 /v4/v1/chat/completions；其余情况才补 /v1。
         */
        fun buildChatUrl(apiUrl: String): String {
            val url = apiUrl.trimEnd('/')
            return when {
                url.endsWith("/chat/completions", true) -> url
                url.endsWith("/v1", true) -> "$url/chat/completions"
                url.endsWith("/v1/", true) -> "${url}chat/completions"
                VERSION_TAIL.containsMatchIn(url) -> "$url/chat/completions"
                else -> "$url/v1/chat/completions"
            }
        }

        /**
         * 模型目录端点：与 [buildChatUrl] 同一套形状判断。
         * `/v4` 这类版本段后面直接接 `/models`，补成 `/v4/v1/models` 会 404。
         *
         * 这里原来写的是 `VERSION_TAIL.matches(base)` —— `matches` 要**整串**匹配，
         * 于是只有 URL 恰好等于 "/v1" 时才认，智谱那种带路径前缀的账号一律被拼成 `.../v4/v1/models`。
         */
        fun modelsUrl(apiUrl: String): String {
            val base = apiUrl.trimEnd('/')
            return when {
                base.endsWith("/models", true) -> base
                base.endsWith("/v1", true) || VERSION_TAIL.containsMatchIn(base) -> "$base/models"
                else -> "$base/v1/models"
            }
        }

        /** 图片生成端点沿用 [modelsUrl] 的版本段判断，避免把智谱 `/v4` 拼成 `/v4/v1/...`。 */
        fun buildImagesUrl(apiUrl: String): String {
            val base = apiUrl.trimEnd('/')
            return when {
                base.endsWith("/images/generations", true) -> base
                base.endsWith("/v1", true) || VERSION_TAIL.containsMatchIn(base) -> "$base/images/generations"
                else -> "$base/v1/images/generations"
            }
        }

        /** 与 C# `GetDefaultMaxTokens` 同：deepseek 8192，其余 65536 */
        fun defaultMaxTokens(model: String): Int =
            if (model.lowercase().contains("deepseek")) 8192 else 65536

        /**
         * 请求体构造，逐条对齐 C# `BuildRequestBody`。
         * 关键点是「**不确定的参数一律不发**」：top_p=1.0、两个 penalty=0、response_format=text、
         * reasoning_effort 的 disabled/auto 都会省略，因为各家网关对未知参数会直接 400。
         */
        fun buildRequestBody(
            messages: List<ChatMessage>,
            tools: List<ToolDefinition>?,
            config: LlmConfig,
            stream: Boolean,
            globalReasoningEffort: String = "",
        ): String {
            val msgList = buildJsonArray {
                for (m in messages) {
                    add(buildJsonObject {
                        put("role", m.role)
                        if (m.role == "assistant" && !m.toolCalls.isNullOrEmpty()) {
                            put("content", m.content)
                            put("tool_calls", buildJsonArray {
                                m.toolCalls.forEach { tc ->
                                    add(buildJsonObject {
                                        put("id", tc.id)
                                        put("type", tc.type)
                                        put("function", buildJsonObject {
                                            put("name", tc.name)
                                            put("arguments", tc.arguments)
                                        })
                                    })
                                }
                            })
                        } else if (m.role == "tool") {
                            put("tool_call_id", m.toolCallId.orEmpty())
                            put("content", m.content)
                        } else if (m.role == "user" && m.attachments.any { it.kind == ChatAttachmentKind.IMAGE }) {
                            // OpenAI 兼容多模态：文本块在前，图片块在后；文本文件已并入文本块。
                            put("content", buildJsonArray {
                                add(buildJsonObject {
                                    put("type", "text")
                                    put("text", outboundText(m))
                                })
                                m.attachments.filter { it.kind == ChatAttachmentKind.IMAGE }.take(4).forEach { image ->
                                    add(buildJsonObject {
                                        put("type", "image_url")
                                        put("image_url", buildJsonObject { put("url", image.dataUrl.orEmpty()) })
                                    })
                                }
                            })
                        } else {
                            put("content", outboundText(m))
                        }
                    })
                }
            }

            val body = buildJsonObject {
                put("model", config.model)
                put("messages", msgList)
                if (stream) put("stream", true)

                val isReasoningModel = config.reasoningEffort.isNotEmpty() && config.reasoningEffort != "disabled"
                if (!isReasoningModel) put("temperature", config.temperature)

                when {
                    config.maxCompletionTokens > 0 -> put("max_completion_tokens", config.maxCompletionTokens)
                    config.maxTokens > 0 -> put("max_tokens", config.maxTokens)
                    else -> put("max_tokens", defaultMaxTokens(config.model))
                }
                if (config.maxCompletionTokens == 0 && config.maxTokens == 0) {
                    // 上面已按 C# 顺序落默认值，这里不再重复
                }

                if (config.topP > 0.0 && config.topP < 1.0) put("top_p", config.topP)
                if (config.frequencyPenalty != 0.0) put("frequency_penalty", config.frequencyPenalty)
                if (config.presencePenalty != 0.0) put("presence_penalty", config.presencePenalty)
                if (config.responseFormat.isNotEmpty() && config.responseFormat != "text") {
                    put("response_format", buildJsonObject { put("type", config.responseFormat) })
                }

                var effort = config.reasoningEffort
                if (effort.isEmpty()) {
                    val global = globalReasoningEffort
                    effort = if (global.isNotEmpty() && global != "disabled" && global != "auto") global else ""
                }
                if (effort.isNotEmpty() && effort != "disabled" && effort != "auto") {
                    when (config.provider.lowercase()) {
                        // 只有已知支持该参数的供应商才发；枚举值原样透传，由供应商自己校验
                        "deepseek", "moonshot" -> put("reasoning_effort", effort)
                        "nvidia" -> if (config.model.contains("deepseek-ai/", true)) put("reasoning_effort", effort)
                    }
                }

                if (!tools.isNullOrEmpty()) {
                    put("tools", buildJsonArray {
                        tools.forEach { t ->
                            add(buildJsonObject {
                                put("type", t.type)
                                put("function", buildJsonObject {
                                    put("name", t.name)
                                    put("description", t.description)
                                    put("parameters", buildJsonObject {
                                        put("type", "object")
                                        put("properties", buildJsonObject {
                                            t.properties.forEach { (key, schema) ->
                                                put(key, buildJsonObject {
                                                    put("type", schema.type)
                                                    if (schema.description.isNotEmpty()) put("description", schema.description)
                                                    if (schema.enumValues.isNotEmpty()) {
                                                        put("enum", buildJsonArray { schema.enumValues.forEach { add(JsonPrimitive(it)) } })
                                                    }
                                                })
                                            }
                                        })
                                        put("required", buildJsonArray { t.required.forEach { add(JsonPrimitive(it)) } })
                                    })
                                })
                            })
                        }
                    })
                }
            }
            return LlmJson.encodeToString(JsonElement.serializer(), body)
        }

        private fun truncate(value: String, max: Int) = if (value.length <= max) value else value.substring(0, max)

        /** 文本文件作为带文件名的围栏块并入 user 正文，模型能直接读到内容。 */
        private fun outboundText(message: ChatMessage): String {
            val files = message.attachments
                .filter { it.kind == ChatAttachmentKind.FILE && !it.textContent.isNullOrBlank() }
                .joinToString("\n\n") { file ->
                    "[附件：${file.name} · ${file.mimeType}]\n```\n${file.textContent}\n```"
                }
            return listOf(message.content, files).filter { it.isNotBlank() }.joinToString("\n\n")
        }

        private fun JsonPrimitive.contentOrNullSafe(): String? = if (this is JsonNull) null else content
    }
}
