package com.catclaw.music.kt.lyrico.write

import android.content.Context
import android.net.Uri
import android.provider.MediaStore
import com.catclaw.music.kt.core.diagnostic.AppLog
import com.catclaw.music.kt.core.model.ProtocolType
import com.catclaw.music.kt.core.model.SongSource
import com.catclaw.music.kt.core.net.RemoteHttp
import com.catclaw.music.kt.data.db.LibraryDao
import com.catclaw.music.kt.data.db.entity.SongEntity
import com.catclaw.music.kt.data.lyrics.LyricsReader
import com.catclaw.music.kt.data.lyrics.LyricsRefreshBus
import com.catclaw.music.kt.data.media.CoverVersion
import com.catclaw.music.kt.lyrico.lyrics.LyricoLyricsFormat
import com.catclaw.music.kt.lyrico.search.CoverWriter
import com.lonx.audiotag.model.AudioPicture
import com.lonx.audiotag.model.AudioTagData
import com.lonx.audiotag.rw.AudioTagReader
import com.lonx.audiotag.rw.AudioTagWriter
import dagger.hilt.android.qualifiers.ApplicationContext
import java.io.File
import java.io.IOException
import javax.inject.Inject
import javax.inject.Singleton
import kotlin.coroutines.cancellation.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.MediaType.Companion.toMediaTypeOrNull
import okhttp3.RequestBody.Companion.toRequestBody

/**
 * 详情页统一的「保存」：把暂存的元数据、歌词、封面一次性写回源文件/侧车。
 *
 * 保存前由 UI 让用户选歌词与封面的落点（[SavePlacement]）：
 * - **内嵌**：写进音频标签（WAV/AIFF 走额外 ID3v2 chunk）；WebDAV 下载一次、上传一次。
 * - **外挂**：只写同目录同名 `.lrc`/`.ttml` 与图片；不改音频文件，歌词/封面之外没改元数据时
 *   完全不下载/上传音频，WAV 几十 MB 的传输也省掉。
 * - **同时**：音频内嵌一份，外挂文件再写一份。
 *
 * 标题/歌手/专辑等元数据没有通用 Sidecar 标准，始终写入音频内嵌标签。
 * 阶段：歌词/封面匹配只暂存在详情页，点「保存」后才进入这里。
 */
