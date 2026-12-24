package com.catclaw.music.kt.data.nfs

import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.EOFException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import kotlin.concurrent.thread
import org.junit.After
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test

/**
 * NFSv3 客户端测试：起一套假的 portmapper(UDP) + mountd(TCP) + NFS(TCP) 服务，
 * 把 XDR 编解码、端口发现、挂载、LOOKUP、READDIRPLUS/READDIR 降级、按 rtmax 分块的 READ 全跑一遍。
 */
class NfsClientTest {

    private val payload = ByteArray(70_000) { (it % 239).toByte() }
    private val subPayload = ByteArray(1_234) { 7 }

    private class Call(val xid: Int, val prog: Int, val vers: Int, val proc: Int, val args: XdrReader)

    private class FakeNfsServer {
        val payload: ByteArray
        val subPayload: ByteArray
        var supportReaddirPlus = true

        private val loopback: InetAddress = InetAddress.getByName("127.0.0.1")
        private val udp = DatagramSocket(0, loopback)
        private val mountServer = ServerSocket(0, 50, loopback)
        private val nfsServer = ServerSocket(0, 50, loopback)

        val portmapperPort: Int get() = udp.localPort
        val nfsPort: Int get() = nfsServer.localPort

        constructor(payload: ByteArray, subPayload: ByteArray) {
            this.payload = payload
            this.subPayload = subPayload
        }

        fun start() {
            thread(isDaemon = true, name = "fake-portmap") { udpLoop() }
            thread(isDaemon = true, name = "fake-mountd") { acceptLoop(mountServer) { handleMount(it) } }
            thread(isDaemon = true, name = "fake-nfsd") { acceptLoop(nfsServer) { handleNfs(it) } }
        }

        fun close() {
            runCatching { udp.close() }
            runCatching { mountServer.close() }
            runCatching { nfsServer.close() }
        }

        private fun parseCall(bytes: ByteArray): Call {
            val r = XdrReader(bytes)
            val xid = r.u32()
            r.u32() // mtype
            r.u32() // rpcvers
            val prog = r.u32()
            val vers = r.u32()
            val proc = r.u32()
            r.u32(); r.bytes() // cred
            r.u32(); r.bytes() // verifier
            return Call(xid, prog, vers, proc, r)
        }

        private fun reply(xid: Int, body: ByteArray): ByteArray {
            val w = XdrWriter()
            w.u32(xid)
            w.u32(1) // REPLY
            w.u32(0) // MSG_ACCEPTED
            w.u32(0); w.u32(0) // verifier AUTH_NONE
            w.u32(0) // SUCCESS
            w.raw(body)
            return w.toByteArray()
        }

        private fun udpLoop() {
            val buffer = ByteArray(8192)
            while (!udp.isClosed) {
                val packet = DatagramPacket(buffer, buffer.size)
                try {
                    udp.receive(packet)
                } catch (e: Exception) {
                    return
                }
                val call = parseCall(buffer.copyOfRange(0, packet.length))
                val prog = call.args.u32()
                val vers = call.args.u32()
                call.args.u32() // prot
                call.args.u32() // port
                val port = when {
                    prog == 100005 && vers == 3 -> mountServer.localPort
                    prog == 100003 && vers == 3 -> nfsServer.localPort
                    else -> 0
                }
                val body = XdrWriter().apply { u32(port) }.toByteArray()
                val out = reply(call.xid, body)
                runCatching { udp.send(DatagramPacket(out, out.size, packet.socketAddress)) }
            }
        }

        private fun acceptLoop(server: ServerSocket, handler: (ByteArray) -> ByteArray?) {
            while (!server.isClosed) {
                val socket = try {
                    server.accept()
                } catch (e: Exception) {
                    return
                }
                thread(isDaemon = true) { serve(socket, handler) }
            }
        }

        private fun serve(socket: Socket, handler: (ByteArray) -> ByteArray?) {
            socket.use { s ->
                val input = DataInputStream(s.getInputStream())
                val output = DataOutputStream(s.getOutputStream())
                while (true) {
                    val mark = try {
                        input.readInt()
                    } catch (e: EOFException) {
                        return
                    } catch (e: Exception) {
                        return
                    }
                    val len = mark and 0x7FFFFFFF
                    val req = ByteArray(len)
                    input.readFully(req)
                    val resp = handler(req) ?: return
                    output.writeInt(0x80000000.toInt() or resp.size)
                    output.write(resp)
                    output.flush()
                }
            }
        }

        private fun handleMount(req: ByteArray): ByteArray? {
            val call = parseCall(req)
            val w = XdrWriter()
            when (call.proc) {
                1 -> { // MNT
                    val dir = call.args.string()
                    if (dir == "/music") {
                        w.u32(0)
                        w.bytes(byteArrayOf(0, 0, 0, 1))
                        w.u32(1); w.u32(1) // auth flavors: AUTH_SYS
                    } else {
                        w.u32(13)
                    }
                }
                5 -> { // EXPORT
                    w.bool(true)
                    w.string("/music")
                    w.bool(true); w.string("127.0.0.1")
                    w.bool(false)
                    w.bool(false)
                }
                else -> return null
            }
            return reply(call.xid, w.toByteArray())
        }

