package com.catclaw.music.kt.core.ai

/** ＋ 面板里的权限档位。每一档都会真实改变 Agent 可见、可执行的工具集合。 */
enum class AgentPermission {
    /** 完全权限：音乐库、播放控制、下载与音乐源修复全部可用。 */
    FULL,

    /** 音乐库内：允许播放与歌单/收藏修改，禁止下载文件和更新音乐源。 */
    LIBRARY,

    /** 只读：只允许查询类工具，不修改歌单、收藏、队列、播放器或外部文件。 */
    READ_ONLY,
}

/** 会改动状态或产生外部副作用的工具是否需要用户确认。 */
enum class AgentConfirmation {
    /** 始终免确认。 */
    ALWAYS,

    /** 每次调用都询问。 */
    ASK,

    /** 本任务内同一种工具批准一次后不再询问。 */
    TASK,
}

/** Agent 当前运行策略；由聊天页的＋面板设置，并在每一轮发送前生效。 */
data class AgentRunPolicy(
    val permission: AgentPermission = AgentPermission.FULL,
    val planMode: Boolean = false,
    val confirmation: AgentConfirmation = AgentConfirmation.ALWAYS,
) {
    fun allows(tool: AgentTool): Boolean {
        if (planMode && !isSafeRead(tool)) return false
        return when (permission) {
            AgentPermission.FULL -> true
            AgentPermission.LIBRARY -> tool.name.lowercase() !in EXTERNAL_WRITE_TOOLS
            AgentPermission.READ_ONLY -> isSafeRead(tool)
        }
    }

    fun needsApproval(tool: AgentTool): Boolean = !isSafeRead(tool)

    private fun isSafeRead(tool: AgentTool): Boolean =
        tool.isReadOnly && tool.name.lowercase() !in SIDE_EFFECT_READ_TOOLS

    private companion object {
        /** 标成只读是为了并行下载，但它们会入队下载任务，权限上必须按写操作处理。 */
        val SIDE_EFFECT_READ_TOOLS = setOf("kuwo_download", "netease_download")
        val EXTERNAL_WRITE_TOOLS = setOf(
            "download_file",
            "kuwo_download",
            "netease_download",
            "update_music_source",
        )
    }
}

/** 等待用户决定的工具调用。参数保留原始 JSON，UI 可以直接展示。 */
data class ToolApprovalRequest(
    val toolName: String,
    val description: String,
    val arguments: String,
)
