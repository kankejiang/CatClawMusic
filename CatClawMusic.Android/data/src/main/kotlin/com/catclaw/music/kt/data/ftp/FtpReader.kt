package com.catclaw.music.kt.data.ftp

import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.data.remote.ProxyLocation
import com.catclaw.music.kt.data.remote.RemoteFile
import com.catclaw.music.kt.data.remote.RemoteStreamProxy
import com.catclaw.music.kt.data.remote.StreamReader
import java.io.IOException
import java.time.Duration
import javax.inject.Inject
import javax.inject.Singleton
import org.apache.commons.net.ftp.FTP
import org.apache.commons.net.ftp.FTPClient
import org.apache.commons.net.ftp.FTPSClient
import org.apache.commons.net.util.TrustManagerUtils

/**
 * FTP / FTPS（显式 AUTH TLS）读取器：一个实例持有**一条**控制连接，同步串行使用。
 * 代理侧按 `host|port|user|tls` 复用同一实例，所以播放时 Range 请求不会每次重新登录。
 *
 * 读区间用 `REST <offset>` + `RETR`（[FTPClient.setRestartOffset]），这是 FTP 取流的通用做法；
 * 服务器不支持 REST 时 retrieveFileStream 会失败 / 返回 null，表现为播放失败而不是读出脏数据。
 */
class FtpReader(
    private val target: FtpTarget,
    /** 测试口：单测塞进本地假 FTP 时改超时，真机走默认值 */
    private val timeoutMs: Int = DEFAULT_TIMEOUT_MS,
) : StreamReader {

    private var client: FTPClient? = null
    private val sizeCache = HashMap<String, Long>()

    private fun open(): FTPClient {
        val ftp: FTPClient = if (target.useTls) {
            FTPSClient().apply { setTrustManager(TrustManagerUtils.getAcceptAllTrustManager()) }
        } else {
            FTPClient()
        }
        ftp.connectTimeout = timeoutMs
        ftp.defaultTimeout = timeoutMs
        ftp.controlEncoding = "UTF-8"
        ftp.connect(target.host, target.port)
        val user = target.user.ifEmpty { "anonymous" }
        val pass = if (target.user.isEmpty()) "anonymous@" else target.password
        if (!ftp.login(user, pass)) {
            runCatching { ftp.disconnect() }
            throw IOException("FTP 登录失败")
        }
        if (ftp is FTPSClient) {
            ftp.execPBSZ(0)
            ftp.execPROT("P")
        }
        ftp.enterLocalPassiveMode()
        ftp.setFileType(FTP.BINARY_FILE_TYPE)
        ftp.setDataTimeout(Duration.ofMillis(timeoutMs.toLong()))
        ftp.setListHiddenFiles(false)
        return ftp
    }

    private fun ensure(): FTPClient {
        val current = client
        if (current != null && current.isConnected) return current
        return open().also { client = it }
    }

    private fun reset() {
        runCatching { client?.disconnect() }
        client = null
    }

    @Synchronized
    override fun root(): String {
        val ftp = ensure()
        return runCatching { ftp.printWorkingDirectory() }.getOrNull()?.takeIf { it.isNotBlank() } ?: "/"
    }

    @Synchronized
    override fun list(remotePath: String): List<RemoteFile> = withReconnect {
        val ftp = ensure()
        val dir = normalize(remotePath)
        val entries = ftp.listFiles(dir) ?: return@withReconnect emptyList()
        entries.mapNotNull { f ->
            if (f.name == "." || f.name == ".." || f.name.isNullOrBlank()) return@mapNotNull null
            val child = joinFtpPath(dir, f.name)
            val isDir = f.isDirectory
            val size = if (isDir) 0L else f.size
            if (!isDir && size >= 0) sizeCache[child] = size
            RemoteFile(
                name = f.name,
                path = child,
                isDirectory = isDir,
                size = size,
                lastModifiedSeconds = f.timestamp?.timeInMillis?.div(1000) ?: 0L,
            )
        }
    }

    @Synchronized
    override fun fileSize(remotePath: String): Long {
        val path = normalize(remotePath)
        sizeCache[path]?.let { return it }
        return withReconnect {
            val ftp = ensure()
            val listed = runCatching { ftp.mlistFile(path) }.getOrNull()
            var size = listed?.takeIf { !it.isDirectory }?.size ?: -1L
            if (size < 0) {
                val parent = ftpParentOf(path)
                val name = path.substringAfterLast('/')
                runCatching { ftp.listFiles(parent) }.getOrNull()
                    ?.firstOrNull { it.name == name && !it.isDirectory }
                    ?.let { size = it.size }
            }
            if (size >= 0) sizeCache[path] = size
            size
        }
    }

    @Synchronized
    override fun read(remotePath: String, offset: Long, buffer: ByteArray, count: Int): Int {
        if (count <= 0) return 0
        val path = normalize(remotePath)
        return withReconnect {
            val ftp = ensure()
            ftp.setRestartOffset(offset)
            val stream = ftp.retrieveFileStream(path)
                ?: throw IOException("FTP 取流失败（服务器可能不支持断点续传）")
            var total = 0
            try {
                while (total < count) {
                    val n = stream.read(buffer, total, count - total)
                    if (n <= 0) break
                    total += n
                }
            } finally {
                runCatching { stream.close() }
            }
            // 必须收尾 RETR 的响应，否则控制连接上会残留一条 226/426。
            // 只读到区间末尾就主动关流时，多数服务器（pyftpdlib / vsftpd / proftpd）会回 426 "transfer aborted"
            // 而不是 226 —— 数据本身已经拿到，这只是提前结束的正常回执，不能当失败；completePendingCommand
            // 无论返回 true/false 都已经把这条响应从控制连接读掉了。
            runCatching { ftp.completePendingCommand() }
            total
        }
    }

    @Synchronized
    override fun close() = reset()

    /** 连接断了（NAS 空闲超时很常见）就重连一次再重放当前操作 */
    private inline fun <T> withReconnect(block: () -> T): T {
        return try {
            block()
        } catch (first: IOException) {
            reset()
            try {
                block()
            } catch (second: IOException) {
                reset()
                throw second
            }
        } catch (first: RuntimeException) {
            reset()
            throw first
        }
    }

    private fun normalize(path: String): String {
        val trimmed = path.trim().ifEmpty { "/" }
        return if (trimmed.startsWith("/")) trimmed else "/$trimmed"
    }

    companion object {
        const val DEFAULT_TIMEOUT_MS = 15_000
    }
}