        private fun attr(type: Int, size: Long, fileId: Long) {
            // 辅助：往当前 writer 写 fattr3 —— 由于 Kotlin 扩展不能带状态，直接在调用点写
        }

        private fun writeFattr(w: XdrWriter, type: Int, size: Long, fileId: Long) {
            w.u32(type); w.u32(if (type == 2) 0x41ED else 0x81A4); w.u32(1); w.u32(0); w.u32(0)
            w.u64(size); w.u64(size)
            w.u32(0); w.u32(0)
            w.u64(1); w.u64(fileId)
            w.u32(1_700_000_000); w.u32(0)
            w.u32(1_700_000_000); w.u32(0)
            w.u32(1_700_000_000); w.u32(0)
        }

        private fun writePostOpAttr(w: XdrWriter, type: Int, size: Long, fileId: Long) {
            w.bool(true)
            writeFattr(w, type, size, fileId)
        }

        private fun kindOf(id: Int): Pair<Int, Long> = when (id) {
            1 -> 2 to 0L // /music 目录
            2 -> 2 to 0L // 预留
            3 -> 1 to payload.size.toLong() // song.flac
            4 -> 2 to 0L // sub 目录
            5 -> 1 to subPayload.size.toLong() // b.mp3
            else -> 1 to 0L
        }

        private fun fhBytes(id: Int): ByteArray = byteArrayOf(0, 0, 0, id.toByte())

        private fun writeFh(w: XdrWriter, id: Int) = w.bytes(fhBytes(id))

        private fun entriesOf(dirId: Int): List<Triple<Int, String, Long>> = when (dirId) {
            1 -> listOf(
                Triple(3, "song.flac", payload.size.toLong()),
                Triple(4, "sub", 0L),
            )
            4 -> listOf(Triple(5, "b.mp3", subPayload.size.toLong()))
            else -> emptyList()
        }

        private fun handleNfs(req: ByteArray): ByteArray? {
            val call = parseCall(req)
            val w = XdrWriter()
            when (call.proc) {
                1 -> { // GETATTR
                    val id = call.args.bytes().last().toInt() and 0xFF
                    val (type, size) = kindOf(id)
                    w.u32(0)
                    writePostOpAttr(w, type, size, id.toLong())
                }
                3 -> { // LOOKUP
                    val dirId = call.args.bytes().last().toInt() and 0xFF
                    val name = call.args.string()
                    val child = when {
                        dirId == 1 && name == "song.flac" -> 3
                        dirId == 1 && name == "sub" -> 4
                        dirId == 4 && name == "b.mp3" -> 5
                        else -> null
                    }
                    if (child == null) {
                        w.u32(2) // NOENT
                    } else {
                        w.u32(0)
                        writeFh(w, child)
                        val (type, size) = kindOf(child)
                        writePostOpAttr(w, type, size, child.toLong())
                        writePostOpAttr(w, 2, 0L, dirId.toLong())
                    }
                }
                17 -> { // READDIRPLUS
                    if (!supportReaddirPlus) {
                        w.u32(NfsClient.ERR_NOTSUPP)
                    } else {
                        val dirId = call.args.bytes().last().toInt() and 0xFF
                        w.u32(0)
                        writePostOpAttr(w, 2, 0L, dirId.toLong())
                        w.fixed(ByteArray(8))
                        var cookie = 1L
                        for ((id, name, size) in entriesOf(dirId)) {
                            val (type, _) = kindOf(id)
                            w.bool(true)
                            w.u64(id.toLong())
                            w.string(name)
                            w.u64(cookie++)
                            writePostOpAttr(w, type, size, id.toLong())
                            w.bool(true)
                            writeFh(w, id) // post_op_fh3 name_handle
                        }
                        w.bool(false)
                        w.bool(true)
                    }
                }
                5 -> { // READDIR
                    val dirId = call.args.bytes().last().toInt() and 0xFF
                    w.u32(0)
                    writePostOpAttr(w, 2, 0L, dirId.toLong())
                    w.fixed(ByteArray(8))
                    var cookie = 1L
                    for ((id, name, _) in entriesOf(dirId)) {
                        w.bool(true)
                        w.u64(id.toLong())
                        w.string(name)
                        w.u64(cookie++)
                    }
                    w.bool(false)
                    w.bool(true)
                }
                6 -> { // READ
                    val id = call.args.bytes().last().toInt() and 0xFF
                    val offset = call.args.u64()
                    val count = call.args.u32()
                    val source = when (id) {
                        3 -> payload
                        5 -> subPayload
                        else -> ByteArray(0)
                    }
                    val start = offset.coerceAtMost(source.size.toLong()).toInt()
                    val n = minOf(count, source.size - start)
                    val (type, size) = kindOf(id)
                    w.u32(0)
                    writePostOpAttr(w, type, size, id.toLong())
                    w.u32(n)
                    w.bool(start + n >= source.size)
                    w.bytes(source.copyOfRange(start, start + n))
                }
                19 -> { // FSINFO
                    val id = call.args.bytes().last().toInt() and 0xFF
                    w.u32(0)
                    writePostOpAttr(w, 2, 0L, id.toLong())
                    w.u32(16_384) // rtmax
                    w.u32(16_384) // rtpref
                    w.u32(4_096) // rtmult
                    w.u32(16_384); w.u32(16_384); w.u32(4_096)
                    w.u32(8_192) // dtpref
                    w.u64(1L shl 40)
                    w.u32(0); w.u32(0) // time_delta
                    w.u32(0x1B) // properties
                }
                else -> return null
            }
            return reply(call.xid, w.toByteArray())
        }
    }

