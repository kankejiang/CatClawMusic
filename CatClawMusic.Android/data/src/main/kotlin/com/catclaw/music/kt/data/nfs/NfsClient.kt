package com.catclaw.music.kt.data.nfs

import java.io.IOException

/** NFSv3 状态码非 0 时抛出；[status] 是 RFC 1813 的 nfsstat3 原值 */
internal class NfsException(val status: Int, val op: String) : IOException("NFS $op 失败（状态 $status）")

/** NFS 文件句柄（最长 64 字节的不透明数据），按内容判等才能当 Map 键 */
class NfsFileHandle(val bytes: ByteArray) {
    private val key = String(bytes, Charsets.ISO_8859_1)

    override fun equals(other: Any?): Boolean = other is NfsFileHandle && key == other.key

    override fun hashCode(): Int = key.hashCode()
}

internal data class NfsAttr(val type: Int, val size: Long, val mtimeSeconds: Long, val mode: Int) {
    val isDirectory: Boolean get() = type == TYPE_DIR
    val isRegularFile: Boolean get() = type == TYPE_REG

    companion object {
        const val TYPE_REG = 1
        const val TYPE_DIR = 2
    }
}

internal data class NfsDirEntry(val name: String, val cookie: Long, val attr: NfsAttr?)

internal data class NfsDirPage(val entries: List<NfsDirEntry>, val eof: Boolean, val cookieVerf: ByteArray)

/**
 * NFSv3 客户端（ONC RPC + XDR，纯 Kotlin）：portmapper 找 MOUNT 端口 → MOUNT 挂载拿根文件句柄 →
 * LOOKUP / READDIRPLUS / READ / GETATTR。
 *
 * 安卓没有内核 NFS 客户端，也没有可用的用户态库；这里只实现读音乐所需的最小过程集，
 * 走的是 Synology / 群晖 / Linux nfs-kernel-server 都默认开启的 NFSv3 over TCP 路径。
 * 不实现 NFSv4（只有 v4 的服务器会在 MOUNT 这一步报"没有注册 MOUNT"）。
 */
