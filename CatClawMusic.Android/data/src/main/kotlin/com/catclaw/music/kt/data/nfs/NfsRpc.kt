package com.catclaw.music.kt.data.nfs

import java.io.ByteArrayOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetSocketAddress
import java.net.Socket
import java.net.SocketTimeoutException
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.concurrent.atomic.AtomicInteger

/** XDR 序列化（RFC 4506）：大端 4 字节对齐，全部走 ByteBuffer 省得手拼移位 */
internal class XdrWriter {
    private var buf = ByteBuffer.allocate(256).order(ByteOrder.BIG_ENDIAN)

    private fun ensure(extra: Int) {
        if (buf.remaining() >= extra) return
        val grown = ByteBuffer.allocate((buf.position() + extra).coerceAtLeast(buf.capacity() * 2)).order(ByteOrder.BIG_ENDIAN)
        buf.flip()
        grown.put(buf)
        buf = grown
    }

    fun u32(value: Int) {
        ensure(4); buf.putInt(value)
    }

    fun u64(value: Long) {
        ensure(8); buf.putLong(value)
    }

    fun bool(value: Boolean) = u32(if (value) 1 else 0)

    fun raw(bytes: ByteArray) {
        ensure(bytes.size); buf.put(bytes)
    }

    fun pad() {
        while (buf.position() % 4 != 0) {
            ensure(1); buf.put(0)
        }
    }

    /** 变长 opaque / string：长度 + 内容 + 对齐填充 */
    fun bytes(value: ByteArray) {
        u32(value.size)
        raw(value)
        pad()
    }

    fun string(value: String) = bytes(value.toByteArray(Charsets.UTF_8))

    /** 定长 opaque：内容 + 对齐填充 */
    fun fixed(value: ByteArray) {
        raw(value)
        pad()
    }

    fun toByteArray(): ByteArray = buf.array().copyOf(buf.position())
}

internal class XdrReader(private val data: ByteArray, var pos: Int = 0) {
    private val buf = ByteBuffer.wrap(data).order(ByteOrder.BIG_ENDIAN)

    private fun need(n: Int) {
        if (n < 0 || pos + n > data.size) throw IOException("RPC 响应被截断（需要 $n 字节，剩 ${data.size - pos}）")
    }

    fun u32(): Int {
        need(4); val v = buf.getInt(pos); pos += 4; return v
    }

    fun u64(): Long {
        need(8); val v = buf.getLong(pos); pos += 8; return v
    }

    fun bool(): Boolean = u32() != 0

    fun fixed(n: Int): ByteArray {
        need(n)
        val out = data.copyOfRange(pos, pos + n)
        pos += n
        val pad = (4 - (n % 4)) % 4
        if (pos + pad <= data.size) pos += pad
        return out
    }

    fun bytes(): ByteArray {
        val len = u32()
        if (len < 0 || len > data.size) throw IOException("RPC 长度字段非法：$len")
        return fixed(len)
    }

    fun string(): String = String(bytes(), Charsets.UTF_8)

    fun skip(n: Int) {
        need(n); pos += n
    }

    fun remaining(): Int = data.size - pos
}

/** 一次 ONC RPC v2 调用的报文编解码 */
internal object OncRpc {
    private val nextXid = AtomicInteger((System.currentTimeMillis() and 0x7FFFFFFF).toInt())

    fun newXid(): Int = nextXid.incrementAndGet() and 0x7FFFFFFF

    /**
     * 组 CALL 报文。凭据固定 AUTH_UNIX（uid=0/gid=0）—— NAS 的只读导出通常对匿名/管理员都放行，
     * 而 NFS 本身没有用户名密码可填。
     */
    fun buildCall(xid: Int, prog: Int, vers: Int, proc: Int, args: ByteArray): ByteArray {
        val w = XdrWriter()
        w.u32(xid)
        w.u32(0) // CALL
        w.u32(2) // RPC version
        w.u32(prog)
        w.u32(vers)
        w.u32(proc)
        // credential: AUTH_UNIX (flavor = 1)
        val body = XdrWriter().apply {
            u32(0) // stamp
            string("catclaw")
            u32(0) // uid
            u32(0) // gid
            u32(1)
            u32(0) // auxiliary gids: [0]
        }.toByteArray()
        w.u32(1) // AUTH_UNIX
        w.bytes(body)
        // verifier: AUTH_NONE
        w.u32(0)
        w.u32(0)
        w.raw(args)
        return w.toByteArray()
    }

