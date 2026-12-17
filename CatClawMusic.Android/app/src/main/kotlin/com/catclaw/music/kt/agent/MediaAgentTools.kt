package com.catclaw.music.kt.agent

import com.catclaw.music.kt.core.ai.AgentTool
import com.catclaw.music.kt.core.ai.AgentToolGroup
import com.catclaw.music.kt.core.ai.AgentToolRisk
import com.catclaw.music.kt.core.ai.ToolParamSchema
import com.catclaw.music.kt.core.lyrics.LyricsState
import com.catclaw.music.kt.core.model.Song
import com.catclaw.music.kt.core.playback.PlayerApi
import com.catclaw.music.kt.data.db.LibraryDao
import com.catclaw.music.kt.data.db.toSong
import com.catclaw.music.kt.data.lyrics.LyricsReader
import com.catclaw.music.kt.data.lyrics.LyricsSettings
import com.catclaw.music.kt.data.permission.StorageAccess
import com.catclaw.music.kt.data.netease.OnlineSong
import com.catclaw.music.kt.data.repository.netease.NeteaseCatalogRepository
import com.catclaw.music.kt.lyrico.lyrics.LyricoLyricsFormat
import com.catclaw.music.kt.lyrico.lyrics.LyricoToLyrics
import com.catclaw.music.kt.lyrico.search.CoverSearchService
import com.catclaw.music.kt.lyrico.search.CoverWriteOutcome
import com.catclaw.music.kt.lyrico.search.CoverWriter
import com.catclaw.music.kt.lyrico.search.LyricsSearchService
import com.catclaw.music.kt.lyrico.search.LyricsTarget
import com.catclaw.music.kt.lyrico.write.EditableTags
import com.catclaw.music.kt.lyrico.write.LyricsWriteOutcome
import com.catclaw.music.kt.lyrico.write.LyricsWriter
import com.catclaw.music.kt.lyrico.write.TagEditor
import com.catclaw.music.kt.lyrico.write.TagReadOutcome
import com.catclaw.music.kt.lyrico.write.TagSyncService
import com.catclaw.music.kt.lyrico.write.TagWriteOutcome
import java.util.UUID
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonArray
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put

/**
 * 歌词 / 封面 / 元数据能力。
 *
 * 读工具可以直接给模型；写工具标 EXTERNAL，必须经过 Agent 的审批口，并且只接受
 * 本类搜索出来、存在 [AgentCandidateStore] 里的 candidate_id —— 不让模型自己拼 URL
 * 或歌词正文。
 */
