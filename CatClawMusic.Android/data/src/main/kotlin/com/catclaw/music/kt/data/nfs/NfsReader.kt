package com.catclaw.music.kt.data.nfs

import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.data.remote.ProxyLocation
import com.catclaw.music.kt.data.remote.RemoteFile
import com.catclaw.music.kt.data.remote.RemoteStreamProxy
import com.catclaw.music.kt.data.remote.StreamReader
import java.io.IOException
import javax.inject.Inject
import javax.inject.Singleton
import kotlin.math.min

/**
 * NFSv3 读取器：把「NFS 主机 + 导出目录」映射成和 SMB/FTP 一样的文件夹树。
 *
 * 路径到文件句柄：先按 MOUNT EXPORT 列表找最长匹配的导出目录，挂载拿根句柄，再逐级 LOOKUP（带缓存）。
 * `list("/")` 返回服务器导出的各个目录（除非服务器直接导出了 `/`）。
 */
class NfsReader(
    private val target: NfsTarget,
    timeoutMs: Int = 15_000,
    portmapperPort: Int = 111,
) : StreamReader {

    private val client = NfsClient(target.host, target.port, timeoutMs, portmapperPort)
    private val exports: List<String> by lazy {
        client.exports().map { normalizeNfsPath(it) }.sortedByDescending { it.length }
    }
    private val rootHandles = HashMap<String, NfsFileHandle>()
    private val handleCache = HashMap<String, NfsFileHandle>()
    private val sizeCache = HashMap<String, Long>()
    private var rtMax = 0

    @Synchronized
    override fun root(): String = normalizeNfsPath(target.remotePath)

    @Synchronized
    override fun list(remotePath: String): List<RemoteFile> {
        val clean = normalizeNfsPath(remotePath)
        if (clean == "/" && exports.none { it == "/" }) {
            return exports.map { export ->
                val name = export.substringAfterLast('/').ifEmpty { export }
                RemoteFile(name = name, path = export, isDirectory = true)
            }
        }
        val fh = fhFor(clean)
        val entries = readDirAll(fh)
        val out = ArrayList<RemoteFile>(entries.size)
        for (entry in entries) {
            if (entry.name == "." || entry.name == ".." || entry.name.isEmpty()) continue
            var attr = entry.attr
            if (attr == null) {
                val child = client.lookup(fh, entry.name) ?: continue
                attr = runCatching { client.getattr(child) }.getOrNull() ?: continue
            }
            val childPath = joinNfsPath(clean, entry.name)
            if (attr.isDirectory) {
                out += RemoteFile(name = entry.name, path = childPath, isDirectory = true, lastModifiedSeconds = attr.mtimeSeconds)
            } else {
                sizeCache[childPath] = attr.size
                out += RemoteFile(
                    name = entry.name,
                    path = childPath,
                    isDirectory = false,
                    size = attr.size,
                    lastModifiedSeconds = attr.mtimeSeconds,
                )
            }
        }
        return out
    }

    @Synchronized
    override fun fileSize(remotePath: String): Long {
        val clean = normalizeNfsPath(remotePath)
        sizeCache[clean]?.let { return it }
        return try {
            val attr = client.getattr(fhFor(clean))
            if (!attr.isRegularFile) return -1L
            sizeCache[clean] = attr.size
            attr.size
        } catch (e: NfsException) {
            if (e.status == NfsClient.ERR_NOENT) -1L else throw e
        } catch (e: IOException) {
            if (e.cause is NfsException && (e.cause as NfsException).status == NfsClient.ERR_NOENT) -1L else throw e
        }
    }

    @Synchronized
    override fun read(remotePath: String, offset: Long, buffer: ByteArray, count: Int): Int {
        if (count <= 0) return 0
        val clean = normalizeNfsPath(remotePath)
        val fh = fhFor(clean)
        var written = 0
        var position = offset
        while (written < count) {
            if (rtMax <= 0) rtMax = resolveReadMax(fh)
            val want = min(count - written, rtMax)
            val (data, eof) = client.read(fh, position, want)
            if (data.isEmpty()) break
            val n = min(data.size, count - written)
            System.arraycopy(data, 0, buffer, written, n)
            written += n
            position += data.size.toLong()
            if (eof) break
        }
        return written
    }

    @Synchronized
    override fun close() = client.close()

    private fun resolveReadMax(fh: NfsFileHandle): Int {
        val fromServer = runCatching { client.readMaxSize(fh) }.getOrDefault(0)
        return when {
            fromServer <= 0 -> 32 * 1024
            else -> fromServer.coerceIn(8 * 1024, 1024 * 1024)
        }
    }

    private fun readDirAll(dir: NfsFileHandle): List<NfsDirEntry> {
        val all = ArrayList<NfsDirEntry>()
        var cookie = 0L
        var verf = ByteArray(8)
        var usePlus = true
        var pages = 0
        while (pages++ < MAX_DIR_PAGES) {
            val page: NfsDirPage = try {
                if (usePlus) client.readdirPlus(dir, cookie, verf) else client.readdir(dir, cookie, verf)
            } catch (e: NfsException) {
                if (usePlus && e.status == NfsClient.ERR_NOTSUPP) {
                    usePlus = false
                    continue
                }
                throw e
            }
            all += page.entries
            if (page.eof || page.entries.isEmpty()) break
            val lastCookie = page.entries.last().cookie
            if (lastCookie == cookie) break
            cookie = lastCookie
            verf = page.cookieVerf
        }
        return all
    }

    private fun fhFor(path: String): NfsFileHandle {
        val clean = normalizeNfsPath(path)
        handleCache[clean]?.let { return it }
        val export = exports.firstOrNull { exp ->
            exp == "/" || clean == exp || clean.startsWith("$exp/")
        } ?: throw IOException("NFS 服务器没有包含 $clean 的导出目录")
        var fh = rootHandles.getOrPut(export) { client.mountExport(export) }
        val relative = if (export == "/") clean.trimStart('/') else clean.removePrefix(export).trimStart('/')
        if (relative.isNotEmpty()) {
            for (part in relative.split('/')) {
                if (part.isEmpty()) continue
                fh = client.lookup(fh, part) ?: throw NfsException(NfsClient.ERR_NOENT, "LOOKUP $clean")
            }
        }
        handleCache[clean] = fh
        return fh
    }

    private companion object {
        const val MAX_DIR_PAGES = 2000
    }
}

