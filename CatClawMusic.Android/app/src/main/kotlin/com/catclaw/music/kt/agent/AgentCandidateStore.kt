package com.catclaw.music.kt.agent

import com.catclaw.music.kt.core.ai.MusicSourceConfig
import com.catclaw.music.kt.core.ai.SourceSong
import com.catclaw.music.kt.lyrico.search.CoverCandidate
import com.catclaw.music.kt.lyrico.search.LyricsCandidate
import com.catclaw.music.kt.lyrico.write.EditableTags
import javax.inject.Inject
import javax.inject.Singleton
import android.os.SystemClock

/**
 * 一次 Agent 工具调用的候选/待确认修改。
 *
 * 模型只拿到字符串 candidate_id；写入工具按 id 回查，避免模型自己拼 URL 或歌词正文。
 * 候选有 TTL，防止几轮之后还拿旧候选去写已经换过的歌。
 */
@Singleton
class AgentCandidateStore @Inject constructor() {

    data class OnlinePick(
        val config: MusicSourceConfig,
        val song: SourceSong,
        val sourceName: String,
    )

    data class PendingMetadata(
        val songId: Int,
        val filePath: String,
        val title: String,
        val original: EditableTags,
        val edited: EditableTags,
        val currentGenre: String?,
        val currentYear: Int,
        val currentTrack: Int,
    )

    private data class Timed<T>(val value: T, val at: Long = SystemClock.elapsedRealtime())

    private val lyrics = mutableMapOf<Int, Timed<List<LyricsCandidate>>>()
    private val covers = mutableMapOf<Int, Timed<List<CoverCandidate>>>()
    private var online: Timed<List<OnlinePick>>? = null
    private val pendingMetadata = mutableMapOf<String, Timed<PendingMetadata>>()

    @Synchronized
    fun putLyrics(songId: Int, candidates: List<LyricsCandidate>) {
        lyrics[songId] = Timed(candidates)
    }

    @Synchronized
    fun lyrics(songId: Int, candidateId: String): LyricsCandidate? {
        val list = fresh(lyrics[songId])?.value ?: return null
        return list.getOrNull(indexOf(candidateId))
    }

    @Synchronized
    fun putCovers(songId: Int, candidates: List<CoverCandidate>) {
        covers[songId] = Timed(candidates)
    }

    @Synchronized
    fun cover(songId: Int, candidateId: String): CoverCandidate? {
        val list = fresh(covers[songId])?.value ?: return null
        return list.getOrNull(indexOf(candidateId))
    }

    @Synchronized
    fun putOnline(picks: List<OnlinePick>) {
        online = Timed(picks)
    }

    @Synchronized
    fun online(candidateId: String): OnlinePick? {
        val list = fresh(online)?.value ?: return null
        return list.getOrNull(indexOf(candidateId))
    }

    @Synchronized
    fun putPendingMetadata(id: String, pending: PendingMetadata) {
        pendingMetadata[id] = Timed(pending)
    }

    @Synchronized
    fun pendingMetadata(id: String): PendingMetadata? = fresh(pendingMetadata[id])?.value

    @Synchronized
    fun dropPendingMetadata(id: String) {
        pendingMetadata.remove(id)
    }

    private fun <T> fresh(entry: Timed<T>?): Timed<T>? {
        if (entry == null) return null
        return if (SystemClock.elapsedRealtime() - entry.at <= TTL_MS) entry else null
    }

    private fun indexOf(id: String): Int = id.substringAfterLast(':').toIntOrNull() ?: -1

    private companion object {
        const val TTL_MS = 10 * 60_000L
    }
}
