package com.catclaw.music.kt.data.lyrics

import android.content.Context
import android.provider.MediaStore
import com.catclaw.music.kt.core.diagnostic.AppLog
import com.catclaw.music.kt.core.lyrics.KrcParser
import com.catclaw.music.kt.core.lyrics.LrcParser
import com.catclaw.music.kt.core.lyrics.Lyrics
import com.catclaw.music.kt.core.lyrics.LyricsEncoding
import com.catclaw.music.kt.core.lyrics.LyricsFileLocator
import com.catclaw.music.kt.core.lyrics.RemoteLyrics
import com.catclaw.music.kt.core.model.Song
import com.catclaw.music.kt.core.net.RemoteHttp
import com.catclaw.music.kt.data.db.LibraryDao
import com.catclaw.music.kt.data.db.entity.LyricsEntity
import com.catclaw.music.kt.data.media.RiffId3
import com.catclaw.music.kt.data.media.TagPicture
import dagger.hilt.android.qualifiers.ApplicationContext
import java.io.File
import javax.inject.Inject
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull

/**
 * 歌词读取：先查 DB 缓存，再按来源档取词 ——
 * **自动**：内嵌标签 → 侧车文件（.lrc → .ttml → .xml → .krc → .qrc，再同名前缀模糊匹配）；
 * **仅内嵌**：只读音频标签；**仅外挂**：只读侧车。
 * （2026-11-04 用户要求把「自动」改成内嵌优先，原来与 C# 一样是侧车优先。）
 *
 * content:// 曲目先经 MediaStore 的 DATA 列还原真实路径，找不到就没有侧车可查——
 * 与 MAUI 侧「SAF 歌曲存 content:// URI，用时再解析 _data」的做法一致。
 * `sourceMode` 对应 C# 的「自动 / 仅内嵌 / 仅外挂」三档；在线歌词尚未接入（属 M5/M7）。
 */
