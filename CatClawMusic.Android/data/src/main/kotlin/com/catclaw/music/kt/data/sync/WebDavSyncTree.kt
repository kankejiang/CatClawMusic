package com.catclaw.music.kt.data.sync

import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.net.RemoteHttp
import com.catclaw.music.kt.data.remote.WebDavClient
import java.io.FilterInputStream
import java.io.IOException
import java.io.InputStream
import java.net.URLDecoder
import java.net.URLEncoder
import java.util.concurrent.TimeUnit
import java.util.concurrent.ConcurrentHashMap
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import okhttp3.Dispatcher
import okhttp3.MediaType.Companion.toMediaTypeOrNull
import okhttp3.RequestBody
import okio.BufferedSink
import okio.source

/**
 * 标准 WebDAV 目录适配器。
 *
 * OpenList/Alist 的写入协议与标准 WebDAV 不同，第一版明确不支持；
 * 否则会在「列目录成功、上传 404」时表现得像网络故障。
 */
class WebDavSyncTree(
    profile: ConnectionProfile,
    private val rootPath: String,
) : SyncTree {

    private val client = WebDavClient(profile)
    private val http = RemoteHttp.builder()
        .readTimeout(10, TimeUnit.MINUTES)
        .writeTimeout(10, TimeUnit.MINUTES)
        // OkHttp 默认 maxRequestsPerHost=5：并发同步即使窗口开大，实际也只会同时跑 5 个 PUT。
        // 同步是同一 NAS 上的批量传输，必须把这个上限抬高。
        .dispatcher(
            Dispatcher().apply {
                maxRequests = 64
                maxRequestsPerHost = 32
            },
        )
        .build()

    @Volatile
    private var connected = false
    private val connectMutex = Mutex()
    private val dirLock = Any()
    /** 本次同步已确认存在的远端目录，避免每个文件都把同一串目录再 MKCOL 一遍。 */
    private val ensuredDirs = ConcurrentHashMap.newKeySet<String>()

    private suspend fun ensureConnected() = withContext(Dispatchers.IO) {
        if (connected) return@withContext
        connectMutex.withLock {
            if (connected) return@withLock
            val result = client.testConfigured()
            if (!result.ok) throw IOException("WebDAV 连接失败: ${result.message}")
            if (result.serverType != WebDavClient.ServerType.Standard) {
                throw IOException("当前同步只支持标准 WebDAV，OpenList 暂不支持写入")
            }
            connected = true
        }
    }

    override suspend fun list(): List<SyncFileInfo> = withContext(Dispatchers.IO) {
        ensureConnected()
        val normalizedRoot = normalize(rootPath)
        val entries = try {
            client.listAll(encodePath(normalizedRoot))
        } catch (e: IOException) {
            // 分子目录模式首次同步时远端子目录可能还没建；MKCOL 由 Runner 提前做，
            // 这里再把 404/409 当成空目录兜底，避免把「还没建」误判成网络故障。
            val message = e.message.orEmpty()
            if (message.contains("HTTP 404") || message.contains("HTTP 409")) {
                emptyList()
            } else {
                throw e
            }
        }
        entries
            .asSequence()
            .filter { !it.isDirectory }
            .map { file ->
                SyncFileInfo(
                    relativePath = relativePath(normalizedRoot, file.path),
                    size = file.size,
                    modifiedSeconds = file.lastModifiedSeconds,
                    etag = file.etag,
                )
            }
            .filter { it.relativePath.isNotBlank() }
            .toList()
    }

    /** 提前建好同步根目录；已存在时 WebDAV 返回 405/409，由 [mkcol] 吞掉。 */
    suspend fun ensureDirectory() = withContext(Dispatchers.IO) {
        ensureConnected()
        val normalized = normalize(rootPath)
        if (normalized != "/") ensureRemoteDir(normalized)
    }

    override suspend fun openRead(relativePath: String): InputStream = withContext(Dispatchers.IO) {
        ensureConnected()
        val request = RemoteHttp.request(client.buildStreamUrl(encodedFullPath(relativePath)))
        val response = http.newCall(request).execute()
        if (!response.isSuccessful) {
            response.close()
            throw IOException("HTTP ${response.code} 读取 ${relativePath}")
        }
        val body = response.body ?: run {
            response.close()
            throw IOException("空响应: $relativePath")
        }
        object : FilterInputStream(body.byteStream()) {
            override fun close() {
                runCatching { super.close() }
                response.close()
            }
        }
    }

    override suspend fun write(relativePath: String, input: InputStream, size: Long): SyncFileInfo = withContext(Dispatchers.IO) {
        ensureConnected()
        ensureParent(relativePath)
        val name = relativePath.substringAfterLast('/')
        val body = object : RequestBody() {
            override fun contentType() = mimeOf(name).toMediaTypeOrNull()
            override fun contentLength() = size
            override fun writeTo(sink: BufferedSink) {
                input.use { sink.writeAll(it.source()) }
            }
        }
        val request = RemoteHttp.request(client.buildStreamUrl(encodedFullPath(relativePath)))
            .newBuilder()
            .put(body)
            .build()
        http.newCall(request).execute().use { response ->
            if (!response.isSuccessful) throw IOException("HTTP ${response.code} 上传 ${relativePath}")
            SyncFileInfo(
                relativePath = relativePath,
                size = size,
                // PUT 不保证返回 Last-Modified；etag 有就用，没有就标记未知（0），
                // 避免拿源侧时间当远端时间导致下次同步重传。
                modifiedSeconds = 0,
                etag = response.header("ETag")?.trim()?.trim('"')?.ifBlank { null },
            )
        }
    }

    override suspend fun delete(relativePath: String) = withContext(Dispatchers.IO) {
        ensureConnected()
        val request = RemoteHttp.request(client.buildStreamUrl(encodedFullPath(relativePath)))
            .newBuilder()
            .delete()
            .build()
        http.newCall(request).execute().use { response ->
            if (!response.isSuccessful && response.code != 404) {
                throw IOException("HTTP ${response.code} 删除 ${relativePath}")
            }
        }
    }

    private fun ensureParent(relativePath: String) {
        val segments = relativePath.split('/').filter { it.isNotBlank() }.dropLast(1)
        if (segments.isEmpty()) return
        var current = normalize(rootPath).trimEnd('/')
        for (segment in segments) {
            current = "$current/$segment"
            ensureRemoteDir(current)
        }
    }

    /** 并发上传时同一目录只创建一次；创建期间其他 worker 等它完成，避免 404/409 竞态。 */
    private fun ensureRemoteDir(path: String) {
        synchronized(dirLock) {
            if (path in ensuredDirs) return
            mkcol(path)
            ensuredDirs += path
        }
    }

    private fun mkcol(path: String) {
        val request = RemoteHttp.request(client.buildStreamUrl(encodePath(path)))
            .newBuilder()
            .method("MKCOL", null)
            .build()
        http.newCall(request).execute().use { response ->
            // 405 = 已存在，部分服务器用 409 表示父目录或已存在
            if (!response.isSuccessful && response.code != 405 && response.code != 409) {
                throw IOException("HTTP ${response.code} 创建目录 $path")
            }
        }
    }

    private fun encodedFullPath(relativePath: String): String =
        encodePath(normalize(rootPath).trimEnd('/') + "/" + relativePath.trimStart('/'))

    private fun relativePath(root: String, remotePath: String): String {
        val cleanRoot = decodePath(normalize(root)).trimEnd('/')
        val cleanRemote = decodePath(remotePath).trimEnd('/')
        return if (cleanRoot.isEmpty() || cleanRoot == "/") {
            cleanRemote.trimStart('/')
        } else {
            cleanRemote.removePrefix(cleanRoot).trimStart('/')
        }
    }

    /** WebDAV 响应里的 href 是百分号编码的；本地文件名要用解码后的路径。 */
    private fun decodePath(path: String): String =
        path.split('/').joinToString("/") { segment ->
            runCatching {
                URLDecoder.decode(segment.replace("+", "%2B"), "UTF-8")
            }.getOrDefault(segment)
        }

    /** 操作远端时重新按段编码，避免空格/中文在 PUT/GET 时被截断。 */
    private fun encodePath(path: String): String {
        val leading = path.startsWith("/")
        val body = path.split('/').filter { it.isNotEmpty() }.joinToString("/") { segment ->
            URLEncoder.encode(segment, "UTF-8").replace("+", "%20")
        }
        return if (leading) "/$body" else body
    }

    private fun normalize(path: String): String {
        val clean = path.trim()
        return if (clean.isEmpty() || clean == "/") "/" else "/" + clean.trim('/')
    }

    private fun mimeOf(name: String): String = when (name.substringAfterLast('.', "").lowercase()) {
        "mp3" -> "audio/mpeg"
        "flac" -> "audio/flac"
        "m4a", "aac" -> "audio/mp4"
        "ogg", "opus" -> "audio/ogg"
        "wav" -> "audio/wav"
        "jpg", "jpeg" -> "image/jpeg"
        "png" -> "image/png"
        "lrc", "ttml" -> "text/plain"
        else -> "application/octet-stream"
    }
}
