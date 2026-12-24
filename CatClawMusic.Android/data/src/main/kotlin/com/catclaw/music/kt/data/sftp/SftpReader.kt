package com.catclaw.music.kt.data.sftp

import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.data.remote.ProxyLocation
import com.catclaw.music.kt.data.remote.RemoteFile
import com.catclaw.music.kt.data.remote.RemoteStreamProxy
import com.catclaw.music.kt.data.remote.StreamReader
import com.jcraft.jsch.ChannelSftp
import com.jcraft.jsch.JSch
import com.jcraft.jsch.Session
import com.jcraft.jsch.SftpException
import com.jcraft.jsch.SftpProgressMonitor
import java.io.IOException
import java.io.OutputStream
import javax.inject.Inject
import javax.inject.Singleton
import kotlin.math.min

/**
 * SFTP 读取器（JSch）。一条 Session + 一个 sftp 通道，同步串行使用。
 *
 * 区间读取用 `get(..., mode = RESUME, skip = offset)` + 计数监视器提前叫停：
 * JSch 没有"读 N 字节"的接口，但进度回调返回 false 就会停下传输，拿到区间后立刻结束。
 * 主机指纹不校验（`StrictHostKeyChecking=no`）—— 局域网 NAS 的自签主机密钥没有可信分发渠道。
 */
class SftpReader(
    private val target: SftpTarget,
    private val timeoutMs: Int = DEFAULT_TIMEOUT_MS,
) : StreamReader {

    private var session: Session? = null
    private var channel: ChannelSftp? = null
    private var home: String? = null
    private val sizeCache = HashMap<String, Long>()

    private fun open(): ChannelSftp {
        if (target.user.isEmpty()) throw IOException("SFTP 需要用户名")
        val jsch = JSch()
        val s = jsch.getSession(target.user, target.host, target.port)
        s.setPassword(target.password)
        s.setConfig("StrictHostKeyChecking", "no")
        s.setConfig("PreferredAuthentications", "password,keyboard-interactive")
        s.timeout = timeoutMs
        s.connect(timeoutMs)
        val ch = s.openChannel("sftp") as ChannelSftp
        ch.connect(timeoutMs)
        session = s
        channel = ch
        return ch
    }

    private fun ensure(): ChannelSftp {
        val current = channel
        if (current != null && current.isConnected && session?.isConnected == true) return current
        return open()
    }

    private fun reset() {
        runCatching { channel?.disconnect() }
        runCatching { session?.disconnect() }
        channel = null
        session = null
    }

    /** `/` 或空 → 用户 home（绝大多数 SFTP 账号被 chroot 或只该看 home），否则用配置目录 */
    private fun homeDir(sftp: ChannelSftp): String {
        home?.let { return it }
        val value = runCatching { sftp.home }.getOrNull()?.takeIf { it.isNotBlank() } ?: "/"
        home = value
        return value
    }

    private fun resolve(sftp: ChannelSftp, path: String): String {
        val clean = path.trim()
        return if (clean.isEmpty() || clean == "/") homeDir(sftp) else clean
    }

    @Synchronized
    override fun root(): String = withReconnect { resolve(ensure(), target.remotePath) }

    @Synchronized
    override fun list(remotePath: String): List<RemoteFile> = withReconnect {
        val sftp = ensure()
        val dir = resolve(sftp, remotePath)
        val entries = sftp.ls(dir)
        val out = ArrayList<RemoteFile>(entries.size)
        for (entry in entries) {
            val name = entry.filename ?: continue
            if (name == "." || name == "..") continue
            val attrs = entry.attrs ?: continue
            val child = joinSftpPath(dir, name)
            var isDir = attrs.isDir
            var size = attrs.size
            if (attrs.isLink) {
                val real = runCatching { sftp.stat(child) }.getOrNull() ?: continue
                // 指向目录的软链接不跟：跟进去可能绕成环（music/loop -> music）
                if (real.isDir) continue
                isDir = false
                size = real.size
            }
            if (!isDir) sizeCache[child] = size
            out += RemoteFile(
                name = name,
                path = child,
                isDirectory = isDir,
                size = if (isDir) 0L else size,
                lastModifiedSeconds = attrs.mTime.toLong(),
            )
        }
        out
    }

    @Synchronized
    override fun fileSize(remotePath: String): Long {
        val cached = sizeCache[remotePath]
        if (cached != null) return cached
        return withReconnect {
            val sftp = ensure()
            val path = resolve(sftp, remotePath)
            val size = try {
                sftp.stat(path).size
            } catch (e: SftpException) {
                if (e.id == ChannelSftp.SSH_FX_NO_SUCH_FILE) return@withReconnect -1L
                throw e
            }
            sizeCache[remotePath] = size
            size
        }
    }

    @Synchronized
    override fun read(remotePath: String, offset: Long, buffer: ByteArray, count: Int): Int {
        if (count <= 0) return 0
        return withReconnect {
            val sftp = ensure()
            val path = resolve(sftp, remotePath)
            val sink = RangeSink(count)
            try {
                sftp.get(path, sink, LimitMonitor(count), ChannelSftp.RESUME, offset)
            } catch (e: SftpException) {
                // 读满区间后 JSch 主动结束传输，有的服务器会回一个 EOF 错误码；已经拿到的字节照常返回
                if (sink.size == 0 || e.id != ChannelSftp.SSH_FX_EOF) throw e
            }
            val n = min(sink.size, count)
            if (n > 0) System.arraycopy(sink.data, 0, buffer, 0, n)
            n
        }
    }

    @Synchronized
    override fun close() = reset()

    private inline fun <T> withReconnect(block: () -> T): T {
        return try {
            block()
        } catch (first: Exception) {
            reset()
            try {
                block()
            } catch (second: Exception) {
                reset()
                throw IOException(second.message ?: second.javaClass.simpleName, second)
            }
        }
    }

    /** 只收前 limit 字节的 OutputStream：JSch 可能多塞一点进来，直接丢弃 */
    private class RangeSink(private val limit: Int) : OutputStream() {
        val data = ByteArray(limit)
        var size = 0

        override fun write(b: Int) {
            if (size < limit) data[size++] = b.toByte()
        }

        override fun write(b: ByteArray, off: Int, len: Int) {
            val n = min(len, limit - size)
            if (n > 0) {
                System.arraycopy(b, off, data, size, n)
                size += n
            }
        }
    }

    /**
     * 进度回调返回 false 会终止传输 —— 读满请求区间就停，不用把整首歌拉完。
     *
     * JSch 的 count 回调不是累计值，而是**本次读到的字节数**（每块约 32KB）；但 RESUME 模式下
     * `ChannelSftp.get` 在开始传输前会先额外回调一次 `count(skip)`，那一次不是数据，要忽略。
     * 另外 JSch 先 write 再回调 count，所以停止时会比 limit 多写出不到一块，由 RangeSink 截断。
     */
    private class LimitMonitor(private val limit: Int) : SftpProgressMonitor {
        private var received = 0L
        private var skipCallbackPending = true

        override fun init(op: Int, src: String?, dest: String?, max: Long) = Unit

        override fun count(count: Long): Boolean {
            if (skipCallbackPending) {
                skipCallbackPending = false
                return true
            }
            received += count
            return received < limit
        }

        override fun end() = Unit
    }

    companion object {
        const val DEFAULT_TIMEOUT_MS = 15_000
    }
}