internal class NfsClient(
    private val host: String,
    private val nfsPort: Int = NFS_DEFAULT_PORT,
    private val timeoutMs: Int = 15_000,
    /** portmapper / rpcbind 端口，固定 111；单测换成本地假服务的临时端口 */
    private val portmapperPort: Int = 111,
) : AutoCloseable {

    private val nfs = RpcTcpClient(host, nfsPort, timeoutMs)
    private var mountClient: RpcTcpClient? = null

    private fun findPort(prog: Int, vers: Int): Int {
        val args = XdrWriter().apply {
            u32(prog); u32(vers); u32(6 /* IPPROTO_TCP */); u32(0)
        }.toByteArray()
        val reader = try {
            RpcUdp.call(host, portmapperPort, 100000, 2, 3, args)
        } catch (udpError: Exception) {
            RpcTcpClient(host, portmapperPort, timeoutMs).use { it.call(100000, 2, 3, args) }
        }
        return reader.u32()
    }

    private fun mount(): RpcTcpClient {
        mountClient?.let { return it }
        val port = findPort(100005, 3)
        if (port <= 0) throw IOException("NFS 服务器没有注册 MOUNT v3（可能只启用了 NFSv4）")
        return RpcTcpClient(host, port, timeoutMs).also { mountClient = it }
    }

    /** MOUNT v3 EXPORT：列服务器导出的目录 */
    fun exports(): List<String> {
        val r = mount().call(100005, 3, 5)
        val out = ArrayList<String>()
        while (r.bool()) {
            out += r.string()
            while (r.bool()) r.string()
        }
        return out
    }

    fun mountExport(dirPath: String): NfsFileHandle {
        val args = XdrWriter().apply { string(dirPath) }.toByteArray()
        val r = mount().call(100005, 3, 1, args)
        val status = r.u32()
        if (status != 0) throw NfsException(status, "MOUNT $dirPath")
        return NfsFileHandle(r.bytes())
    }

    fun getattr(fh: NfsFileHandle): NfsAttr {
        val args = XdrWriter().apply { bytes(fh.bytes) }.toByteArray()
        val r = nfs.call(100003, 3, 1, args)
        checkStatus(r, "GETATTR")
        return readPostOpAttr(r) ?: throw IOException("NFS GETATTR 没有返回属性")
    }

    /** @return 子项文件句柄；不存在返回 null */
    fun lookup(dir: NfsFileHandle, name: String): NfsFileHandle? {
        val args = XdrWriter().apply { bytes(dir.bytes); string(name) }.toByteArray()
        val r = nfs.call(100003, 3, 3, args)
        val status = r.u32()
        if (status == ERR_NOENT) return null
        if (status != 0) throw NfsException(status, "LOOKUP $name")
        val fh = NfsFileHandle(r.bytes())
        readPostOpAttr(r)
        readPostOpAttr(r)
        return fh
    }

    /** READDIRPLUS：一次拿到名字 + 属性；服务器不支持（NFS3ERR_NOTSUPP）时抛 [NfsException] 由调用方降级 */
    fun readdirPlus(dir: NfsFileHandle, cookie: Long, cookieVerf: ByteArray): NfsDirPage {
        val verf = if (cookieVerf.size == 8) cookieVerf else ByteArray(8)
        val args = XdrWriter().apply {
            bytes(dir.bytes)
            u64(cookie)
            fixed(verf)
            u32(8 * 1024) // dircount
            u32(32 * 1024) // maxcount
        }.toByteArray()
        val r = nfs.call(100003, 3, 17, args)
        checkStatus(r, "READDIRPLUS")
        readPostOpAttr(r)
        val nextVerf = r.fixed(8)
        val entries = ArrayList<NfsDirEntry>()
        while (r.bool()) {
            r.u64() // fileid
            val name = r.string()
            val entryCookie = r.u64()
            val attr = readPostOpAttr(r)
            // entryplus3 在属性后还带 post_op_fh3（bool + 可选句柄），漏读会把下一条目的 bool 当成句柄标志导致错位
            if (r.bool()) r.bytes()
            entries += NfsDirEntry(name, entryCookie, attr)
        }
        val eof = r.bool()
        return NfsDirPage(entries, eof, nextVerf)
    }

    /** READDIR：只有名字与 fileid，属性得再逐项 LOOKUP */
    fun readdir(dir: NfsFileHandle, cookie: Long, cookieVerf: ByteArray): NfsDirPage {
        val verf = if (cookieVerf.size == 8) cookieVerf else ByteArray(8)
        val args = XdrWriter().apply {
            bytes(dir.bytes)
            u64(cookie)
            fixed(verf)
            u32(32 * 1024)
        }.toByteArray()
        val r = nfs.call(100003, 3, 5, args)
        checkStatus(r, "READDIR")
        readPostOpAttr(r)
        val nextVerf = r.fixed(8)
        val entries = ArrayList<NfsDirEntry>()
        while (r.bool()) {
            r.u64() // fileid
            val name = r.string()
            val entryCookie = r.u64()
            entries += NfsDirEntry(name, entryCookie, null)
        }
        val eof = r.bool()
        return NfsDirPage(entries, eof, nextVerf)
    }

    /** @return Pair(数据, 是否 EOF) */
    fun read(fh: NfsFileHandle, offset: Long, count: Int): Pair<ByteArray, Boolean> {
        val args = XdrWriter().apply {
            bytes(fh.bytes)
            u64(offset)
            u32(count)
        }.toByteArray()
        val r = nfs.call(100003, 3, 6, args)
        checkStatus(r, "READ")
        readPostOpAttr(r)
        r.u32() // count（与 data 的长度一致，按 data 实际长度取）
        val eof = r.bool()
        val data = r.bytes()
        return data to eof
    }

    /** FSINFO 的 rtmax：单次 READ 能要的最大字节数 */
    fun readMaxSize(fh: NfsFileHandle): Int {
        val args = XdrWriter().apply { bytes(fh.bytes) }.toByteArray()
        val r = nfs.call(100003, 3, 19, args)
        checkStatus(r, "FSINFO")
        readPostOpAttr(r)
        return r.u32()
    }

    @Synchronized
    override fun close() {
        runCatching { nfs.close() }
        runCatching { mountClient?.close() }
        mountClient = null
    }

    private fun checkStatus(r: XdrReader, op: String) {
        val status = r.u32()
        if (status != 0) throw NfsException(status, op)
    }

    /** post_op_attr：bool follows; 如果为 true 跟一份 fattr3 */
    private fun readPostOpAttr(r: XdrReader): NfsAttr? {
        if (!r.bool()) return null
        val type = r.u32()
        val mode = r.u32()
        r.u32() // nlink
        r.u32() // uid
        r.u32() // gid
        val size = r.u64()
        r.u64() // used
        r.u32(); r.u32() // rdev
        r.u64() // fsid
        r.u64() // fileid
        r.u32(); r.u32() // atime
        val mtimeSec = r.u32().toLong() and 0xFFFFFFFFL
        r.u32() // mtime nsec
        r.u32(); r.u32() // ctime
        return NfsAttr(type = type, size = size, mtimeSeconds = mtimeSec, mode = mode)
    }

    companion object {
        const val NFS_DEFAULT_PORT = 2049
        const val ERR_NOENT = 2
        const val ERR_NOTSUPP = 10004
    }
}