/** 进程内唯一的 FTP→HTTP 代理持有者（架构同 SmbProxyHost） */
@Singleton
class FtpProxyHost @Inject constructor() {

    @Volatile
    private var proxy: RemoteStreamProxy? = null

    @Synchronized
    private fun proxy(): RemoteStreamProxy? = proxy ?: RemoteStreamProxy(
        prefix = "ftp/",
        threadName = "catclaw-ftp-proxy",
        parse = { url -> parseFtpUrl(url)?.let { ProxyLocation(it.serviceKey, it.remotePath) } },
        openReader = { url ->
            val target = parseFtpUrl(url) ?: throw IOException("ftp 地址解析失败")
            FtpReader(target)
        },
    ).takeIf { it.start() }?.also { proxy = it }

    fun httpUrlFor(ftpUrl: String): String? = proxy()?.toHttpUrl(ftpUrl)

    fun httpPrefix(): String? = proxy()?.httpPrefix()
}

/** FTP 连通性探测：能登录并列出起始目录就算通，返回给 UI 的文案与 SmbProbe 同形 */
object FtpProbe {
    fun test(profile: ConnectionProfile): String {
        val target = parseFtpUrl(ftpUrlOf(profile, profile.basePath.ifBlank { "/" }))
            ?: return "fail ftp 地址解析失败"
        val reader = FtpReader(target)
        return try {
            val root = if (profile.basePath.isBlank()) reader.root() else target.remotePath
            val entries = reader.list(root)
            "ok ${entries.size} 项"
        } catch (e: Exception) {
            "fail ${e.message ?: e.javaClass.simpleName}"
        } finally {
            runCatching { reader.close() }
        }
    }
}