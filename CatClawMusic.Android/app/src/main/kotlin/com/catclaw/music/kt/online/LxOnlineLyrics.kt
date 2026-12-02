package com.catclaw.music.kt.online

import com.catclaw.music.kt.core.diagnostic.AppLog
import com.catclaw.music.kt.core.model.Song
import com.catclaw.music.kt.data.lyrics.OnlineLyricsSource
import com.catclaw.music.kt.data.lyrics.OnlineLyricsSource.LyricsStreams
import com.catclaw.music.kt.lxmusic.LxMusicRepository
import com.catclaw.music.kt.lyrico.search.LyricsSearchService
import com.catclaw.music.kt.lyrico.search.LyricsTarget
import javax.inject.Inject
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive

/**
 * LX 歌曲的在线歌词：**Lyrico 优先，未命中回退 lx 内置源的歌词接口**。
 *
 * lx 歌词接口返回 `{lyric, tlyric, rlyric, lxlyric}`，这里把前三条分别映射到
 * 原文/译文/罗马音（`OnlineLyricsSource.LyricsStreams`），由 `LyricsReader` 合并进 `Lyrics`。
 * 逐字流 `lxlyric` 暂不接（Lyrico 命中时优先用它的逐字）。
 *
 * 不阻塞播放：取词失败只返回 null，由 LyricsReader 落「暂无歌词」。
 */
class LxOnlineLyrics @Inject constructor(
    private val lyricoSearch: LyricsSearchService,
    private val lxRepository: LxMusicRepository,
) : OnlineLyricsSource {

    private val json = Json { ignoreUnknownKeys = true; isLenient = true }

    override suspend fun lyricsFor(song: Song): String? = lyricStreamsFor(song)?.lrc

    override suspend fun lyricStreamsFor(song: Song): LyricsStreams? {
        val remoteId = song.remoteId ?: return null
        if (!remoteId.startsWith("lx:")) return null

        val target = LyricsTarget(
            title = song.title,
            artist = song.artist,
            album = song.album,
            durationMs = song.durationSeconds * 1000L,
        )
        // 播放页对首屏有要求：给 Lyrico 8 秒，超时就落到 lx 源
        val lyrico = runCatching {
            withTimeoutOrNull(LYRIC_TIMEOUT_MS) { lyricoSearch.autoMatch(target) }
        }.onFailure { AppLog.w(TAG, "lyrico lyric failed: ${it.message}") }.getOrNull()
        lyrico?.lyrics?.rawPlainLrc?.takeIf { it.isNotBlank() }?.let {
            return LyricsStreams(lrc = it)
        }

        val lxSong = lxRepository.songByRemoteId(remoteId) ?: return null
        val raw = runCatching { lxRepository.lyric(lxSong) }.getOrNull() ?: return null
        return parseLxStreams(raw)?.also { streams ->
            AppLog.d(
                TAG,
                "lx lyric streams song=$remoteId lrc=${streams.lrc?.length ?: 0} " +
                    "t=${streams.translation?.length ?: 0} r=${streams.roma?.length ?: 0}",
            )
        }
    }

    private fun parseLxStreams(raw: String): LyricsStreams? = runCatching {
        val obj = json.parseToJsonElement(raw).jsonObject
        LyricsStreams(
            lrc = obj.stringOrNull("lyric") ?: obj.stringOrNull("lrc"),
            translation = obj.stringOrNull("tlyric") ?: obj.stringOrNull("tlrc"),
            roma = obj.stringOrNull("rlyric") ?: obj.stringOrNull("rlrc"),
        ).takeUnless { it.isEmpty }
    }.getOrNull()

    private fun JsonObject.stringOrNull(key: String): String? =
        runCatching { this[key]?.jsonPrimitive?.contentOrNull }.getOrNull()?.takeIf { it.isNotBlank() }

    private companion object {
        const val TAG = "LxLyrics"
        const val LYRIC_TIMEOUT_MS = 8_000L
    }
}