    private lateinit var server: FakeNfsServer

    @Before
    fun setUp() {
        server = FakeNfsServer(payload, subPayload)
        server.start()
    }

    @After
    fun tearDown() {
        server.close()
    }

    private fun reader() = NfsReader(
        target = NfsTarget(host = "127.0.0.1", port = server.nfsPort, remotePath = "/"),
        timeoutMs = 3_000,
        portmapperPort = server.portmapperPort,
    )

    @Test
    fun `列出导出目录并递归浏览子目录`() {
        val reader = reader()
        try {
            assertEquals("/", reader.root())
            val exports = reader.list("/")
            assertEquals(1, exports.size)
            assertEquals("/music", exports[0].path)
            assertTrue(exports[0].isDirectory)

            val music = reader.list("/music")
            assertEquals(listOf("song.flac", "sub"), music.map { it.name })
            val song = music.first { it.name == "song.flac" }
            assertFalse(song.isDirectory)
            assertEquals(payload.size.toLong(), song.size)
            assertTrue(music.first { it.name == "sub" }.isDirectory)

            val sub = reader.list("/music/sub")
            assertEquals(listOf("b.mp3"), sub.map { it.name })
            assertEquals(subPayload.size.toLong(), sub[0].size)
        } finally {
            reader.close()
        }
    }

    @Test
    fun `按 rtmax 分块读取与后缀区间`() {
        val reader = reader()
        try {
            val buffer = ByteArray(20_000)
            // 单次 20000 字节 > 假服务的 rtmax 16384，客户端必须拆成两次 READ
            val first = reader.read("/music/song.flac", 0, buffer, 20_000)
            assertEquals(20_000, first)
            assertArrayEquals(payload.copyOfRange(0, 20_000), buffer.copyOfRange(0, 20_000))

            val tail = reader.read("/music/song.flac", 60_000, buffer, 20_000)
            assertEquals(payload.size - 60_000, tail)
            assertArrayEquals(payload.copyOfRange(60_000, payload.size), buffer.copyOfRange(0, tail))

            val eof = reader.read("/music/song.flac", payload.size.toLong(), buffer, 100)
            assertEquals(0, eof)

            val sub = ByteArray(2_000)
            val n = reader.read("/music/sub/b.mp3", 0, sub, 2_000)
            assertEquals(subPayload.size, n)
            assertArrayEquals(subPayload, sub.copyOfRange(0, n))
        } finally {
            reader.close()
        }
    }

    @Test
    fun `文件大小查询与不存在返回 -1`() {
        val reader = reader()
        try {
            assertEquals(payload.size.toLong(), reader.fileSize("/music/song.flac"))
            assertEquals(-1L, reader.fileSize("/music/nope.flac"))
            assertEquals(-1L, reader.fileSize("/music"))
        } finally {
            reader.close()
        }
    }

    @Test
    fun `READDIRPLUS 不支持时降级到 READDIR 加逐项 LOOKUP`() {
        server.supportReaddirPlus = false
        val reader = reader()
        try {
            val music = reader.list("/music")
            assertEquals(listOf("song.flac", "sub"), music.map { it.name })
            val song = music.first { it.name == "song.flac" }
            assertFalse(song.isDirectory)
            assertEquals(payload.size.toLong(), song.size)
            assertTrue(music.first { it.name == "sub" }.isDirectory)
        } finally {
            reader.close()
        }
    }

    @Test
    fun `导出的目录不包含目标路径时报错`() {
        val reader = NfsReader(
            target = NfsTarget(host = "127.0.0.1", port = server.nfsPort, remotePath = "/other"),
            timeoutMs = 3_000,
            portmapperPort = server.portmapperPort,
        )
        try {
            val error = runCatching { reader.list("/other") }.exceptionOrNull()
            assertTrue(error != null && error.message!!.contains("导出"))
        } finally {
            reader.close()
        }
    }
}