    /** 解 REPLY 头，返回指向结果区开头的 reader；RPC 层错误直接抛 IOException */
    fun parseReply(reply: ByteArray, expectedXid: Int): XdrReader {
        val r = XdrReader(reply)
        val xid = r.u32()
        if (xid != expectedXid) throw IOException("RPC 响应 xid 不匹配（$xid != $expectedXid）")
        val mtype = r.u32()
        if (mtype != 1) throw IOException("RPC 响应类型不是 REPLY（$mtype）")
        val replyStat = r.u32()
        if (replyStat != 0) {
            val reject = runCatching { r.u32() }.getOrDefault(-1)
            throw IOException("RPC 调用被拒绝（reject_stat=$reject）")
        }
        // verifier: flavor + opaque
        r.u32()
        r.bytes()
        val acceptStat = r.u32()
        when (acceptStat) {
            0 -> return r
            1 -> throw IOException("RPC 程序不可用（PROG_UNAVAIL）")
            2 -> {
                val low = r.u32(); val high = r.u32()
                throw IOException("RPC 版本不匹配（期望 $low..$high）")
            }
            3 -> throw IOException("RPC 过程不可用（PROC_UNAVAIL）")
            4 -> throw IOException("RPC 参数错误（GARBAGE_ARGS）")
            else -> throw IOException("RPC 服务端系统错误（accept_stat=$acceptStat）")
        }
    }
}

/**
 * 带重连的 ONC RPC over TCP 客户端（单连接、同步串行）。
 * TCP 上的 RPC 记录带 4 字节 record marking 头（最高位 = 最后分片，低 31 位 = 长度）。
 */
internal class RpcTcpClient(
    private val host: String,
    private val port: Int,
    private val timeoutMs: Int = 15_000,
) : AutoCloseable {

    private var socket: Socket? = null
    private var input: DataInputStream? = null
    private var output: DataOutputStream? = null

    private fun connect() {
        val s = Socket()
        s.connect(InetSocketAddress(host, port), timeoutMs)
        s.soTimeout = timeoutMs
        s.tcpNoDelay = true
        socket = s
        input = DataInputStream(s.getInputStream().buffered())
        output = DataOutputStream(s.getOutputStream().buffered())
    }

    @Synchronized
    fun call(prog: Int, vers: Int, proc: Int, args: ByteArray = ByteArray(0)): XdrReader {
        val xid = OncRpc.newXid()
        val request = OncRpc.buildCall(xid, prog, vers, proc, args)
        val response = try {
            roundTrip(request)
        } catch (first: IOException) {
            reset()
            try {
                roundTrip(request)
            } catch (second: IOException) {
                reset()
                throw second
            }
        }
        return OncRpc.parseReply(response, xid)
    }

    private fun roundTrip(request: ByteArray): ByteArray {
        if (socket?.isConnected != true || socket?.isClosed == true) connect()
        val out = output!!
        val inp = input!!
        val header = (0x80000000.toInt()) or request.size
        out.writeInt(header)
        out.write(request)
        out.flush()

        val chunks = ByteArrayOutputStream(request.size + 64)
        while (true) {
            val mark = inp.readIntOrThrow()
            val last = (mark and 0x80000000.toInt()) != 0
            val len = mark and 0x7FFFFFFF
            if (len < 0 || len > MAX_RECORD) throw IOException("RPC 记录长度非法：$len")
            val chunk = ByteArray(len)
            inp.readFully(chunk)
            chunks.write(chunk)
            if (last) break
        }
        return chunks.toByteArray()
    }

    private fun DataInputStream.readIntOrThrow(): Int {
        val b0 = read()
        if (b0 < 0) throw IOException("RPC 连接已关闭")
        val b1 = read(); val b2 = read(); val b3 = read()
        if (b1 < 0 || b2 < 0 || b3 < 0) throw IOException("RPC 响应截断")
        return (b0 shl 24) or (b1 shl 16) or (b2 shl 8) or b3
    }

    private fun reset() {
        runCatching { input?.close() }
        runCatching { output?.close() }
        runCatching { socket?.close() }
        socket = null
        input = null
        output = null
    }

    @Synchronized
    override fun close() = reset()

    private companion object {
        const val MAX_RECORD = 8 * 1024 * 1024
    }
}

/** 一次性的 UDP RPC 调用（portmapper 通常只认 UDP，偶尔才开 TCP） */
internal object RpcUdp {
    fun call(host: String, port: Int, prog: Int, vers: Int, proc: Int, args: ByteArray = ByteArray(0), timeoutMs: Int = 3_000): XdrReader {
        val xid = OncRpc.newXid()
        val request = OncRpc.buildCall(xid, prog, vers, proc, args)
        DatagramSocket().use { socket ->
            socket.soTimeout = timeoutMs
            val address = InetSocketAddress(host, port)
            socket.send(DatagramPacket(request, request.size, address))
            val buffer = ByteArray(65_535)
            val packet = DatagramPacket(buffer, buffer.size)
            val deadline = System.currentTimeMillis() + timeoutMs
            while (true) {
                val left = (deadline - System.currentTimeMillis()).toInt()
                if (left <= 0) throw SocketTimeoutException("RPC(UDP) 等待响应超时")
                socket.soTimeout = left
                try {
                    socket.receive(packet)
                } catch (e: SocketTimeoutException) {
                    throw SocketTimeoutException("RPC(UDP) 等待响应超时")
                }
                val reply = buffer.copyOfRange(0, packet.length)
                // 可能有别的迟到包：xid 对不上就继续等
                val replyXid = runCatching { XdrReader(reply).u32() }.getOrDefault(-1)
                if (replyXid == xid) return OncRpc.parseReply(reply, xid)
            }
        }
    }
}