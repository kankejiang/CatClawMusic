package com.catclaw.music.kt.lyrico.write

import android.content.Context
import com.catclaw.music.kt.core.model.ProtocolType
import com.catclaw.music.kt.core.net.RemoteHttp
import com.catclaw.music.kt.data.db.LibraryDao
import dagger.hilt.android.qualifiers.ApplicationContext
import java.io.File
import java.io.IOException
import javax.inject.Inject
import javax.inject.Singleton
import kotlin.coroutines.cancellation.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.MediaType.Companion.toMediaTypeOrNull
import okhttp3.RequestBody
import okio.BufferedSink

/** 远程音频写回结果。 */
sealed interface RewriteOutcome {
    data object Success : RewriteOutcome
    data class Unsupported(val reason: String) : RewriteOutcome
    data class Failed(val message: String) : RewriteOutcome
}

/**
 * 网络音乐写回 NAS 的最简流程：
 *
 * ```
 * GET 原始文件 → 缓存目录临时文件 → TagLib 改标签 → PUT 回原地址
 * ```
 *
 * 远程修改只能按整文件处理（TagLib/各容器格式无法只改远端的小片段），所以这里先用
 * 流式下载/上传，避免把 100 MB 的 FLAC 塞进内存。临时文件用完即删；任何一步失败都不
 * 会留下半截文件给播放器。
 *
 * 目前支持标准 WebDAV 的 HTTP(S) PUT。SMB 的文件地址是本地代理 URL，暂时没有回写通道，
 * 调用方会收到 Unsupported 并退化为“只保存到应用曲库/缓存”。
 */
@Singleton
class RemoteAudioRewriter @Inject constructor(
    @ApplicationContext private val context: Context,
    private val dao: LibraryDao,
) {

    suspend fun rewrite(
        filePath: String,
        songId: Int,
        /** 只用于临时文件命名，避免两个并发写回共用一个文件 */
        tag: String,
        /** 0..1 的总进度：下载占 0..0.45，改标签后 0.55 起上传 */
        onProgress: ((Float) -> Unit)? = null,
        block: suspend (localFile: File) -> Unit,
    ): RewriteOutcome = withContext(Dispatchers.IO) {
        val protocol = runCatching { dao.songById(songId)?.protocol }.getOrNull()
        if (protocol != null && protocol != ProtocolType.WebDAV.ordinal) {
            return@withContext when (protocol) {
                ProtocolType.Navidrome.ordinal -> RewriteOutcome.Unsupported("Navidrome/Subsonic 不支持写回")
                ProtocolType.Emby.ordinal, ProtocolType.Jellyfin.ordinal -> RewriteOutcome.Unsupported("Emby/Jellyfin 不支持写回")
                ProtocolType.Plex.ordinal -> RewriteOutcome.Unsupported("Plex 不支持写回")
                ProtocolType.SMB.ordinal -> RewriteOutcome.Unsupported("SMB 写回暂未支持")
                ProtocolType.Dlna.ordinal -> RewriteOutcome.Unsupported("DLNA 不支持写回")
                ProtocolType.Nfs.ordinal -> RewriteOutcome.Unsupported("NFS 写回暂未支持")
                ProtocolType.Ftp.ordinal -> RewriteOutcome.Unsupported("FTP 写回暂未支持")
                ProtocolType.Sftp.ordinal -> RewriteOutcome.Unsupported("SFTP 写回暂未支持")
                else -> RewriteOutcome.Unsupported("该协议不支持写回")
            }
        }
        val lower = filePath.lowercase()
        if (!lower.startsWith("http://") && !lower.startsWith("https://")) {
            return@withContext if (lower.startsWith("smb://")) {
                RewriteOutcome.Unsupported("SMB 写回暂未支持")
            } else {
                RewriteOutcome.Unsupported("不是可回写的网络地址")
            }
        }
        // SMB 入库后 FilePath 指向本机代理 http://127.0.0.1:port/smb/...，不是可 PUT 的目标。
        if ((lower.contains("127.0.0.1") || lower.contains("localhost")) && lower.contains("/smb/")) {
            return@withContext RewriteOutcome.Unsupported("SMB 写回暂未支持")
        }

        val dir = File(context.cacheDir, "remote_rewrite").apply { if (!exists()) mkdirs() }
        val ext = filePath.substringBefore('?').substringAfterLast('/').substringAfterLast('.', "")
            .takeIf { it.matches(Regex("[A-Za-z0-9]{1,5}")) } ?: "audio"
        val temp = File(dir, "$songId-${System.currentTimeMillis()}-$tag.$ext")
        try {
            onProgress?.invoke(0f)
            val download = RemoteHttp.client.newCall(RemoteHttp.request(filePath)).execute()
            download.use { response ->
                if (!response.isSuccessful) {
                    return@withContext RewriteOutcome.Failed("下载原文件失败 HTTP ${response.code}")
                }
                val body = response.body ?: return@withContext RewriteOutcome.Failed("下载原文件为空")
                val total = body.contentLength()
                var copied = 0L
                var lastPublish = 0L
                val buffer = ByteArray(64 * 1024)
                temp.outputStream().use { out ->
                    body.byteStream().use { input ->
                        while (true) {
                            val n = input.read(buffer)
                            if (n < 0) break
                            out.write(buffer, 0, n)
                            copied += n
                            if (total > 0 && onProgress != null) {
                                val now = System.currentTimeMillis()
                                if (now - lastPublish >= 80 || copied >= total) {
                                    lastPublish = now
                                    onProgress(0.45f * copied / total)
                                }
                            }
                        }
                    }
                }
            }
            onProgress?.invoke(0.45f)
            block(temp)
            onProgress?.invoke(0.55f)

            val upload = RemoteHttp.request(filePath).newBuilder()
                .put(ProgressRequestBody(temp, 0.55f, 1f, onProgress))
                .build()
            RemoteHttp.client.newCall(upload).execute().use { response ->
                if (!response.isSuccessful) {
                    return@withContext RewriteOutcome.Failed("上传回 NAS 失败 HTTP ${response.code}")
                }
            }
            onProgress?.invoke(1f)
            RewriteOutcome.Success
        } catch (e: CancellationException) {
            throw e
        } catch (e: IOException) {
            RewriteOutcome.Failed(e.message ?: "写回失败")
        } catch (e: Exception) {
            RewriteOutcome.Failed(e.message ?: e.javaClass.simpleName)
        } finally {
            runCatching { temp.delete() }
        }
    }

    /** 上传时按 64 KB 写块回报进度；OkHttp 会以流式方式写 socket，不会把整文件读进内存。 */
    private class ProgressRequestBody(
        private val file: File,
        private val from: Float,
        private val to: Float,
        private val onProgress: ((Float) -> Unit)?,
    ) : RequestBody() {
        override fun contentType() = "application/octet-stream".toMediaTypeOrNull()
        override fun contentLength(): Long = file.length()

        override fun writeTo(sink: BufferedSink) {
            val total = file.length().coerceAtLeast(1L)
            var written = 0L
            var lastPublish = 0L
            val buffer = ByteArray(64 * 1024)
            file.inputStream().use { input ->
                while (true) {
                    val n = input.read(buffer)
                    if (n < 0) break
                    sink.write(buffer, 0, n)
                    written += n
                    if (onProgress != null) {
                        val now = System.currentTimeMillis()
                        if (now - lastPublish >= 80 || written >= total) {
                            lastPublish = now
                            onProgress(from + (to - from) * (written.toFloat() / total))
                        }
                    }
                }
            }
            onProgress?.invoke(to)
        }
    }
}
