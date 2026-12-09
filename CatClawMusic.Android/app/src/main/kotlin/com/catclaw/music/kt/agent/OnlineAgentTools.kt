package com.catclaw.music.kt.agent

import com.catclaw.music.kt.core.ai.AgentTool
import com.catclaw.music.kt.core.ai.AgentToolGroup
import com.catclaw.music.kt.core.ai.AgentToolRisk
import com.catclaw.music.kt.core.ai.MusicSourceRegistry
import com.catclaw.music.kt.core.ai.SourceSong
import com.catclaw.music.kt.core.ai.ToolParamSchema
import com.catclaw.music.kt.core.model.Song
import com.catclaw.music.kt.core.model.SongSource
import com.catclaw.music.kt.core.playback.PlayerController
import com.catclaw.music.kt.core.playback.SessionLauncher
import java.util.UUID
import javax.inject.Inject
import javax.inject.Singleton
import kotlin.math.abs
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonArray
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put

/**
 * 在线搜歌/播放。
 *
 * 工具只返回候选 ID；播放时才解析直链，模型拿不到也不需要 URL。
 * 解析出的临时 Song 不写曲库，id 用负数合成，避免与本地歌曲冲突。
 */
@Singleton
class OnlineAgentTools @Inject constructor(
    private val sources: MusicSourceRegistry,
    private val player: PlayerController,
    private val session: SessionLauncher,
    private val candidates: AgentCandidateStore,
    private val events: AgentToolUiEventBus,
) {

    val all: List<AgentTool> = listOf(SearchOnlineMusic(), PlayOnlineSong())

    private inner class SearchOnlineMusic : AgentTool {
        override val name = "search_online_music"
        override val description =
            "在线搜索歌曲（使用已启用的酷我/网易云等音源）。本地库没有时使用；返回 candidate_id，后续用 play_online_song 播放。"
        override val properties = mapOf(
            "keyword" to ToolParamSchema("string", "歌曲/歌手关键词"),
            "limit" to ToolParamSchema("integer", "最多返回条数，默认 8"),
            "source" to ToolParamSchema("string", "可选：指定音源 id，如 kuwo/netease"),
        )
        override val required = listOf("keyword")
        override val isReadOnly = true
        override val group = AgentToolGroup.ONLINE

        override suspend fun execute(argumentsJson: String): String {
            val keyword = argString(argumentsJson, "keyword").trim()
            if (keyword.isEmpty()) return error("请提供搜索关键词")
            val limit = (argInt(argumentsJson, "limit") ?: 8).coerceIn(1, 15)
            val sourceFilter = argString(argumentsJson, "source").trim()
            val configs = sources.all().filter { cfg ->
                cfg.enabled && (sourceFilter.isBlank() ||
                    cfg.id.equals(sourceFilter, ignoreCase = true) ||
                    cfg.name.equals(sourceFilter, ignoreCase = true))
            }
            if (configs.isEmpty()) return error("没有可用的在线音源")
            val errors = mutableListOf<String>()
            var picks: List<AgentCandidateStore.OnlinePick> = emptyList()
            for (cfg in configs) {
                val hits = runCatching { sources.search(cfg, keyword) }.getOrElse {
                    errors += "${cfg.name.ifBlank { cfg.id }}: ${it.message}"
                    emptyList()
                }
                if (hits.isEmpty()) continue
                picks = hits.take(limit).map { AgentCandidateStore.OnlinePick(cfg, it, cfg.name.ifBlank { cfg.id }) }
                break
            }
            if (picks.isEmpty()) {
                events.emit(MediaAgentEvent.OnlineSongs(UUID.randomUUID().toString(), keyword, emptyList()))
                return buildJsonObject {
                    put("success", false)
                    put("error", "没有找到在线歌曲")
                    if (errors.isNotEmpty()) put("errors", buildJsonArray { errors.forEach { add(JsonPrimitive(it)) } })
                }.toString()
            }
            candidates.putOnline(picks)
            val rows = picks.mapIndexed { index, pick ->
                OnlineCandidateRow(
                    candidateId = "$index",
                    source = pick.sourceName,
                    title = pick.song.name,
                    artist = pick.song.artist,
                    formats = pick.song.formats,
                )
            }
            events.emit(MediaAgentEvent.OnlineSongs(UUID.randomUUID().toString(), keyword, rows))
            return buildJsonObject {
                put("success", true)
                put("keyword", keyword)
                put("candidates", buildJsonArray {
                    rows.forEach { row ->
                        add(buildJsonObject {
                            put("candidate_id", row.candidateId)
                            put("source", row.source)
                            put("title", row.title)
                            put("artist", row.artist)
                            put("formats", row.formats)
                        })
                    }
                })
                put("hint", "让用户选一个候选后调用 play_online_song，candidate_id 原样传回")
            }.toString()
        }
    }

    private inner class PlayOnlineSong : AgentTool {
        override val name = "play_online_song"
        override val description =
            "播放 search_online_music 返回的在线歌曲候选；解析直链后直接进入当前队列播放，不写入曲库。"
        override val properties = mapOf(
            "candidate_id" to ToolParamSchema("string", "search_online_music 返回的 candidate_id"),
            "quality" to ToolParamSchema("string", "音质：flac/320k/128k；默认取候选最高音质"),
        )
        override val required = listOf("candidate_id")
        override val isReadOnly = false
        override val group = AgentToolGroup.ONLINE
        override val risk = AgentToolRisk.EXTERNAL

        override suspend fun execute(argumentsJson: String): String {
            val pick = candidates.online(argString(argumentsJson, "candidate_id"))
                ?: return error("在线候选已过期，请重新搜索")
            val requested = argString(argumentsJson, "quality").lowercase()
            val quality = when (requested) {
                "flac" -> "flac"
                "320k", "320" -> "320k"
                "128k", "128" -> "128k"
                else -> pick.song.bestQuality
            }
            val url = runCatching { sources.url(pick.config, pick.song, quality) }
                .getOrNull()
                ?.takeIf { it.startsWith("http://", true) || it.startsWith("https://", true) }
                ?: return error("这首歌暂时拿不到可播放直链，换一首或换音源试试")
            val song = Song(
                id = syntheticId(pick.config.id, pick.song.id),
                title = pick.song.name.ifBlank { "在线歌曲" },
                artist = pick.song.artist,
                filePath = url,
                source = SongSource.Cache,
                remoteId = "agent:${pick.config.id}:${pick.song.id}",
            )
            session.ensure()
            player.playSingle(song)
            events.emit(
                MediaAgentEvent.WriteResult(
                    UUID.randomUUID().toString(),
                    song.title,
                    "正在播放在线歌曲（${pick.sourceName} · $quality）",
                    true,
                ),
            )
            return buildJsonObject {
                put("success", true)
                put("title", song.title)
                put("artist", song.artist)
                put("source", pick.sourceName)
                put("quality", quality)
            }.toString()
        }
    }

    private fun syntheticId(sourceId: String, sourceSongId: String): Int {
        val raw = abs(("agent:$sourceId:$sourceSongId").hashCode().toLong())
        return -(100_000 + (raw % 800_000)).toInt()
    }

    private fun parse(json: String): JsonObject? = runCatching {
        Json.parseToJsonElement(json) as? JsonObject
    }.getOrNull()

    private fun argString(json: String, key: String): String =
        parse(json)?.get(key)?.jsonPrimitive?.contentOrNull.orEmpty()

    private fun argInt(json: String, key: String): Int? = argString(json, key).toIntOrNull()

    private fun error(message: String, hint: String? = null) = buildJsonObject {
        put("success", false)
        put("error", message)
        hint?.let { put("hint", it) }
    }.toString()
}
