package com.catclaw.music.kt.data.remote

import com.catclaw.music.kt.core.net.UrlCredentials
import com.catclaw.music.kt.data.smb.SmbStreamProxy
import com.catclaw.music.kt.data.smb.percentEncode
import java.io.OutputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import kotlin.concurrent.thread

/**
 * 文件夹型远程协议（FTP / SFTP / NFS）的读取面。
 *
 * 与 [com.catclaw.music.kt.data.smb.SmbReader] 同形，但不依赖 SMB 的路径语义（反斜杠 / 共享名）：
 * 这里的 [remotePath] 永远是目标协议里的绝对路径（`/` 开头，正斜杠）。
 */
interface StreamReader {
    /** 扫描起点：FTP 是登录后的工作目录，SFTP 是用户 home（或配置的目录），NFS 是 `/`（各导出目录） */
    fun root(): String

    fun list(remotePath: String): List<RemoteFile>

    /** 文件字节数；不存在返回 -1 */
    fun fileSize(remotePath: String): Long

    /** 从 offset 读最多 count 字节，返回实际读到的字节数（0 = EOF） */
    fun read(remotePath: String, offset: Long, buffer: ByteArray, count: Int): Int

    fun close()
}

/** 代理 URL 里编码的一段目标：服务复用键（同一账号/主机共用一个连接）+ 远端绝对路径 */
data class ProxyLocation(val serviceKey: String, val remotePath: String)

/**
 * 把任意文件夹型协议转成本地 HTTP 供 ExoPlayer 取流 —— 与 SMB 那套 [SmbStreamProxy] 完全同构：
 * 监听 127.0.0.1（端口仍从 19876..19975 里挑一个），路径 `/前缀/{percent-encoded 原始 URL}`，
 * 支持 Range/206，512 KB 分块回写。
 *
 * 每个协议起一个实例（前缀不同：`ftp/`、`sftp/`、`nfs/`），解析原始 URL 与打开读取器的逻辑由调用方给。
 */
class RemoteStreamProxy(
    prefix: String,
    private val threadName: String,
    private val parse: (String) -> ProxyLocation?,
    private val openReader: (String) -> StreamReader,
) : AutoCloseable {

    /** 带尾斜杠，如 `ftp/` */
    val prefix: String = prefix.trimEnd('/') + "/"

    @Volatile
    private var port = -1
    private var server: ServerSocket? = null
    private var acceptThread: Thread? = null
    private val readers = HashMap<String, StreamReader>()

    val boundPort: Int get() = port

    @Synchronized
    fun start(): Boolean {
        if (port > 0) return true
        val loopback = InetAddress.getByName("127.0.0.1")
        for (candidate in SmbStreamProxy.PORT_START..SmbStreamProxy.PORT_END) {
            val bound = runCatching { ServerSocket(candidate, SmbStreamProxy.BACKLOG, loopback) }.getOrNull() ?: continue
            server = bound
            port = candidate
            acceptThread = thread(isDaemon = true, name = threadName) { acceptLoop(bound) }
            return true
        }
        return false
    }

    fun toHttpUrl(remoteUrl: String): String? {
        if (port <= 0 && !start()) return null
        return "http://127.0.0.1:$port/$prefix${percentEncode(remoteUrl.trim())}"
    }

    /** 批量入库用：代理的 URL 前缀（`http://127.0.0.1:<port>/ftp/`），起不来返回 null */
    fun httpPrefix(): String? {
        if (port <= 0 && !start()) return null
        return "http://127.0.0.1:$port/$prefix"
    }

    private fun acceptLoop(socket: ServerSocket) {
        while (!socket.isClosed) {
            val client = runCatching { socket.accept() }.getOrNull() ?: return
            thread(isDaemon = true, name = "$threadName-conn") { handle(client) }
        }
    }

    private fun handle(client: Socket) {
        client.use { socket ->
            runCatching {
                val input = socket.getInputStream().bufferedReader()
                val requestLine = input.readLine() ?: return
                val headers = HashMap<String, String>()
                while (true) {
                    val line = input.readLine() ?: break
                    if (line.isEmpty()) break
                    val idx = line.indexOf(':')
                    if (idx > 0) headers[line.substring(0, idx).trim().lowercase()] = line.substring(idx + 1).trim()
                }
                val parts = requestLine.split(' ')
                if (parts.size < 2 || !parts[0].equals("GET", true)) {
                    socket.getOutputStream().writeProxyStatus(405, 0, "Method Not Allowed")
                    return
                }
                respond(parts[1], headers, socket.getOutputStream())
            }.onFailure {
                runCatching { socket.getOutputStream().writeProxyStatus(500, 0, "Proxy Error") }
            }
        }
    }

    private fun respond(rawUrl: String, headers: Map<String, String>, out: OutputStream) {
        val path = rawUrl.substringBefore('?')
        if (!path.startsWith("/$prefix")) {
            out.writeProxyStatus(404, 0, "Not Found")
            return
        }
        val remoteUrl = UrlCredentials.percentDecode(path.removePrefix("/$prefix"))
        val location = parse(remoteUrl)
        if (location == null) {
            out.writeProxyStatus(400, 0, "Bad URL")
            return
        }

        val reader = runCatching { readers.getOrPut(location.serviceKey) { openReader(remoteUrl) } }.getOrNull()
        if (reader == null) {
            out.writeProxyStatus(502, 0, "Bad Gateway")
            return
        }
        val fileSize = runCatching { reader.fileSize(location.remotePath) }.getOrDefault(-1L)
        if (fileSize < 0L) {
            out.writeProxyStatus(404, 0, "Not Found")
            return
        }

        val range = SmbStreamProxy.parseRange(headers["range"], fileSize)
        val startAt = range?.first ?: 0L
        val endAt = range?.second ?: (fileSize - 1).coerceAtLeast(0L)
        val length = (endAt - startAt + 1).coerceAtLeast(0L)

        out.writeProxyStatus(
            code = if (range != null) 206 else 200,
            contentLength = length,
            reason = "OK",
            extra = buildList {
                add("Accept-Ranges: bytes")
                add("Content-Type: application/octet-stream")
                if (range != null) add("Content-Range: bytes $startAt-$endAt/$fileSize")
            },
        )
        if (length == 0L) return

        val buffer = ByteArray(SmbStreamProxy.CHUNK)
        var offset = startAt
        var remaining = length
        while (remaining > 0) {
            val want = minOf(remaining, buffer.size.toLong()).toInt()
            val got = runCatching { reader.read(location.remotePath, offset, buffer, want) }.getOrDefault(0)
            if (got <= 0) break
            out.write(buffer, 0, got)
            offset += got
            remaining -= got
        }
        out.flush()
    }

    override fun close() {
        runCatching { server?.close() }
        server = null
        acceptThread = null
        port = -1
        synchronized(readers) {
            readers.values.forEach { runCatching { it.close() } }
            readers.clear()
        }
    }
}

private fun OutputStream.writeProxyStatus(
    code: Int,
    contentLength: Long,
    reason: String,
    extra: List<String> = emptyList(),
) {
    val head = buildString {
        append("HTTP/1.1 ").append(code).append(' ').append(reason).append("\r\n")
        append("Content-Length: ").append(contentLength).append("\r\n")
        extra.forEach { append(it).append("\r\n") }
        append("Connection: close\r\n\r\n")
    }
    write(head.toByteArray(Charsets.US_ASCII))
    flush()
}