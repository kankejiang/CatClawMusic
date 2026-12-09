package com.catclaw.music.kt.agent

import com.catclaw.music.kt.core.ai.AgentTool
import com.catclaw.music.kt.core.ai.AgentToolGroup
import com.catclaw.music.kt.core.ai.AgentToolRisk
import com.catclaw.music.kt.core.ai.ToolParamSchema
import com.catclaw.music.kt.core.playback.PlayMode
import com.catclaw.music.kt.core.playback.PlayerController
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonArray
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put

/** 播放模式、睡眠定时、队列编辑。直接复用 PlayerController，不复制播放规则。 */
@Singleton
class PlaybackAgentTools @Inject constructor(
    private val player: PlayerController,
) {

    val all: List<AgentTool> = listOf(
        SetPlayMode(),
        SleepTimer(),
        QueueRemove(),
        QueueMove(),
        GetQueueState(),
    )

    private inner class SetPlayMode : AgentTool {
        override val name = "set_play_mode"
        override val description = "设置播放模式：顺序、随机、单曲循环、列表循环。"
        override val properties = mapOf(
            "mode" to ToolParamSchema(
                "string",
                "播放模式：sequential/shuffle/single_repeat/list_repeat",
                listOf("sequential", "shuffle", "single_repeat", "list_repeat"),
            ),
        )
        override val required = listOf("mode")
        override val isReadOnly = false
        override val group = AgentToolGroup.PLAYBACK
        override val risk = AgentToolRisk.WRITE

        override suspend fun execute(argumentsJson: String): String {
            val raw = argString(argumentsJson, "mode").lowercase()
            val mode = when (raw) {
                "sequential", "order", "顺序" -> PlayMode.Sequential
                "shuffle", "random", "随机" -> PlayMode.Shuffle
                "single_repeat", "single", "one", "单曲循环" -> PlayMode.SingleRepeat
                "list_repeat", "repeat", "all", "列表循环" -> PlayMode.ListRepeat
                else -> return error("不支持的播放模式：$raw")
            }
            player.setMode(mode)
            return buildJsonObject {
                put("success", true)
                put("mode", player.state.value.mode.name.lowercase())
                put("message", "播放模式已切换")
            }.toString()
        }
    }

    private inner class SleepTimer : AgentTool {
        override val name = "sleep_timer"
        override val description = "启动或取消睡眠定时；启动后按分钟数倒计时暂停播放。"
        override val properties = mapOf(
            "minutes" to ToolParamSchema("integer", "多少分钟后暂停，1-1440"),
            "stop_after_song" to ToolParamSchema("boolean", "时间到后是否等当前歌曲播完"),
            "fade_out" to ToolParamSchema("boolean", "最后 20 秒是否淡出"),
            "cancel" to ToolParamSchema("boolean", "true=取消当前睡眠定时"),
        )
        override val required = emptyList<String>()
        override val isReadOnly = false
        override val group = AgentToolGroup.PLAYBACK
        override val risk = AgentToolRisk.WRITE

        override suspend fun execute(argumentsJson: String): String {
            val obj = parse(argumentsJson)
            if (obj?.get("cancel")?.jsonPrimitive?.contentOrNull?.toBoolean() == true) {
                player.cancelSleepTimer()
                return sleepJson("已取消睡眠定时")
            }
            val minutes = argInt(argumentsJson, "minutes")
                ?: return error("请提供 minutes，或 cancel=true")
            if (minutes !in 1..1440) return error("minutes 必须在 1-1440 之间")
            val stopAfterSong = obj?.get("stop_after_song")?.jsonPrimitive?.contentOrNull?.toBoolean() ?: false
            val fadeOut = obj?.get("fade_out")?.jsonPrimitive?.contentOrNull?.toBoolean() ?: false
            player.startSleepTimer(minutes, stopAfterSong, fadeOut)
            return sleepJson("睡眠定时已启动")
        }

        private fun sleepJson(message: String): String {
            val s = player.sleep.value
            return buildJsonObject {
                put("success", true)
                put("message", message)
                put("running", s.running)
                put("remaining_sec", s.remainingSec)
                put("stop_after_song", s.stopAfterSong)
                put("fade_out", s.fadeOut)
            }.toString()
        }
    }

    private inner class QueueRemove : AgentTool {
        override val name = "queue_remove"
        override val description = "从播放队列删除一首歌；可用 song_id 或从 1 开始的 position。"
        override val properties = mapOf(
            "song_id" to ToolParamSchema("integer", "要删除的歌曲 ID"),
            "position" to ToolParamSchema("integer", "队列位置，从 1 开始"),
        )
        override val required = emptyList<String>()
        override val isReadOnly = false
        override val group = AgentToolGroup.PLAYBACK
        override val risk = AgentToolRisk.WRITE

        override suspend fun execute(argumentsJson: String): String {
            val queue = player.queueSongs()
            if (queue.isEmpty()) return error("当前播放队列是空的")
            val id = argInt(argumentsJson, "song_id")
            val position = argInt(argumentsJson, "position")
            val target = when {
                id != null -> queue.firstOrNull { it.id == id }
                position != null -> queue.getOrNull(position - 1)
                else -> null
            } ?: return error("没有找到要删除的队列歌曲")
            player.removeFromQueue(target.id)
            return buildJsonObject {
                put("success", true)
                put("removed", target.title)
                put("current", player.state.value.currentSong?.title.orEmpty())
                put("queue_size", player.state.value.queueSize)
            }.toString()
        }
    }

    private inner class QueueMove : AgentTool {
        override val name = "queue_move"
        override val description = "移动播放队列中的歌曲位置，from/to 从 1 开始。"
        override val properties = mapOf(
            "from" to ToolParamSchema("integer", "原位置，从 1 开始"),
            "to" to ToolParamSchema("integer", "目标位置，从 1 开始"),
        )
        override val required = listOf("from", "to")
        override val isReadOnly = false
        override val group = AgentToolGroup.PLAYBACK
        override val risk = AgentToolRisk.WRITE

        override suspend fun execute(argumentsJson: String): String {
            val queue = player.queueSongs()
            val from = (argInt(argumentsJson, "from") ?: 0) - 1
            val to = (argInt(argumentsJson, "to") ?: 0) - 1
            if (from !in queue.indices || to !in queue.indices) return error("from/to 超出队列范围")
            player.moveInQueue(from, to)
            return buildJsonObject {
                put("success", true)
                put("from", from + 1)
                put("to", to + 1)
            }.toString()
        }
    }

    private inner class GetQueueState : AgentTool {
        override val name = "get_queue_state"
        override val description = "查看当前播放模式、睡眠定时和队列前几首。"
        override val properties = emptyMap<String, ToolParamSchema>()
        override val required = emptyList<String>()
        override val isReadOnly = true
        override val group = AgentToolGroup.PLAYBACK

        override suspend fun execute(argumentsJson: String): String {
            val state = player.state.value
            val sleep = player.sleep.value
            return buildJsonObject {
                put("success", true)
                put("current", state.currentSong?.title.orEmpty())
                put("playing", state.isPlaying)
                put("mode", state.mode.name.lowercase())
                put("queue_size", state.queueSize)
                put("sleep_running", sleep.running)
                put("sleep_remaining_sec", sleep.remainingSec)
                put("queue", buildJsonArray {
                    player.queueSongs().take(12).forEach { song ->
                        add(buildJsonObject {
                            put("song_id", song.id)
                            put("title", song.title)
                            put("artist", song.artist)
                        })
                    }
                })
            }.toString()
        }
    }

    private fun parse(json: String): JsonObject? = runCatching {
        Json.parseToJsonElement(json) as? JsonObject
    }.getOrNull()

    private fun argString(json: String, key: String): String =
        parse(json)?.get(key)?.jsonPrimitive?.contentOrNull.orEmpty()

    private fun argInt(json: String, key: String): Int? = argString(json, key).toIntOrNull()

    private fun error(message: String) = buildJsonObject {
        put("success", false)
        put("error", message)
    }.toString()
}