@Singleton
class MediaAgentTools @Inject constructor(
    private val player: PlayerApi,
    private val library: LibraryDao,
    private val lyricsReader: LyricsReader,
    private val lyricsSettings: LyricsSettings,
    private val lyricsSearch: LyricsSearchService,
    private val lyricsWriter: LyricsWriter,
    private val coverSearch: CoverSearchService,
    private val coverWriter: CoverWriter,
    private val tagEditor: TagEditor,
    private val tagSync: TagSyncService,
    private val catalog: NeteaseCatalogRepository,
    private val candidates: AgentCandidateStore,
    private val events: AgentToolUiEventBus,
) {

    val all: List<AgentTool> = listOf(
        GetCurrentLyrics(),
        SearchLyrics(),
        MatchLyrics(),
        ApplyLyrics(),
        SetLyricsDisplay(),
        SeekToLyric(),
        SearchCovers(),
        ApplyCover(),
        GetSongMetadata(),
        SearchOnlineMetadata(),
        PrepareMetadataUpdate(),
        ApplyMetadataUpdate(),
    )

    private inner class GetCurrentLyrics : AgentTool {
        override val name = "get_current_lyrics"
        override val description = "查看当前播放歌曲的当前句、下一句、翻译、罗马音和播放位置。"
        override val properties = emptyMap<String, ToolParamSchema>()
        override val required = emptyList<String>()
        override val isReadOnly = true
        override val group = AgentToolGroup.LYRICS

        override suspend fun execute(argumentsJson: String): String {
            val song = currentSong() ?: return error("当前没有正在播放的歌曲")
            val lyrics = runCatching { lyricsReader.loadFor(song) }.getOrNull()
                ?: return successWithHint(false, "这首歌还没有歌词", "可以让我搜索并匹配歌词")
            val position = player.currentPositionMs()
            val presentation = LyricsState.present(lyrics, position)
            return buildJsonObject {
                put("success", true)
                put("song", song.title)
                put("artist", song.artist)
                put("position_ms", position)
                put("line_count", lyrics.lines.size)
                put("show_translation", lyricsSettings.showTranslation.value)
                put("show_roma", lyricsSettings.showRoma.value)
                presentation?.let { p ->
                    put("current_line", p.line.text)
                    put("next_line", p.nextLine?.text.orEmpty())
                    put("translation", p.line.translation.orEmpty())
                    put("roma", p.line.roma.orEmpty())
                    put("fill_progress", p.fillProgress)
                } ?: put("current_line", "")
            }.toString()
        }
    }

    private inner class SearchLyrics : AgentTool {
        override val name = "search_lyrics"
        override val description = "为当前歌曲或指定歌曲搜索歌词候选；返回 candidate_id，后续用 apply_lyrics 写回。"
        override val properties = mapOf(
            "song_id" to ToolParamSchema("integer", "歌曲 ID；不填则用当前播放歌曲"),
            "title" to ToolParamSchema("string", "可选：覆盖搜索歌名"),
            "artist" to ToolParamSchema("string", "可选：覆盖搜索歌手"),
        )
        override val required = emptyList<String>()
        override val isReadOnly = true
        override val group = AgentToolGroup.LYRICS

        override suspend fun execute(argumentsJson: String): String {
            val song = resolveSong(argumentsJson) ?: return error("请提供 song_id，或先播放一首歌")
            val title = argString(argumentsJson, "title").ifBlank { song.title }
            val artist = argString(argumentsJson, "artist").ifBlank { song.artist }
            val target = LyricsTarget(
                title = title,
                artist = artist,
                album = song.album,
                durationMs = song.durationSeconds * 1000L,
            )
            val result = runCatching { lyricsSearch.search(target) }
                .getOrElse { return error("歌词搜索失败：${it.message}") }
            candidates.putLyrics(song.id, result.candidates)
            val top = result.candidates.take(8)
            if (top.isEmpty()) {
                events.emit(
                    MediaAgentEvent.LyricsCandidates(
                        id = UUID.randomUUID().toString(),
                        songTitle = song.title,
                        rows = emptyList(),
                        errors = result.errors,
                    ),
                )
                return successWithHint(false, "没有找到可用的歌词候选", result.errors.firstOrNull())
            }
            val rows = top.mapIndexed { index, c ->
                LyricsCandidateRow(
                    candidateId = "${song.id}:$index",
                    source = c.sourceName.ifBlank { c.sourceId },
                    title = c.trackTitle.ifBlank { title },
                    artist = c.artist,
                    synced = c.isSynced,
                    wordByWord = c.lyrics.original.any { it.words.size > 1 },
                    score = c.score,
                )
            }
            events.emit(
                MediaAgentEvent.LyricsCandidates(
                    id = UUID.randomUUID().toString(),
                    songTitle = song.title,
                    rows = rows,
                    errors = result.errors,
                ),
            )
            return buildJsonObject {
                put("success", true)
                put("song_id", song.id)
                put("song", song.title)
                put("candidates", buildLyricsCandidatesJson(rows))
                if (result.errors.isNotEmpty()) {
                    put("errors", buildJsonArray { result.errors.forEach { add(JsonPrimitive(it)) } })
                }
                put("hint", "让用户选一个候选后调用 apply_lyrics；candidate_id 原样传回")
            }.toString()
        }
    }

    private inner class MatchLyrics : AgentTool {
        override val name = "match_lyrics"
        override val description = "自动匹配当前歌曲最合适的歌词；只返回最佳候选，不写文件。"
        override val properties = mapOf("song_id" to ToolParamSchema("integer", "歌曲 ID；不填则用当前播放歌曲"))
        override val required = emptyList<String>()
        override val isReadOnly = true
        override val group = AgentToolGroup.LYRICS

        override suspend fun execute(argumentsJson: String): String {
            val song = resolveSong(argumentsJson) ?: return error("请提供 song_id，或先播放一首歌")
            val target = songTarget(song)
            val match = runCatching { lyricsSearch.autoMatchDetailed(target) }
                .getOrElse { return error("自动匹配失败：${it.message}") }
            val best = match.candidate ?: return successWithHint(false, "没有匹配到歌词", match.errors.firstOrNull())
            candidates.putLyrics(song.id, listOf(best))
            val row = LyricsCandidateRow(
                candidateId = "${song.id}:0",
                source = best.sourceName.ifBlank { best.sourceId },
                title = best.trackTitle.ifBlank { song.title },
                artist = best.artist,
                synced = best.isSynced,
                wordByWord = best.lyrics.original.any { it.words.size > 1 },
                score = best.score,
            )
            events.emit(MediaAgentEvent.LyricsCandidates(UUID.randomUUID().toString(), song.title, listOf(row), match.errors))
            return buildJsonObject {
                put("success", true)
                put("song_id", song.id)
                put("candidate", buildLyricsCandidateJson(row))
                put("hint", "确认后调用 apply_lyrics，candidate_id=${row.candidateId}")
            }.toString()
        }
    }

    private inner class ApplyLyrics : AgentTool {
        override val name = "apply_lyrics"
        override val description = "把 search_lyrics/match_lyrics 返回的候选写进歌曲歌词；会改文件，需要用户确认。"
        override val properties = mapOf(
            "song_id" to ToolParamSchema("integer", "歌曲 ID；不填则用当前播放歌曲"),
            "candidate_id" to ToolParamSchema("string", "search_lyrics 返回的 candidate_id"),
            "format" to ToolParamSchema("string", "写入格式：plain/enhanced/verbatim/ttml，默认 plain"),
        )
        override val required = listOf("candidate_id")
        override val isReadOnly = false
        override val group = AgentToolGroup.LYRICS
        override val risk = AgentToolRisk.EXTERNAL

        override suspend fun execute(argumentsJson: String): String {
            val song = resolveSong(argumentsJson) ?: return error("请提供 song_id，或先播放一首歌")
            if (!hasAllFilesAccess()) return permissionError()
            val id = argString(argumentsJson, "candidate_id")
            val candidate = candidates.lyrics(song.id, id)
                ?: return error("候选已过期，请重新搜索歌词")
            val lyrics = LyricoToLyrics.convert(candidate.lyrics, song.title)
                ?: return error("这个候选没有可写入的歌词")
            val format = lyricsFormat(argString(argumentsJson, "format"))
            val outcome = runCatching { lyricsWriter.write(song, lyrics, format) }
                .getOrElse { return writeResult(song, false, "歌词写入失败：${it.message}") }
            return when (outcome) {
                is LyricsWriteOutcome.Success -> writeResult(
                    song,
                    true,
                    when {
                        outcome.wroteToRemote -> "已写回 NAS 并应用「${song.title}」的歌词"
                        outcome.remoteApplied -> "写回 NAS 未完成，已应用「${song.title}」的歌词（保存到应用曲库）"
                        else -> "已写入「${song.title}」的歌词"
                    },
                )
                is LyricsWriteOutcome.Unsupported -> writeResult(song, false, "这首歌不支持写歌词：${outcome.reason}")
                is LyricsWriteOutcome.Failed -> writeResult(song, false, "歌词写入失败：${outcome.message}")
            }
        }
    }

    private inner class SetLyricsDisplay : AgentTool {
        override val name = "set_lyrics_display"
        override val description = "切换歌词翻译、罗马音或单双句显示。"
        override val properties = mapOf(
            "show_translation" to ToolParamSchema("boolean", "是否显示翻译"),
            "show_roma" to ToolParamSchema("boolean", "是否显示罗马音"),
            "line_mode" to ToolParamSchema("boolean", "true=逐行模式，false=原文模式"),
        )
        override val required = emptyList<String>()
        override val isReadOnly = false
        override val group = AgentToolGroup.PLAYBACK

        override suspend fun execute(argumentsJson: String): String {
            val obj = parse(argumentsJson)
            if (obj == null) return error("参数不是合法 JSON")
            if (obj.containsKey("show_translation")) {
                obj["show_translation"]?.jsonPrimitive?.booleanOrNull?.let(lyricsSettings::setShowTranslation)
            }
            if (obj.containsKey("show_roma")) {
                obj["show_roma"]?.jsonPrimitive?.booleanOrNull?.let(lyricsSettings::setShowRoma)
            }
            if (obj.containsKey("line_mode")) {
                obj["line_mode"]?.jsonPrimitive?.booleanOrNull?.let(lyricsSettings::setLineMode)
            }
            return buildJsonObject {
                put("success", true)
                put("show_translation", lyricsSettings.showTranslation.value)
                put("show_roma", lyricsSettings.showRoma.value)
                put("line_mode", lyricsSettings.lineMode.value)
            }.toString()
        }
    }

    private inner class SeekToLyric : AgentTool {
        override val name = "seek_to_lyric"
        override val description = "跳到当前歌词的指定行：可用 line_index，或按 line_text 模糊查找。"
        override val properties = mapOf(
            "line_index" to ToolParamSchema("integer", "歌词行下标，从 0 开始"),
            "line_text" to ToolParamSchema("string", "要跳转的歌词文本片段"),
        )
        override val required = emptyList<String>()
        override val isReadOnly = false
        override val group = AgentToolGroup.PLAYBACK

        override suspend fun execute(argumentsJson: String): String {
            val song = currentSong() ?: return error("当前没有正在播放的歌曲")
            val lyrics = runCatching { lyricsReader.loadFor(song) }.getOrNull()
                ?: return error("这首歌还没有歌词")
            val index = argIntOrNull(argumentsJson, "line_index")
            val text = argString(argumentsJson, "line_text")
            val line = when {
                index != null -> lyrics.lines.getOrNull(index)
                text.isNotBlank() -> lyrics.lines.firstOrNull { it.text.contains(text, ignoreCase = true) }
                else -> null
            } ?: return error("没有找到目标歌词行")
            player.seekTo(line.startMs)
            return buildJsonObject {
                put("success", true)
                put("line", line.text)
                put("start_ms", line.startMs)
            }.toString()
        }
    }

    private inner class SearchCovers : AgentTool {
        override val name = "search_covers"
        override val description = "为当前歌曲或指定歌曲搜索封面候选，返回 candidate_id，后续用 apply_cover 写入。"
        override val properties = mapOf("song_id" to ToolParamSchema("integer", "歌曲 ID；不填则用当前播放歌曲"))
        override val required = emptyList<String>()
        override val isReadOnly = true
        override val group = AgentToolGroup.COVER

        override suspend fun execute(argumentsJson: String): String {
            val song = resolveSong(argumentsJson) ?: return error("请提供 song_id，或先播放一首歌")
            val result = runCatching { coverSearch.search(songTarget(song)) }
                .getOrElse { return error("封面搜索失败：${it.message}") }
            candidates.putCovers(song.id, result)
            val top = result.take(8)
            val rows = top.mapIndexed { index, c ->
                CoverCandidateRow(
                    candidateId = "${song.id}:$index",
                    source = c.sourceName.ifBlank { c.sourceId },
                    title = c.title.ifBlank { song.title },
                    artist = c.artist.ifBlank { song.artist },
                    album = c.album,
                    score = c.score,
                )
            }
            events.emit(MediaAgentEvent.CoverCandidates(UUID.randomUUID().toString(), song.title, rows))
            if (rows.isEmpty()) return successWithHint(false, "没有找到封面候选")
            return buildJsonObject {
                put("success", true)
                put("song_id", song.id)
                put("candidates", buildCoverCandidatesJson(rows))
                put("hint", "让用户选一个候选后调用 apply_cover；candidate_id 原样传回")
            }.toString()
        }
    }

    private inner class ApplyCover : AgentTool {
        override val name = "apply_cover"
        override val description = "把 search_covers 返回的封面写进歌曲；会改文件，需要用户确认。"
        override val properties = mapOf(
            "song_id" to ToolParamSchema("integer", "歌曲 ID；不填则用当前播放歌曲"),
            "candidate_id" to ToolParamSchema("string", "search_covers 返回的 candidate_id"),
        )
        override val required = listOf("candidate_id")
        override val isReadOnly = false
        override val group = AgentToolGroup.COVER
        override val risk = AgentToolRisk.EXTERNAL

        override suspend fun execute(argumentsJson: String): String {
            val song = resolveSong(argumentsJson) ?: return error("请提供 song_id，或先播放一首歌")
            if (!hasAllFilesAccess()) return permissionError()
            val candidate = candidates.cover(song.id, argString(argumentsJson, "candidate_id"))
                ?: return error("封面候选已过期，请重新搜索")
            val outcome = runCatching { coverWriter.write(song, candidate) }
                .getOrElse { return writeResult(song, false, "封面写入失败：${it.message}") }
            return when (outcome) {
                is CoverWriteOutcome.Success -> writeResult(song, true, "封面已写入「${song.title}」")
                is CoverWriteOutcome.AppOnly -> writeResult(song, true, "原文件不支持封面，已写入 App 内封面：${outcome.reason}")
                is CoverWriteOutcome.Unsupported -> writeResult(song, false, "这首歌不支持写封面：${outcome.reason}")
                is CoverWriteOutcome.Failed -> writeResult(song, false, "封面写入失败：${outcome.message}")
            }
        }
    }

    private inner class GetSongMetadata : AgentTool {
        override val name = "get_song_metadata"
        override val description = "读取当前歌曲或指定歌曲的音频标签、曲库字段和可写性。"
        override val properties = mapOf("song_id" to ToolParamSchema("integer", "歌曲 ID；不填则用当前播放歌曲"))
        override val required = emptyList<String>()
        override val isReadOnly = true
        override val group = AgentToolGroup.METADATA

        override suspend fun execute(argumentsJson: String): String {
            val song = resolveSong(argumentsJson) ?: return error("请提供 song_id，或先播放一首歌")
            val entity = library.songById(song.id)
            val outcome = runCatching { tagEditor.read(song.filePath) }.getOrNull()
            return buildJsonObject {
                put("success", true)
                put("song_id", song.id)
                put("title", song.title)
                put("artist", song.artist)
                put("album", song.album)
                put("file_path", song.filePath)
                put("supported", outcome is TagReadOutcome.Success)
                when (outcome) {
                    is TagReadOutcome.Success -> put("tags", tagsJson(outcome.tags))
                    is TagReadOutcome.Unsupported -> put("reason", outcome.reason)
                    is TagReadOutcome.Failed -> put("reason", outcome.message)
                    null -> put("reason", "读取标签失败")
                }
                entity?.let {
                    put("genre", it.genre.orEmpty())
                    put("year", it.year)
                    put("track_number", it.trackNumber)
                }
            }.toString()
        }
    }

    private inner class SearchOnlineMetadata : AgentTool {
        override val name = "search_online_metadata"
        override val description = "联网搜索歌曲元数据候选（标题/歌手/专辑），只返回候选，不写文件。"
        override val properties = mapOf(
            "query" to ToolParamSchema("string", "搜索关键词，如歌名 + 歌手"),
        )
        override val required = listOf("query")
        override val isReadOnly = true
        override val group = AgentToolGroup.METADATA

        override suspend fun execute(argumentsJson: String): String {
            val query = argString(argumentsJson, "query").trim()
            if (query.isEmpty()) return error("请提供搜索关键词")
            val hits = runCatching { catalog.searchSongs(query, pageSize = 8).take(8) }
                .getOrElse { return error("元数据搜索失败：${it.message}") }
            val rows = hits.mapIndexed { index, s: OnlineSong ->
                MetadataCandidateRow(index, s.title, s.artist, s.album)
            }
            events.emit(MediaAgentEvent.MetadataCandidates(UUID.randomUUID().toString(), query, rows))
            return buildJsonObject {
                put("success", true)
                put("query", query)
                put("candidates", buildJsonArray {
                    hits.forEach { s ->
                        add(buildJsonObject {
                            put("title", s.title)
                            put("artist", s.artist)
                            put("album", s.album)
                            put("cover_url", s.coverUrl.orEmpty())
                        })
                    }
                })
                put("hint", "选定候选后，把 title/artist/album 传给 prepare_metadata_update")
            }.toString()
        }
    }

    private inner class PrepareMetadataUpdate : AgentTool {
        override val name = "prepare_metadata_update"
        override val description = "准备修改歌曲元数据：读取原标签、生成变更 diff，返回 change_id；不会写文件。"
        override val properties = mapOf(
            "song_id" to ToolParamSchema("integer", "歌曲 ID；不填则用当前播放歌曲"),
            "title" to ToolParamSchema("string", "新标题；不传表示不修改"),
            "artist" to ToolParamSchema("string", "新歌手"),
            "album" to ToolParamSchema("string", "新专辑"),
            "album_artist" to ToolParamSchema("string", "新专辑艺人"),
            "genre" to ToolParamSchema("string", "新流派"),
            "date" to ToolParamSchema("string", "新日期/年份"),
            "track_number" to ToolParamSchema("string", "新音轨号"),
            "disc_number" to ToolParamSchema("string", "新碟号"),
            "composer" to ToolParamSchema("string", "新作曲"),
            "lyricist" to ToolParamSchema("string", "新作词"),
            "comment" to ToolParamSchema("string", "新注释"),
        )
        override val required = emptyList<String>()
        override val isReadOnly = true
        override val group = AgentToolGroup.METADATA

        override suspend fun execute(argumentsJson: String): String {
            val song = resolveSong(argumentsJson) ?: return error("请提供 song_id，或先播放一首歌")
            if (!hasAllFilesAccess()) return permissionError()
            val read = runCatching { tagEditor.read(song.filePath) }.getOrNull()
                ?: return error("读取标签失败")
            val original = when (read) {
                is TagReadOutcome.Success -> read.tags
                is TagReadOutcome.Unsupported -> return error("这首歌不支持写标签：${read.reason}")
                is TagReadOutcome.Failed -> return error("读取标签失败：${read.message}")
            }
            val obj = parse(argumentsJson) ?: return error("参数不是合法 JSON")
            var edited = original
            fun applyIf(key: String, transform: (EditableTags, String) -> EditableTags) {
                if (obj.containsKey(key)) edited = transform(edited, argString(argumentsJson, key))
            }
            applyIf("title") { t, v -> t.copy(title = v) }
            applyIf("artist") { t, v -> t.copy(artist = v) }
            applyIf("album") { t, v -> t.copy(album = v) }
            applyIf("album_artist") { t, v -> t.copy(albumArtist = v) }
            applyIf("genre") { t, v -> t.copy(genre = v) }
            applyIf("date") { t, v -> t.copy(date = v) }
            applyIf("track_number") { t, v -> t.copy(trackNumber = v) }
            applyIf("disc_number") { t, v -> t.copy(discNumber = v) }
            applyIf("composer") { t, v -> t.copy(composer = v) }
            applyIf("lyricist") { t, v -> t.copy(lyricist = v) }
            applyIf("comment") { t, v -> t.copy(comment = v) }
            if (edited == original) return successWithHint(false, "没有提供任何要修改的字段")
            val entity = library.songById(song.id)
            val changeId = UUID.randomUUID().toString()
            candidates.putPendingMetadata(
                changeId,
                AgentCandidateStore.PendingMetadata(
                    songId = song.id,
                    filePath = song.filePath,
                    title = song.title,
                    original = original,
                    edited = edited,
                    currentGenre = entity?.genre,
                    currentYear = entity?.year ?: 0,
                    currentTrack = entity?.trackNumber ?: 0,
                ),
            )
            val rows = diffRows(original, edited)
            events.emit(MediaAgentEvent.MetadataDiff(UUID.randomUUID().toString(), song.title, changeId, rows))
            return buildJsonObject {
                put("success", true)
                put("change_id", changeId)
                put("diff", buildJsonArray {
                    rows.forEach { row ->
                        add(buildJsonObject {
                            put("field", row.field)
                            put("old", row.oldValue)
                            put("new", row.newValue)
                        })
                    }
                })
                put("hint", "确认后调用 apply_metadata_update，change_id 原样传回")
            }.toString()
        }
    }

    private inner class ApplyMetadataUpdate : AgentTool {
        override val name = "apply_metadata_update"
        override val description = "执行 prepare_metadata_update 生成的标签修改；会改文件，需要用户确认。"
        override val properties = mapOf("change_id" to ToolParamSchema("string", "prepare_metadata_update 返回的 change_id"))
        override val required = listOf("change_id")
        override val isReadOnly = false
        override val group = AgentToolGroup.METADATA
        override val risk = AgentToolRisk.EXTERNAL

        override suspend fun execute(argumentsJson: String): String {
            if (!hasAllFilesAccess()) return permissionError()
            val changeId = argString(argumentsJson, "change_id")
            val pending = candidates.pendingMetadata(changeId)
                ?: return error("修改已过期，请重新 prepare_metadata_update")
            val outcome = runCatching { tagEditor.write(pending.filePath, pending.original, pending.edited) }
                .getOrElse { return writeResultById(pending.songId, pending.title, false, "标签写入失败：${it.message}") }
            return when (outcome) {
                is TagWriteOutcome.Success -> {
                    if (outcome.changed.isEmpty()) {
                        return successWithHint(false, "没有实际改动")
                    }
                    val synced = runCatching {
                        tagSync.sync(
                            songId = pending.songId,
                            edited = pending.edited,
                            currentGenre = pending.currentGenre,
                            currentYear = pending.currentYear,
                            currentTrack = pending.currentTrack,
                        )
                    }.getOrDefault(false)
                    candidates.dropPendingMetadata(changeId)
                    val message = if (synced) "标签已写入，曲库已同步" else "标签已写入，但曲库同步失败"
                    writeResultById(pending.songId, pending.title, true, message)
                }
                is TagWriteOutcome.Unsupported -> writeResultById(pending.songId, pending.title, false, "不支持写入：${outcome.reason}")
                is TagWriteOutcome.Failed -> writeResultById(pending.songId, pending.title, false, "写入失败：${outcome.message}")
            }
        }
    }

    // ── shared helpers ─────────────────────────────────────────────

    private fun currentSong(): Song? = player.state.value.currentSong

    private suspend fun resolveSong(argumentsJson: String): Song? {
        val id = argIntOrNull(argumentsJson, "song_id")
        if (id != null && id > 0) return library.songById(id)?.toSong()
        return currentSong()
    }

    private fun songTarget(song: Song) = LyricsTarget(
        title = song.title,
        artist = song.artist,
        album = song.album,
        durationMs = song.durationSeconds * 1000L,
    )

    private fun hasAllFilesAccess(): Boolean = StorageAccess.hasAllFilesAccess()

    private fun permissionError() = buildJsonObject {
        put("success", false)
        val android11 = StorageAccess.canUseAllFilesAccess()
        put(
            "error",
            if (android11) "需要「所有文件访问」权限才能修改歌词/封面/标签"
            else "Android 10 暂不支持直接修改公共存储中的歌词/封面/标签",
        )
        put(
            "hint",
            if (android11) "请到系统设置授予本应用所有文件访问权限后重试"
            else "Android 10 仍可在线播放、搜索歌词和封面；本地文件写回需 Android 11+",
        )
    }.toString()

    private fun error(message: String, hint: String? = null) = buildJsonObject {
        put("success", false)
        put("error", message)
        hint?.let { put("hint", it) }
    }.toString()

    private fun successWithHint(success: Boolean, message: String, hint: String? = null) = buildJsonObject {
        put("success", success)
        put("message", message)
        hint?.let { put("hint", it) }
    }.toString()

    private fun writeResult(song: Song, success: Boolean, message: String): String =
        writeResultById(song.id, song.title, success, message)

    private fun writeResultById(songId: Int, title: String, success: Boolean, message: String): String {
        events.emit(MediaAgentEvent.WriteResult(UUID.randomUUID().toString(), title, message, success))
        return buildJsonObject {
            put("success", success)
            put("song_id", songId)
            put("message", message)
        }.toString()
    }

    private fun parse(json: String): JsonObject? = runCatching {
        Json.parseToJsonElement(json) as? JsonObject
    }.getOrNull()

    private fun argString(json: String, key: String): String {
        val obj = parse(json) ?: return ""
        return obj[key]?.jsonPrimitive?.contentOrNull.orEmpty()
    }

    private fun argIntOrNull(json: String, key: String): Int? = argString(json, key).toIntOrNull()

    private fun lyricsFormat(raw: String): LyricoLyricsFormat = when (raw.lowercase()) {
        "enhanced" -> LyricoLyricsFormat.ENHANCED
        "verbatim" -> LyricoLyricsFormat.VERBATIM
        "ttml" -> LyricoLyricsFormat.TTML
        else -> LyricoLyricsFormat.PLAIN
    }

    private fun buildLyricsCandidatesJson(rows: List<LyricsCandidateRow>) = buildJsonArray {
        rows.forEach { add(buildLyricsCandidateJson(it)) }
    }

    private fun buildLyricsCandidateJson(row: LyricsCandidateRow) = buildJsonObject {
        put("candidate_id", row.candidateId)
        put("source", row.source)
        put("title", row.title)
        put("artist", row.artist)
        put("synced", row.synced)
        put("word_by_word", row.wordByWord)
        put("score", row.score)
    }

    private fun buildCoverCandidatesJson(rows: List<CoverCandidateRow>) = buildJsonArray {
        rows.forEach { row ->
            add(buildJsonObject {
                put("candidate_id", row.candidateId)
                put("source", row.source)
                put("title", row.title)
                put("artist", row.artist)
                put("album", row.album)
                put("score", row.score)
            })
        }
    }

    private fun tagsJson(tags: EditableTags) = buildJsonObject {
        put("title", tags.title)
        put("artist", tags.artist)
        put("album", tags.album)
        put("album_artist", tags.albumArtist)
        put("genre", tags.genre)
        put("date", tags.date)
        put("track_number", tags.trackNumber)
        put("disc_number", tags.discNumber)
        put("composer", tags.composer)
        put("lyricist", tags.lyricist)
        put("comment", tags.comment)
    }

    private fun diffRows(old: EditableTags, new: EditableTags): List<MetadataDiffRow> {
        val rows = mutableListOf<MetadataDiffRow>()
        fun add(field: String, a: String, b: String) {
            if (a != b) rows += MetadataDiffRow(field, a, b)
        }
        add("标题", old.title, new.title)
        add("歌手", old.artist, new.artist)
        add("专辑", old.album, new.album)
        add("专辑艺人", old.albumArtist, new.albumArtist)
        add("流派", old.genre, new.genre)
        add("日期", old.date, new.date)
        add("音轨号", old.trackNumber, new.trackNumber)
        add("碟号", old.discNumber, new.discNumber)
        add("作曲", old.composer, new.composer)
        add("作词", old.lyricist, new.lyricist)
        add("注释", old.comment, new.comment)
        return rows
    }
}
