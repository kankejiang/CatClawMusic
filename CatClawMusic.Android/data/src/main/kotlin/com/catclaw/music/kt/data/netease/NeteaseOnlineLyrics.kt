package com.catclaw.music.kt.data.netease

import com.catclaw.music.kt.core.diagnostic.AppLog
import com.catclaw.music.kt.core.model.Song
import com.catclaw.music.kt.data.lyrics.OnlineLyricsSource
import javax.inject.Inject
import javax.inject.Singleton

/**
 * 网易云在线歌词：移植插件的 `GetLyricsWithRomaAsync`（LRC + 翻译 + 罗马音三流）。
 *
 * 输出格式刻意做成「原文 LRC + 翻译 LRC 直接拼接」：`LrcParser` 会把同时间戳的两行
 * 认成原文/译文并合并（`mergeTranslationLines` 的 300ms 容差配对），
 * 于是这份文本既能立刻解析显示，也能原样写进 `Lyrics.content` 作为离线缓存。
 */
@Singleton
class NeteaseOnlineLyrics @Inject constructor(
    private val api: NeteaseApiClient,
    private val catalog: com.catclaw.music.kt.data.repository.netease.NeteaseCatalogRepository,
) : OnlineLyricsSource {

    /**
     * 三流入口：歌词页的「译/音」按钮要靠这里拿到**结构化的译文与罗马音**。
     * 只实现 [lyricsFor]（原文+译文拼接）时，解析结果里 line.translation/roma 都是空，
     * 歌词页就只剩一坨合并文本。
     */
    override suspend fun lyricStreamsFor(song: Song): OnlineLyricsSource.LyricsStreams? {
        val remoteId = song.remoteId ?: return null
        if (!remoteId.startsWith(NeteasePlaylistClient.REMOTE_PREFIX)) return null
        val songId = remoteId.removePrefix(NeteasePlaylistClient.REMOTE_PREFIX)
        val lyrics = fetchStreams(songId) ?: return null
        AppLog.d(
            "NeteaseLyrics",
            "streams song=${song.title} id=$songId lrc=${lyrics.lrc.length} " +
                "t=${lyrics.translation?.length ?: 0} r=${lyrics.roma?.length ?: 0}",
        )
        return OnlineLyricsSource.LyricsStreams(
            lrc = lyrics.lrc.takeIf { it.isNotBlank() },
            translation = lyrics.translation?.takeIf { it.isNotBlank() },
            roma = lyrics.roma?.takeIf { it.isNotBlank() },
        ).takeIf { !it.isEmpty }
    }

    /**
     * 结构化歌词优先走官方 `/api/song/lyric`：eapi 桌面通道的 lrc 对部分外语歌是
     * 「原文+罗马音+译文」合并文本（没有独立 tlyric/romalrc），拆不出「译/音」两路。
     */
    private suspend fun fetchStreams(songId: String): NeteaseLyrics? {
        // 官方接口偶尔限流/抽风返回空：稍等重试一次，再退回 eapi 合并通道
        repeat(2) { attempt ->
            runCatching { api.officialLyrics(songId) }
                .getOrNull()
                ?.takeIf { it.lrc.isNotBlank() }
                ?.let { return it }
            if (attempt == 0) kotlinx.coroutines.delay(250)
        }
        return runCatching { api.lyrics(songId) }.getOrNull()
    }

    override suspend fun searchStreams(title: String, artist: String): OnlineLyricsSource.LyricsStreams? {
        if (title.isBlank()) return null
        val keyword = listOf(title, artist).filter { it.isNotBlank() }.joinToString(" ").trim()
        val hits = runCatching { catalog.searchSongs(keyword, pageSize = 8) }.getOrDefault(emptyList())
        val best = rankByTitleArtist(hits, title, artist) ?: return null
        val streams = fetchStreams(best.id) ?: return null
        AppLog.d(
            "NeteaseLyrics",
            "search streams local='$title' hit=${best.title}/${best.artist} " +
                "t=${streams.translation?.length ?: 0} r=${streams.roma?.length ?: 0}",
        )
        return OnlineLyricsSource.LyricsStreams(
            lrc = streams.lrc.takeIf { it.isNotBlank() },
            translation = streams.translation?.takeIf { it.isNotBlank() },
            roma = streams.roma?.takeIf { it.isNotBlank() },
        ).takeIf { !it.isEmpty }
    }

    /** 标题命中优先、歌手命中加权；只有标题相关的结果才参与，避免同名串词 */
    private fun rankByTitleArtist(
        hits: List<com.catclaw.music.kt.data.netease.OnlineSong>,
        title: String,
        artist: String,
    ): com.catclaw.music.kt.data.netease.OnlineSong? {
        val t0 = normalize(title)
        val a0 = normalize(artist)
        if (t0.isBlank()) return null
        return hits
            .filter { normalize(it.title).let { t -> t.contains(t0) || t0.contains(t) } }
            .map { song ->
                val t = normalize(song.title)
                val a = normalize(song.artist)
                var score = if (t == t0) 4 else 2
                if (a0.isNotBlank() && a.contains(a0)) score += 3
                song to score
            }
            .sortedByDescending { it.second }
            .firstOrNull { it.second >= 2 }
            ?.first
    }

    private fun normalize(value: String): String =
        value.lowercase().replace(Regex("[\\s·・/\\-_,，。()（）\\[\\]【】]"), "")

    override suspend fun lyricsFor(song: Song): String? {
        val remoteId = song.remoteId ?: return null
        if (!remoteId.startsWith(NeteasePlaylistClient.REMOTE_PREFIX)) return null
        val songId = remoteId.removePrefix(NeteasePlaylistClient.REMOTE_PREFIX)
        val lyrics = runCatching { api.lyrics(songId) }.getOrNull()
        AppLog.d("NeteaseLyrics", "song=${song.title} id=$songId lrcLen=${lyrics?.lrc?.length ?: -1}")
        if (lyrics == null) return null

        return buildString {
            append(lyrics.lrc.trimEnd())
            // 翻译单独成段：同时间戳 → LrcParser 自动配对成 translation
            lyrics.translation?.takeIf { it.isNotBlank() }?.let {
                append('\n')
                append(it.trimEnd())
            }
        }.takeIf { it.isNotBlank() }
    }
}