class LyricsReader @Inject constructor(
    @ApplicationContext private val context: Context,
    private val dao: LibraryDao,
    private val remoteLyrics: RemoteLyrics,
    /** 在线音源歌词（网易云等）：本地文件与侧车都取不到时最后试一次 */
    private val onlineLyrics: OnlineLyricsSource,
) {

    suspend fun loadFor(song: Song, sourceMode: LyricsSourceMode = LyricsSourceMode.Auto): Lyrics? =
        withContext(Dispatchers.IO) {
            AppLog.d(TAG, "load '${song.title}' id=${song.id} remote=${song.isRemote} rid=${song.remoteId}")
            if (sourceMode != LyricsSourceMode.Embedded) {
                val cachedText = dao.lyricsContent(song.id)
                if (cachedText != null) {
                    val cachedStreams = decodeStreams(cachedText)
                    if (cachedStreams != null) {
                        parseStreams(song, cachedStreams, persist = false)?.let { parsed ->
                            // 老缓存可能只有原文；远程侧车/内嵌都一样按歌名+歌手补一轮译文/罗马音。
                            val noExtras = song.isRemote &&
                                parsed.lines.none { !it.translation.isNullOrBlank() || !it.roma.isNullOrBlank() }
                            return@withContext if (noExtras) enrichStreams(song, parsed) else parsed
                        }
                    }
                    // 旧版「原文+译文合并」缓存没有 translation/roma 字段（「译/音」按钮会消失），
                    // 一律忽略并重新解析；在线曲重取三流、本地曲重新读内嵌/侧车
                }

                // 在线曲没有本地文件可读：先问平台歌词源，拿到就顺手落库（下次离线可复用）
                if (isOnlineSong(song)) {
                    val streams = runCatching { onlineLyrics.lyricStreamsFor(song) }
                        .onFailure { AppLog.w(TAG, "online lyrics failed", it) }
                        .getOrNull()
                    AppLog.d(
                        TAG,
                        "online fetched lrc=${streams?.lrc?.length ?: -1} " +
                            "t=${streams?.translation?.length ?: -1} r=${streams?.roma?.length ?: -1}",
                    )
                    if (streams != null && !streams.isEmpty) {
                        parseStreams(song, streams)?.let { parsed -> return@withContext parsed }
                    }
                    // 三流解析失败时退回旧路径：只落原文 LRC
                    val fetched = streams?.lrc?.takeIf { it.isNotBlank() }
                    if (!fetched.isNullOrBlank()) {
                        saveText(song.id, fetched)
                        (LrcParser.parse(fetched) ?: LyricsEncoding.parseContent(fetched))
                            ?.let { return@withContext it }
                    }
                }

                val path = realPathOf(song) ?: return@withContext null
                if (RemoteLyrics.isRemoteUrl(path)) {
                    // 远程曲目：先读**侧车** .lrc（入库时配对好、地址在 LyricsPath 里），
                    // 侧车没有再回落到**音频标签里的内嵌歌词** —— 有些库没整理侧车，
                    // 但 FLAC 的 LYRICS / MP3 的 USLT 一直跟着文件走。
                    remoteLyrics.load(song.lyricsPath)?.let {
                        return@withContext enrichStreams(song, it)
                    }
                    AppLog.d(TAG, "remote sidecar miss, trying embedded tag of ${song.title}")
                    fetchRemoteEmbeddedLyrics(path)?.let { text ->
                        saveText(song.id, text)
                        val parsed = LrcParser.parse(text) ?: LyricsEncoding.parseContent(text)
                        return@withContext parsed?.let { enrichStreams(song, it) }
                    }
                    return@withContext null
                }
                // 明确保存过「外挂歌词」时，LyricsPath 指向用户选中的那份侧车；它可以高于旧内嵌。
                // 没有显式路径时仍保持原规则：自动模式内嵌优先，侧车兜底。
                if (sourceMode != LyricsSourceMode.Embedded) {
                    val explicit = song.lyricsPath?.takeIf {
                        it != path && !RemoteLyrics.isRemoteUrl(it) && File(it).isFile
                    }
                    if (explicit != null) {
                        parseFile(explicit)?.let { return@withContext enrichStreams(song, it) }
                    }
                }
                // 自动模式：**内嵌标签优先于外挂侧车**（2026-11-04 用户要求，原来与 C# 一样是侧车优先）。
                // 理由：内嵌的是跟着文件走的、与整理出的 .lrc 可能不同步；侧车作为兜底。
                // 「仅外挂」档跳过这一段直接看侧车。
                if (sourceMode != LyricsSourceMode.External) {
                    parseEmbedded(path)?.let { return@withContext enrichStreams(song, it) }
                }
                readSidecar(path)?.also { found ->
                    // 命中后回写 LrcPath，下次免去目录枚举
                    runCatching { dao.setLyricsPath(song.id, found) }
                }?.let { parseFile(it) }?.let { return@withContext enrichStreams(song, it) }
                // 本地没有歌词（下载的 mp3 常见）：联网按歌名 + 歌手取一份；没网/没匹配到就是 null
                onlineLyricsForLocal(song)
            } else {
                // 「仅内嵌」也要先还原真实路径：本地曲库里 content://（SAF 导入）很常见，
                // 直接拿 URI 进不了标签解析，表现就是「内嵌歌词永远读不到」。
                val path = realPathOf(song)
                if (path == null || path.startsWith("http")) null else parseEmbedded(path)
            }
        }

    /**
     * 侧车没有才看内嵌标签 —— 与 C# Auto 模式的次序一致（`song.LyricsPath` 侧车优先，
     * 之后才 `TagReader.ReadEmbeddedLyrics`）。内嵌文本走同一套解析分派：
     * TTML / AMLL / 带时间戳的 LRC / 纯文本兜底。
     */
    private fun parseEmbedded(audioPath: String): Lyrics? {
        if (audioPath.startsWith("content://") || audioPath.startsWith("http")) return null
        val file = File(audioPath)
        val text = runCatching { AudioTagLyrics.read(audioPath) }.getOrNull() ?: return null
        return LyricsEncoding.parseContent(text)?.also {
            AppLog.i(TAG, "embedded lyrics ${file.name} lines=${it.lines.size}")
        }
    }

    /** 把在线歌词等文本落到 DB，供离线复用 */
    suspend fun saveText(songId: Int, content: String, lrcPath: String? = null) = withContext(Dispatchers.IO) {
        dao.upsertLyrics(LyricsEntity(songId = songId, lrcPath = lrcPath, content = content))
    }

    /**
     * 远程曲手动匹配歌词：写进带三流标记的缓存，加载时优先于侧车/内嵌。
     *
     * 远程文件不能像本地那样改内嵌标签；普通 [saveText] 的旧缓存又会被忽略，
     * 所以这里用 V3 标记把用户选中的歌词提升为显式覆盖。
     */
    suspend fun saveSelected(songId: Int, content: String) = withContext(Dispatchers.IO) {
        dao.upsertLyrics(
            LyricsEntity(
                songId = songId,
                content = encodeStreams(content, null, null),
            ),
        )
    }

    /** 侧车歌词更新后清掉旧的 V3/在线缓存，下次直接读新的 `LyricsPath` */
    suspend fun clearCache(songId: Int) = withContext(Dispatchers.IO) {
        dao.deleteLyrics(songId)
    }

    /**
     * 远程音频的**内嵌歌词**：取头部窗口，按容器解 USLT / LYRICS 标签。
     *
     * 为什么需要它：`LyricsPath` 只有入库时配对到的侧车 `.lrc`。没整理侧车的那批歌，
     * 库里这一列是空的，而歌词其实就在标签里（实测 FLAC 带 `LYRICS`、MP3 带 `USLT`）。
     * 此前远程分支只读侧车，于是「本地有词、同一首在远程没词」。
     *
     * 不复用 `RemoteLyrics`：那个只把 URL 当文本取回来，不碰二进制标签。
     */
    private suspend fun fetchRemoteEmbeddedLyrics(url: String): String? {
        val head = RemoteHttp.client
            .newCall(RemoteHttp.request(url, TagPicture.HEAD_WINDOW))
            .execute().use { response ->
                if (!response.isSuccessful) null else response.body?.bytes()
            } ?: return null
        var text = AudioTagLyrics.readWindow(head)
        if (text == null && RiffId3.containerOf(head) != null) {
            // WAV/AIFF 的 ID3 chunk 常在 data 之后，头部窗口覆盖不到：按块长跳读 Range 取正文。
            text = RiffId3.fetchRemotePayload(url, head)?.let { Id3v2Tag.lyrics(it) }
        }
        return text
            ?.takeIf { it.isNotBlank() }
            ?.also { AppLog.i(TAG, "remote embedded lyrics ${it.lineSequence().count()} lines") }
    }

    private fun realPathOf(song: Song): String? {
        val path = song.filePath
        if (!path.startsWith("content://")) return path
        return runCatching {
            context.contentResolver.query(
                android.net.Uri.parse(path),
                arrayOf(MediaStore.Audio.Media.DATA),
                null, null, null,
            )?.use { c ->
                if (c.moveToFirst()) c.getString(0)?.takeIf { it.isNotBlank() } else null
            }
        }.getOrNull()
    }

    private fun readSidecar(audioPath: String): String? {
        for (candidate in LyricsFileLocator.candidates(audioPath)) {
            val file = File(candidate)
            if (!file.isFile) continue
            if (file.length() > LyricsEncoding.MAX_LYRICS_FILE_BYTES) continue
            return candidate
        }
        val dir = File(LyricsFileLocator.directoryOf(audioPath) ?: return null)
        val names = dir.listFiles()?.map { it.name } ?: return null
        val picked = LyricsFileLocator.fuzzyPick(names, LyricsFileLocator.baseName(audioPath)) ?: return null
        return File(dir, picked).absolutePath
    }

    private fun parseFile(path: String): Lyrics? {
        val file = File(path)
        if (!file.isFile) return null
        return runCatching {
            if (LyricsFileLocator.isBinaryLyrics(file)) {
                KrcParser.parse(file.readBytes()) ?: KrcParser.parseQrc(file.readBytes())
            } else {
                LyricsEncoding.parseContent(LyricsEncoding.decode(file.readBytes()))
            }
        }.onFailure { AppLog.w(TAG, "歌词解析失败 $path", it) }.getOrNull()
    }

    /**
     * 补充「译文 / 罗马音」：本地与远程（WebDAV / SMB）的 LRC 通常只有原文甚至只有译文，
     * 罗马音几乎拿不到。联网按歌名 + 歌手搜网易云词库，拿到 tlyric / romalrc 后按时间戳
     * 并回已有行；无网或没匹配到时原样返回（歌词页的「译/音」按钮自然不出现）。
     */
    private suspend fun enrichStreams(song: Song, lyrics: Lyrics): Lyrics {
        val streams = runCatching {
            withTimeoutOrNull(LOCAL_STREAM_TIMEOUT_MS) { onlineLyrics.searchStreams(song.title, song.artist) }
        }.onFailure { AppLog.w(TAG, "local streams failed", it) }.getOrNull()
        if (streams == null || streams.isEmpty) return lyrics
        val translation = streams.translation?.let { LrcParser.parse(it)?.lines }.orEmpty()
        val roma = streams.roma?.let { LrcParser.parse(it)?.lines }.orEmpty()
        if (translation.isEmpty() && roma.isEmpty()) return lyrics
        com.catclaw.music.kt.core.lyrics.LyricStreamMerger.merge(lyrics.lines, translation, isTranslation = true)
        com.catclaw.music.kt.core.lyrics.LyricStreamMerger.merge(lyrics.lines, roma, isTranslation = false)
        AppLog.d(TAG, "streams merged '${song.title}' t=${translation.size} r=${roma.size}")
        return lyrics
    }

    /** 本地曲完全没歌词时，直接拿联网三流解析一份（不落缓存：无网时不显示） */
    private suspend fun onlineLyricsForLocal(song: Song): Lyrics? {
        val streams = runCatching {
            withTimeoutOrNull(LOCAL_STREAM_TIMEOUT_MS) { onlineLyrics.searchStreams(song.title, song.artist) }
        }.getOrNull()
        if (streams == null || streams.isEmpty) return null
        return parseStreams(song, streams, persist = false)
    }

    /**
     * 三流歌词：解析主 LRC，再把译文/罗马音按时间戳并回主行；
     * 缓存只落「原文 + 同时间戳译文行」（离线仍有译文，罗马音仅本次会话可见）。
     */
    private suspend fun parseStreams(
        song: Song,
        streams: OnlineLyricsSource.LyricsStreams,
        persist: Boolean = true,
    ): Lyrics? {
        val mainText = streams.lrc?.takeIf { it.isNotBlank() }
            ?: streams.translation?.takeIf { it.isNotBlank() }
            ?: return null
        val lyrics = (LrcParser.parse(mainText) ?: LyricsEncoding.parseContent(mainText)) ?: return null
        streams.translation?.takeIf { it.isNotBlank() }?.let { tlrc ->
            LrcParser.parse(tlrc)?.lines?.let { lyrics.translationLines = it }
        }
        streams.roma?.takeIf { it.isNotBlank() }?.let { rlrc ->
            LrcParser.parse(rlrc)?.lines?.let { lyrics.romaLines = it }
        }
        LrcParser.mergeExtendedStreams(lyrics)
        if (persist) {
            runCatching { saveText(song.id, encodeStreams(mainText, streams.translation, streams.roma)) }
        }
        return lyrics
    }

    /**
     * 在线曲判定：网易云映射出来的 Song 有的既不置 isRemote、也没有 remoteId，
     * 只有 filePath 是 http(s) 外链 —— 只看 isRemote/remoteId 会把它们当成纯本地曲，
     * 旧版「原文+译文合并」缓存于是被直接解析（没有 translation/roma 字段，「译/音」按钮不出现）。
     */
    private fun isOnlineSong(song: Song): Boolean =
        song.isRemote || !song.remoteId.isNullOrBlank() ||
            song.filePath.startsWith("http", ignoreCase = true)

    /** 三流缓存编码：`标记\n原文\0译文\0罗马音`（旧版无标记的缓存会被在线曲忽略并重新拉取） */
    private fun encodeStreams(lrc: String, translation: String?, roma: String?): String =
        STREAM_CACHE_MARKER + "\n" + lrc + "\u0000" + translation.orEmpty() + "\u0000" + roma.orEmpty()

    private fun decodeStreams(content: String): OnlineLyricsSource.LyricsStreams? {
        if (!content.startsWith(STREAM_CACHE_MARKER)) return null
        val body = content.substringAfter('\n')
        val parts = body.split('\u0000')
        if (parts.size < 3) return null
        return OnlineLyricsSource.LyricsStreams(
            lrc = parts[0].takeIf { it.isNotBlank() },
            translation = parts[1].takeIf { it.isNotBlank() },
            roma = parts[2].takeIf { it.isNotBlank() },
        )
    }

    private companion object {
        const val TAG = "CatClawLyrics"
        const val STREAM_CACHE_MARKER = "#CATCLAW_LYRICS_V3"
        const val LOCAL_STREAM_TIMEOUT_MS = 6_000L
        const val STREAM_MATCH_TOLERANCE_MS = 300L
    }
}