/** 进程内唯一的 SFTP→HTTP 代理持有者 */
@Singleton
class SftpProxyHost @Inject constructor() {

    @Volatile
    private var proxy: RemoteStreamProxy? = null

    @Synchronized
    private fun proxy(): RemoteStreamProxy? = proxy ?: RemoteStreamProxy(
        prefix = "sftp/",
        threadName = "catclaw-sftp-proxy",
        parse = { url -> parseSftpUrl(url)?.let { ProxyLocation(it.serviceKey, it.remotePath) } },
        openReader = { url ->
            val target = parseSftpUrl(url) ?: throw IOException("sftp 地址解析失败")
            SftpReader(target)
        },
    ).takeIf { it.start() }?.also { proxy = it }

    fun httpUrlFor(sftpUrl: String): String? = proxy()?.toHttpUrl(sftpUrl)

    fun httpPrefix(): String? = proxy()?.httpPrefix()
}

object SftpProbe {
    fun test(profile: ConnectionProfile): String {
        val target = parseSftpUrl(sftpUrlOf(profile, profile.basePath.ifBlank { "/" }))
            ?: return "fail sftp 地址解析失败"
        val reader = SftpReader(target)
        return try {
            val root = reader.root()
            val entries = reader.list(root)
            "ok ${entries.size} 项"
        } catch (e: Exception) {
            "fail ${e.message ?: e.javaClass.simpleName}"
        } finally {
            runCatching { reader.close() }
        }
    }
}