/** 进程内唯一的 NFS→HTTP 代理持有者 */
@Singleton
class NfsProxyHost @Inject constructor() {

    @Volatile
    private var proxy: RemoteStreamProxy? = null

    @Synchronized
    private fun proxy(): RemoteStreamProxy? = proxy ?: RemoteStreamProxy(
        prefix = "nfs/",
        threadName = "catclaw-nfs-proxy",
        parse = { url -> parseNfsUrl(url)?.let { ProxyLocation(it.serviceKey, it.remotePath) } },
        openReader = { url ->
            val target = parseNfsUrl(url) ?: throw IOException("nfs 地址解析失败")
            NfsReader(target)
        },
    ).takeIf { it.start() }?.also { proxy = it }

    fun httpUrlFor(nfsUrl: String): String? = proxy()?.toHttpUrl(nfsUrl)

    fun httpPrefix(): String? = proxy()?.httpPrefix()
}

object NfsProbe {
    fun test(profile: ConnectionProfile): String {
        val target = parseNfsUrl(nfsUrlOf(profile, "/")) ?: return "fail nfs 地址解析失败"
        val reader = NfsReader(target)
        return try {
            val entries = reader.list(reader.root())
            "ok ${entries.size} 个导出目录"
        } catch (e: Exception) {
            "fail ${e.message ?: e.javaClass.simpleName}"
        } finally {
            runCatching { reader.close() }
        }
    }
}