@Singleton
class SongSaver @Inject constructor(
    @ApplicationContext private val context: Context,
    private val dao: LibraryDao,
    private val tagSync: TagSyncService,
    private val lyricsReader: LyricsReader,
    private val lyricsRefreshBus: LyricsRefreshBus,
    private val coverWriter: CoverWriter,
    private val remoteRewriter: RemoteAudioRewriter,
    private val coverVersion: CoverVersion,
    private val metadataRefreshBus: SongMetadataRefreshBus,
) {

    private data class LocalApplyResult(
        val ok: Boolean,
        val error: String?,
        val mergedTags: EditableTags?,
        val coverEmbedded: Boolean,
        val lyricsEmbedded: Boolean,
    )

    /** 落盘成功的外挂文件：值是用来写回数据库的路径/URL。 */
    private data class Sidecars(
        val lyricsValue: String? = null,
        val coverValue: String? = null,
        val remoteCoverPath: String? = null,
    )

    private data class SidecarTarget(val url: String, val remotePath: String)

    suspend fun save(
        songId: Int,
        filePath: String,
        edits: StagedSongEdits,
        placement: SavePlacement = SavePlacement.EMBEDDED,
        onProgress: (Float) -> Unit = {},
    ): SongSaveOutcome = withContext(Dispatchers.IO) {
        if (songId <= 0) return@withContext SongSaveOutcome.Failed("歌曲没有曲库记录")
        if (filePath.isBlank()) return@withContext SongSaveOutcome.Failed("歌曲没有文件路径")
        if (edits.isEmpty) return@withContext SongSaveOutcome.Failed("没有需要保存的修改")
        val row = runCatching { dao.songById(songId) }.getOrNull()
            ?: return@withContext SongSaveOutcome.Failed("找不到歌曲记录，无法保存")

        val remote = isRemoteAudioPath(filePath)
        if (remote) {
            if (row.protocol == ProtocolType.WebDAV.ordinal &&
                row.source == SongSource.WebDAV.ordinal
            ) {
                return@withContext saveWebDav(row, filePath, edits, placement, onProgress)
            }
            return@withContext saveOtherRemote(row, filePath, edits, placement, onProgress)
        }
        return@withContext saveLocal(row, filePath, edits, placement, onProgress)
    }

    /* ── 本地曲 ───────────────────────────────────────────────────────── */

    private suspend fun saveLocal(
        row: SongEntity,
        filePath: String,
        edits: StagedSongEdits,
        placement: SavePlacement,
        onProgress: (Float) -> Unit,
    ): SongSaveOutcome {
        val songId = row.id
        val embedded = embeddedPart(edits, placement)
        onProgress(0.02f)

        var sidecars: Sidecars? = null
        if (placement != SavePlacement.EMBEDDED && (edits.lyrics != null || edits.cover != null)) {
            val audioFile = resolveLocalAudioFile(filePath)
                ?: return SongSaveOutcome.Failed("当前本地文件没有可写的外挂目录（无法解析真实路径）")
            sidecars = try {
                writeLocalSidecars(audioFile, edits, onProgress)
            } catch (e: Exception) {
                return SongSaveOutcome.Failed(e.message ?: "写入外挂文件失败")
            }
        }

        var result: LocalApplyResult? = null
        if (!embedded.isEmpty) {
            onProgress(0.18f)
            val local = applyLocal(filePath, embedded)
            if (!local.ok) {
                return SongSaveOutcome.Failed(local.error ?: "写入音频标签失败")
            }
            result = local
            onProgress(0.9f)
        }

        return try {
            val notes = finalizeSave(songId, edits, placement, result, sidecars)
            onProgress(1f)
            val base = successBase(remote = false, edits = edits, placement = placement)
            SongSaveOutcome.Success((listOf(base) + notes).joinToString("；"))
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            SongSaveOutcome.Failed("文件已写入，但更新应用数据失败：${e.message ?: e.javaClass.simpleName}")
        }
    }

    /** `content://` 曲目要写外挂时先还原真实文件路径；解析不到就明确失败，不写错目录。 */
    private fun resolveLocalAudioFile(filePath: String): File? {
        if (!filePath.startsWith("content://")) {
            val file = File(filePath)
            return file.takeIf { it.parentFile?.isDirectory == true }
        }
        return runCatching {
            val uri = Uri.parse(filePath)
            context.contentResolver.query(
                uri,
                arrayOf(MediaStore.Audio.Media.DATA),
                null,
                null,
                null,
            )?.use { cursor ->
                if (!cursor.moveToFirst()) return@use null
                val raw = cursor.getString(0)?.takeIf { it.isNotBlank() } ?: return@use null
                File(raw).takeIf { it.parentFile?.isDirectory == true }
            }
        }.getOrNull()
    }

    private fun writeLocalSidecars(
        audioFile: File,
        edits: StagedSongEdits,
        onProgress: (Float) -> Unit,
    ): Sidecars {
        val dir = audioFile.parentFile ?: throw IOException("找不到音频所在目录")
        val base = audioFile.name.substringBeforeLast('.', audioFile.name).ifBlank { audioFile.name }
        val total = (if (edits.lyrics != null) 1 else 0) + (if (edits.cover != null) 1 else 0)
        var done = 0
        var lyricsValue: String? = null
        var coverValue: String? = null

        edits.lyrics?.let { lyrics ->
            val ext = lyricsExtension(lyrics.format)
            val bytes = lyrics.text.toByteArray(Charsets.UTF_8)
            val target = File(dir, "$base.$ext")
            writeSidecarFile(target, bytes)
            // 歌词同基名只留当前格式这一份：旧的 .ttml/.lrc 若留着，扫描器按 .lrc 优先
            // 会把用户刚选的新格式顶掉；封面同理（PNG/JPG 多个同名侧车会让入库挑到旧图）。
            val alternateLyrics = if (ext == "lrc") "ttml" else "lrc"
            runCatching { File(dir, "$base.$alternateLyrics").takeIf { it.isFile }?.delete() }
            lyricsValue = target.absolutePath
            done++
            onProgress(0.04f + 0.10f * done / total.coerceAtLeast(1))
        }
        edits.cover?.let { cover ->
            val target = File(dir, "$base.${coverExtension(cover.mime)}")
            writeSidecarFile(target, cover.bytes)
            deleteLocalAlternateCovers(dir, base, coverExtension(cover.mime))
            coverValue = target.absolutePath
            done++
            onProgress(0.04f + 0.10f * done / total.coerceAtLeast(1))
        }
        return Sidecars(lyricsValue = lyricsValue, coverValue = coverValue)
    }

    /** 同一个目录写临时文件再改名；失败不留下半截外挂文件。 */
    private fun writeSidecarFile(target: File, bytes: ByteArray) {
        val dir = target.parentFile ?: throw IOException("外挂文件没有目录")
        val tmp = File(dir, ".${target.name}.${System.nanoTime()}.tmp")
        try {
            tmp.writeBytes(bytes)
            if (!tmp.renameTo(target)) {
                target.writeBytes(bytes)
                tmp.delete()
            }
        } catch (e: Exception) {
            runCatching { tmp.delete() }
            throw IOException("写入外挂文件 ${target.name} 失败：${e.message ?: e.javaClass.simpleName}")
        }
    }

    /* ── WebDAV 网络曲 ────────────────────────────────────────────────── */

    /**
     * WebDAV：外挂文件只 PUT 小文件；内嵌（或要改元数据）才下载音频、改标签、回传一次。
     */
    private suspend fun saveWebDav(
        row: SongEntity,
        filePath: String,
        edits: StagedSongEdits,
        placement: SavePlacement,
        onProgress: (Float) -> Unit,
    ): SongSaveOutcome {
        val songId = row.id
        val embedded = embeddedPart(edits, placement)
        onProgress(0.02f)

        var sidecars: Sidecars? = null
        if (placement != SavePlacement.EMBEDDED && (edits.lyrics != null || edits.cover != null)) {
            sidecars = try {
                writeRemoteSidecars(filePath, edits, onProgress)
            } catch (e: Exception) {
                return SongSaveOutcome.Failed(e.message ?: "写入外挂文件失败")
            }
        }

        var result: LocalApplyResult? = null
        if (!embedded.isEmpty) {
            val from = if (sidecars != null) 0.18f else 0.03f
            val to = 0.96f
            var remoteResult: LocalApplyResult? = null
            val outcome = remoteRewriter.rewrite(
                filePath,
                songId,
                "save",
                onProgress = { p -> onProgress(from + p * (to - from)) },
            ) { temp ->
                val local = applyLocal(temp.absolutePath, embedded)
                if (!local.ok) throw IOException(local.error ?: "写入音频标签失败")
                remoteResult = local
            }
            result = when (outcome) {
                RewriteOutcome.Success -> remoteResult
                    ?: return SongSaveOutcome.Failed("写回 NAS 后没有取得保存结果")
                is RewriteOutcome.Unsupported -> return SongSaveOutcome.Failed(outcome.reason)
                is RewriteOutcome.Failed -> return SongSaveOutcome.Failed(outcome.message)
            }
            onProgress(0.97f)
        }

        return try {
            val notes = finalizeSave(songId, edits, placement, result, sidecars)
            onProgress(1f)
            val base = successBase(remote = true, edits = edits, placement = placement)
            SongSaveOutcome.Success((listOf(base) + notes).joinToString("；"))
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            SongSaveOutcome.Failed("文件已写入，但更新应用数据失败：${e.message ?: e.javaClass.simpleName}")
        }
    }

    private fun writeRemoteSidecars(
        filePath: String,
        edits: StagedSongEdits,
        onProgress: (Float) -> Unit,
    ): Sidecars {
        val total = (if (edits.lyrics != null) 1 else 0) + (if (edits.cover != null) 1 else 0)
        var done = 0
        var lyricsValue: String? = null
        var coverValue: String? = null
        var coverRemotePath: String? = null

        edits.lyrics?.let { lyrics ->
            val ext = lyricsExtension(lyrics.format)
            val target = sidecarTarget(filePath, ext)
                ?: throw IOException("无法构造外挂歌词路径")
            val mime = if (ext == "ttml") "application/ttml+xml; charset=utf-8" else "text/plain; charset=utf-8"
            uploadSidecar(target.url, lyrics.text.toByteArray(Charsets.UTF_8), mime)?.let {
                throw IOException("写入外挂歌词失败：$it")
            }
            val alternateLyrics = if (ext == "lrc") "ttml" else "lrc"
            sidecarTarget(filePath, alternateLyrics)?.let { deleteRemoteQuietly(it.url) }
            lyricsValue = target.url
            done++
            onProgress(0.04f + 0.12f * done / total.coerceAtLeast(1))
        }
        edits.cover?.let { cover ->
            val ext = coverExtension(cover.mime)
            val target = sidecarTarget(filePath, ext)
                ?: throw IOException("无法构造外挂封面路径")
            uploadSidecar(target.url, cover.bytes, cover.mime)?.let {
                throw IOException("写入外挂封面失败：$it")
            }
            for (other in COVER_EXTENSIONS) {
                if (other == ext) continue
                sidecarTarget(filePath, other)?.let { deleteRemoteQuietly(it.url) }
            }
            coverValue = target.url
            coverRemotePath = target.remotePath
            done++
            onProgress(0.04f + 0.12f * done / total.coerceAtLeast(1))
        }
        return Sidecars(
            lyricsValue = lyricsValue,
            coverValue = coverValue,
            remoteCoverPath = coverRemotePath,
        )
    }

    /** 音频 URL 同目录、同 basename，只换扩展名；保留 URL 里的认证信息。 */
    private fun sidecarTarget(audioUrl: String, extension: String): SidecarTarget? {
        val url = audioUrl.toHttpUrlOrNull() ?: return null
        val encodedPath = url.encodedPath
        val fileName = encodedPath.substringAfterLast('/')
        if (fileName.isBlank()) return null
        val dir = encodedPath.substringBeforeLast('/', "")
        val base = fileName.substringBeforeLast('.', fileName)
        val basePath = if (dir.isEmpty()) "/" else "$dir/"
        val newPath = basePath + base + "." + extension
        val built = url.newBuilder()
            .encodedPath(newPath)
            .query(null)
            .fragment(null)
            .build()
        return SidecarTarget(
            url = built.toString(),
            // 与 WebDavImporter 的 RemoteId/RemoteCoverPath 保持同一种形态（URL 编码后的路径）；
            // 以前写解码后的中文路径，会把启动时的旧封面错配自愈误触发，重启后把刚保存的封面清掉。
            remotePath = newPath,
        )
    }

    /** PUT 一个小侧车文件；成功返回 null，失败返回给用户看的错误。 */
    private fun uploadSidecar(url: String, bytes: ByteArray, mime: String): String? {
        return try {
            val request = RemoteHttp.request(url).newBuilder()
                .put(bytes.toRequestBody(mime.toMediaTypeOrNull()))
                .build()
            RemoteHttp.client.newCall(request).execute().use { response ->
                if (response.isSuccessful) null else "HTTP ${response.code}"
            }
        } catch (e: Exception) {
            e.message ?: e.javaClass.simpleName
        }
    }

    /** 清理同基名的其他封面扩展名（本地）。只动图片侧车，不碰音频。 */
    private fun deleteLocalAlternateCovers(dir: File, base: String, keepExt: String) {
        for (ext in COVER_EXTENSIONS) {
            if (ext == keepExt) continue
            runCatching { File(dir, "$base.$ext").takeIf { it.isFile }?.delete() }
        }
    }

    /** 清理同基名的其他封面/歌词侧车（WebDAV）；删除失败不阻断本次保存。 */
    private fun deleteRemoteQuietly(url: String) {
        runCatching {
            val request = RemoteHttp.request(url).newBuilder().delete().build()
            RemoteHttp.client.newCall(request).execute().use { response ->
                if (!response.isSuccessful && response.code != 404) {
                    AppLog.w("SongSaver", "清理旧侧车失败 HTTP ${response.code}: $url")
                }
            }
        }
    }

    /* ── 其他网络协议（SMB / Navidrome） ──────────────────────────────── */

    private suspend fun saveOtherRemote(
        row: SongEntity,
        filePath: String,
        edits: StagedSongEdits,
        placement: SavePlacement,
        onProgress: (Float) -> Unit,
    ): SongSaveOutcome {
        val embedded = embeddedPart(edits, placement)
        if (placement != SavePlacement.EMBEDDED && (edits.lyrics != null || edits.cover != null)) {
            return SongSaveOutcome.Failed("当前网络存储不支持写回外挂文件")
        }
        if (embedded.isEmpty) return SongSaveOutcome.Failed("没有可以写回的音频标签")
        onProgress(0.02f)
        var remoteResult: LocalApplyResult? = null
        val outcome = remoteRewriter.rewrite(
            filePath,
            row.id,
            "save",
            onProgress = { p -> onProgress(0.05f + p * 0.9f) },
        ) { temp ->
            val local = applyLocal(temp.absolutePath, embedded)
            if (!local.ok) throw IOException(local.error ?: "写入音频标签失败")
            remoteResult = local
        }
        val result = when (outcome) {
            RewriteOutcome.Success -> remoteResult
                ?: return SongSaveOutcome.Failed("写回 NAS 后没有取得保存结果")
            is RewriteOutcome.Unsupported -> return SongSaveOutcome.Failed(outcome.reason)
            is RewriteOutcome.Failed -> return SongSaveOutcome.Failed(outcome.message)
        }
        return try {
            val notes = finalizeSave(row.id, edits, placement, result, null)
            onProgress(1f)
            SongSaveOutcome.Success(
                (listOf(successBase(true, edits, placement)) + notes).joinToString("；"),
            )
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            SongSaveOutcome.Failed("文件已写入，但更新应用数据失败：${e.message ?: e.javaClass.simpleName}")
        }
    }

    /* ── 写后同步应用曲库/缓存 ────────────────────────────────────────── */

    /**
     * 源文件/侧车都已经写成功后才进这里。
     *
     * 关键约定：选了「仅内嵌」时必须把旧的 LyricsPath / CoverArtPath 清成 null，
     * 播放器才会改读音频里的新内容；选了外挂/同时则指向新外挂。清掉 V3 覆盖缓存与
     * 应用内封面缓存，避免旧图/旧词盖住刚写进去的内容。
     */
    private suspend fun finalizeSave(
        songId: Int,
        edits: StagedSongEdits,
        placement: SavePlacement,
        embedded: LocalApplyResult?,
        sidecars: Sidecars?,
    ): List<String> {
        val notes = ArrayList<String>()
        if (edits.metadata != null) {
            val final = embedded?.mergedTags ?: throw IOException("没有取得最终标签")
            tagSync.sync(
                songId = songId,
                edited = final,
                currentGenre = final.genre,
                currentYear = final.date.trim().take(4).toIntOrNull() ?: 0,
                currentTrack = final.trackNumber.trim().toIntOrNull() ?: 0,
            )
        }

        var pathsChanged = false
        edits.lyrics?.let { lyrics ->
            val sideValue = sidecars?.lyricsValue
            if (sideValue != null) {
                dao.setLyricsPath(songId, sideValue)
                lyricsReader.clearCache(songId)
                if (placement == SavePlacement.BOTH && embedded?.lyricsEmbedded == false) {
                    notes += "音频内嵌歌词未写入，已保存外挂歌词"
                }
            } else {
                if (placement == SavePlacement.EXTERNAL) throw IOException("外挂歌词没有取得保存结果")
                dao.setLyricsPath(songId, null)
                lyricsReader.clearCache(songId)
                if (embedded?.lyricsEmbedded == false) {
                    // 兼容极少数写不进歌词帧的容器：不阻断保存，用高优先级缓存兜底提醒用户。
                    lyricsReader.saveSelected(songId, lyrics.text)
                    notes += "当前音频格式无法可靠写入歌词标签，歌词已保存到应用内缓存"
                }
            }
            lyricsRefreshBus.notifyChanged(songId)
            pathsChanged = true
        }

        edits.cover?.let { cover ->
            val sideValue = sidecars?.coverValue
            if (sideValue != null) {
                dao.setRemoteCoverPaths(songId, sideValue, sidecars.remoteCoverPath)
                coverWriter.deleteCachedCovers(songId)
                if (placement == SavePlacement.BOTH && embedded?.coverEmbedded == false) {
                    notes += "音频内嵌封面未写入，已保存外挂封面"
                }
            } else {
                if (placement == SavePlacement.EXTERNAL) throw IOException("外挂封面没有取得保存结果")
                dao.setRemoteCoverPaths(songId, null, null)
                coverWriter.deleteCachedCovers(songId)
                if (embedded?.coverEmbedded == false) {
                    val persisted = coverWriter.persistAppCover(songId, cover.bytes, cover.mime)
                    if (!persisted) throw IOException("封面内嵌失败，且应用内封面保存失败")
                    notes += "当前音频格式不支持内嵌封面，封面已保存为应用内封面"
                }
            }
            coverVersion.bump()
            pathsChanged = true
        }

        if (pathsChanged) metadataRefreshBus.notifyChanged(songId)
        return notes
    }

    private fun embeddedPart(edits: StagedSongEdits, placement: SavePlacement): StagedSongEdits {
        val includesLyricsAndCover = placement != SavePlacement.EXTERNAL
        return StagedSongEdits(
            metadata = edits.metadata,
            lyrics = if (includesLyricsAndCover) edits.lyrics else null,
            cover = if (includesLyricsAndCover) edits.cover else null,
        )
    }

    private fun successBase(remote: Boolean, edits: StagedSongEdits, placement: SavePlacement): String {
        val embeddedLyrics = placement != SavePlacement.EXTERNAL && edits.lyrics != null
        val embeddedCover = placement != SavePlacement.EXTERNAL && edits.cover != null
        val externalLyrics = placement != SavePlacement.EMBEDDED && edits.lyrics != null
        val externalCover = placement != SavePlacement.EMBEDDED && edits.cover != null
        val parts = buildList {
            if (edits.metadata != null) add("音频标签")
            if (embeddedLyrics) add("内嵌歌词")
            if (embeddedCover) add("内嵌封面")
            if (externalLyrics) add("外挂歌词")
            if (externalCover) add("外挂封面")
        }
        val embeddedAny = edits.metadata != null || embeddedLyrics || embeddedCover
        val prefix = when {
            remote -> "已写回 NAS："
            embeddedAny -> "已写入音频文件："
            else -> "已保存外挂文件："
        }
        val untouched = if (!embeddedAny) "（未改动音频文件）" else ""
        return prefix + parts.joinToString("、") + untouched
    }

    /* ── 内嵌写入（WAV/AIFF 走标准 ID3v2 chunk） ────────────────────────── */

    /**
     * 在一个 SafeTagWriter 原子副本里完成标签、歌词、封面写入并回读校验。
     * 本地文件与网络临时文件共用同一条路径。
     */
    private suspend fun applyLocal(path: String, edits: StagedSongEdits): LocalApplyResult {
        var mergedHolder: EditableTags? = null
        var coverEmbeddedHolder = true
        var lyricsEmbeddedHolder = true
        var errorHolder: String? = null
        val riffContainer = isRiffContainer(path)
        val wrote = SafeTagWriter.writeSafely(context, path) { pfd ->
            try {
                val before = AudioTagReader.read(pfd, readPictures = false)
                val actual = before.toEditableTags()
                val finalTags = edits.metadata?.let { mergeTags(it.original, it.edited, actual) } ?: actual
                mergedHolder = finalTags

                val updates = linkedMapOf<String, String>()
                if (edits.metadata != null) {
                    val oldMap = actual.toFieldMap()
                    val newMap = finalTags.toFieldMap()
                    for ((key, value) in newMap) {
                        if (oldMap[key] != value) updates[key] = value
                    }
                }
                edits.lyrics?.let { updates["LYRICS"] = it.text }

                if (updates.isNotEmpty()) {
                    val ok = runCatching {
                        AudioTagWriter.writeTags(pfd, updates, preserveOldTags = true)
                    }.getOrDefault(false)
                    if (!ok) {
                        errorHolder = "写入音频标签失败"
                        return@writeSafely false
                    }
                }

                if (edits.cover != null) {
                    // WAV/AIFF 也写：TagLib 的 RIFF::WAV/AIFF 文件用额外 ID3v2 chunk 承载 APIC。
                    // 读回再校验，没真正写进去时会回 false 并在 finalizeSave 里降级提示。
                    val picture = AudioPicture(
                        data = edits.cover.bytes,
                        mimeType = edits.cover.mime,
                        description = "CatClaw cover",
                        pictureType = "Front Cover",
                    )
                    coverEmbeddedHolder = runCatching {
                        AudioTagWriter.writePictures(pfd, listOf(picture))
                    }.getOrDefault(false)
                }

                if (updates.isNotEmpty() || edits.cover != null) {
                    val after = runCatching {
                        AudioTagReader.read(pfd, readPictures = edits.cover != null && coverEmbeddedHolder)
                    }.getOrNull() ?: run {
                        errorHolder = "写入后读取失败"
                        return@writeSafely false
                    }
                    val afterMap = after.toEditableTags().toFieldMap()
                    AppLog.d(
                        "SongSaver",
                        "path=$path updates=${updates.keys} " +
                            "lyricsExpected=${edits.lyrics?.text?.length ?: -1} " +
                            "lyricsBefore=${before.lyrics?.length ?: -1} " +
                            "lyricsAfter=${after.lyrics?.length ?: -1} coverEmbedded=$coverEmbeddedHolder",
                    )
                    val mismatched = updates.keys.filter { key ->
                        if (key == "LYRICS") return@filter false
                        val expected = updates[key].orEmpty()
                        val got = afterMap[key].orEmpty()
                        if (key == "TRACKNUMBER" || key == "DISCNUMBER") {
                            expected.trim().toIntOrNull() != got.trim().toIntOrNull()
                        } else {
                            expected != got
                        }
                    }
                    if (mismatched.isNotEmpty()) {
                        errorHolder = "写入后校验不一致：${mismatched.joinToString()}"
                        return@writeSafely false
                    }
                    if (edits.lyrics != null && !lyricsMatchesReadback(edits.lyrics.text, after.lyrics)) {
                        AppLog.w(
                            "SongSaver",
                            "歌词读回不一致：expected=${edits.lyrics.text.length} " +
                                "actual=${after.lyrics?.length ?: -1} riff=$riffContainer",
                        )
                        // WAV/AIFF 保留一条兜底：极少数非标准容器若写不进 USLT，不阻断保存，
                        // 由 finalizeSave 保存高优先级缓存并在结果里明确提示。
                        // 标准 WAV/AIFF 的 ID3v2 chunk 正常应能读回一致。
                        if (riffContainer) {
                            lyricsEmbeddedHolder = false
                        } else {
                            errorHolder = "歌词写入后校验失败"
                            return@writeSafely false
                        }
                    }
                    if (edits.cover != null && coverEmbeddedHolder) {
                        val found = after.pictures.any { it.data.contentEquals(edits.cover.bytes) }
                        if (!found) coverEmbeddedHolder = false
                    }
                }
                true
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                errorHolder = e.message ?: e.javaClass.simpleName
                false
            }
        }
        return LocalApplyResult(
            ok = wrote,
            error = if (wrote) null else (errorHolder ?: "源文件不可写"),
            mergedTags = mergedHolder,
            coverEmbedded = coverEmbeddedHolder,
            lyricsEmbedded = lyricsEmbeddedHolder,
        )
    }

    private fun isRiffContainer(path: String): Boolean {
        val ext = path.substringBefore('?').substringAfterLast('.', "").lowercase()
        if (ext in setOf("wav", "wave", "aif", "aiff", "aifc")) return true
        val header = runCatching {
            val input = if (path.startsWith("content://")) {
                context.contentResolver.openInputStream(Uri.parse(path))
            } else {
                File(path).inputStream()
            }
            input?.use { stream ->
                val bytes = ByteArray(12)
                if (stream.read(bytes) >= 12) bytes else null
            }
        }.getOrNull() ?: return false
        val ascii = String(header, Charsets.US_ASCII)
        return ((ascii.startsWith("RIFF") || ascii.startsWith("RF64") || ascii.startsWith("BW64")) &&
            ascii.substring(8, 12) == "WAVE") ||
            (ascii.startsWith("FORM") && ascii.substring(8, 12) in setOf("AIFF", "AIFC"))
    }

    private fun mergeTags(base: EditableTags, edited: EditableTags, actual: EditableTags): EditableTags {
        fun pick(baseValue: String, editedValue: String, actualValue: String): String =
            if (editedValue != baseValue) editedValue else actualValue
        return EditableTags(
            title = pick(base.title, edited.title, actual.title),
            artist = pick(base.artist, edited.artist, actual.artist),
            album = pick(base.album, edited.album, actual.album),
            albumArtist = pick(base.albumArtist, edited.albumArtist, actual.albumArtist),
            genre = pick(base.genre, edited.genre, actual.genre),
            date = pick(base.date, edited.date, actual.date),
            trackNumber = pick(base.trackNumber, edited.trackNumber, actual.trackNumber),
            discNumber = pick(base.discNumber, edited.discNumber, actual.discNumber),
            composer = pick(base.composer, edited.composer, actual.composer),
            lyricist = pick(base.lyricist, edited.lyricist, actual.lyricist),
            comment = pick(base.comment, edited.comment, actual.comment),
        )
    }

    private fun AudioTagData.toEditableTags(): EditableTags = EditableTags(
        title = title.orEmpty(),
        artist = artist.orEmpty(),
        album = album.orEmpty(),
        albumArtist = albumArtist.orEmpty(),
        genre = genre.orEmpty(),
        date = date.orEmpty(),
        trackNumber = trackNumber.orEmpty(),
        discNumber = discNumber?.toString().orEmpty(),
        composer = composer.orEmpty(),
        lyricist = lyricist.orEmpty(),
        comment = comment.orEmpty(),
    )

    private fun EditableTags.toFieldMap(): Map<String, String> = linkedMapOf(
        "TITLE" to title,
        "ARTIST" to artist,
        "ALBUM" to album,
        "ALBUMARTIST" to albumArtist,
        "GENRE" to genre,
        "DATE" to date,
        "TRACKNUMBER" to trackNumber,
        "DISCNUMBER" to discNumber,
        "COMPOSER" to composer,
        "LYRICIST" to lyricist,
        "COMMENT" to comment,
    )

    private fun lyricsExtension(format: LyricoLyricsFormat): String =
        if (format == LyricoLyricsFormat.TTML) "ttml" else "lrc"

    private fun coverExtension(mime: String): String = when (mime.lowercase()) {
        "image/png" -> "png"
        "image/webp" -> "webp"
        "image/gif" -> "gif"
        "image/bmp" -> "bmp"
        else -> "jpg"
    }

    private companion object {
        val COVER_EXTENSIONS = listOf("jpg", "jpeg", "png", "webp", "gif", "bmp")
    }
}

/**
 * 歌词写入后的读回校验。
 *
 * `AudioTagReader.read()` 会 `trim()` 标签值再交给界面（历史行为，MP3/FLAC/ID3 均如此），
 * 所以用户匹配的歌词末尾若带换行，写入前 expected 比读回的 actual 多 1 个字符并不是失败：
 * 标签已经完整写进音频。比较前只归一化行尾与首尾空白，正文内部任何差异仍判失败。
 */
internal fun lyricsMatchesReadback(expected: String, actual: String?): Boolean {
    if (actual == null) return false
    if (expected == actual) return true
    fun canonical(text: String): String =
        text.replace("\r\n", "\n").replace('\r', '\n').trim()
    return canonical(expected) == canonical(actual)
}
