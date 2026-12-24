package com.catclaw.music.kt.data.live

import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.model.ProtocolType
import com.catclaw.music.kt.data.dlna.DlnaClient
import com.catclaw.music.kt.data.ftp.FtpProbe
import com.catclaw.music.kt.data.ftp.FtpReader
import com.catclaw.music.kt.data.ftp.FtpTarget
import com.catclaw.music.kt.data.nfs.NfsProbe
import com.catclaw.music.kt.data.nfs.NfsReader
import com.catclaw.music.kt.data.nfs.NfsTarget
import com.catclaw.music.kt.data.sftp.SftpProbe
import com.catclaw.music.kt.data.sftp.SftpReader
import com.catclaw.music.kt.data.sftp.SftpTarget
import org.junit.Assume.assumeTrue
import org.junit.Test

/**
 * 用真实服务器验证第三轮四个协议客户端（FTP/SFTP/NFS/DLNA）。
 * 需要设置 CATCLAW_TEST_R3_HOST（如 10.0.0.108）才跑，否则整类跳过。
 */
class Round3LiveTest {

    private val host = System.getenv("CATCLAW_TEST_R3_HOST")
    private val configured get() = !host.isNullOrBlank()

    private fun profile(protocol: ProtocolType, port: Int, user: String = "", pass: String = "") =
        ConnectionProfile(
            name = "live-${protocol.name}",
            protocol = protocol,
            host = host.orEmpty(),
            port = port,
            userName = user,
            password = pass,
            basePath = "",
            useHttps = false,
        )

    private fun verifyReader(
        reader: com.catclaw.music.kt.data.remote.StreamReader,
        rootPath: String,
        expectedName: String,
    ) {
        try {
            val entries = reader.list(rootPath)
            println("${reader.javaClass.simpleName} list($rootPath) => ${entries.map { it.name + if (it.isDirectory) "/" else " (${it.size})" }}")
            val file = entries.first { it.name == expectedName }
            assert(!file.isDirectory && file.size > 10_000_000) { "文件大小不对: $file" }
            assert(reader.fileSize(file.path) == file.size) { "fileSize 不一致" }

            // 分段读：头 64KB + 文件尾部 32KB
            val head = ByteArray(64 * 1024)
            val n1 = reader.read(file.path, 0, head, head.size)
            assert(n1 == head.size) { "头部读取字节数 $n1" }
            assert(head[0] == 'f'.code.toByte() && head[1] == 'L'.code.toByte() && head[2] == 'a'.code.toByte() && head[3] == 'C'.code.toByte()) {
                "不是 FLAC 魔数: ${head.take(4).map { it.toInt() and 0xFF }}"
            }
            val tail = ByteArray(32 * 1024)
            val tailOffset = file.size - tail.size
            val n2 = reader.read(file.path, tailOffset, tail, tail.size)
            assert(n2 == tail.size) { "尾部读取字节数 $n2" }
            // 末尾应有 FLAC 的 Vorbis comment 或至少不是全零
            assert(tail.any { it != 0.toByte() }) { "尾部全零，疑似区间读取错位" }
        } finally {
            runCatching { reader.close() }
        }
    }

    @Test
    fun `真实 FTP 登录 列目录并按区间读取`() {
        assumeTrue("未配置 CATCLAW_TEST_R3_HOST", configured)
        val p = profile(ProtocolType.Ftp, port = 2121, user = "catclaw", pass = "catclaw123")
        println("FtpProbe => ${FtpProbe.test(p)}")
        assert(FtpProbe.test(p).startsWith("ok 3")) { "FtpProbe 失败" }
        verifyReader(
            FtpReader(FtpTarget(host = host.orEmpty(), port = 2121, user = "catclaw", password = "catclaw123")),
            "/",
            "01 - By2 - 爱丫爱丫.flac",
        )
    }

    @Test
    fun `真实 SFTP 登录 列目录并按区间读取`() {
        assumeTrue("未配置 CATCLAW_TEST_R3_HOST", configured)
        val p = profile(ProtocolType.Sftp, port = 22, user = "sftptest", pass = "catclaw123")
        println("SftpProbe => ${SftpProbe.test(p)}")
        assert(SftpProbe.test(p).startsWith("ok ")) { "SftpProbe 失败" }
        val reader = SftpReader(SftpTarget(host = host.orEmpty(), port = 22, user = "sftptest", password = "catclaw123"))
        try {
            val home = reader.root()
            println("sftp root => $home")
            val musicDir = reader.list(home).first { it.name == "Music" }
            verifyReader(reader, musicDir.path, "01 - By2 - 爱丫爱丫.flac")
        } finally {
            runCatching { reader.close() }
        }
    }

    @Test
    fun `真实 NFSv3 发现导出目录 浏览目录并按区间读取`() {
        assumeTrue("未配置 CATCLAW_TEST_R3_HOST", configured)
        val p = profile(ProtocolType.Nfs, port = 2049)
        println("NfsProbe => ${NfsProbe.test(p)}")
        assert(NfsProbe.test(p).startsWith("ok 1")) { "NfsProbe 失败" }
        val reader = NfsReader(NfsTarget(host = host.orEmpty(), port = 2049))
        try {
            val exports = reader.list("/")
            println("nfs exports => ${exports.map { it.path }}")
            assert(exports.size == 1 && exports[0].path == "/opt/jellyfin-test/music") { "导出目录不对: $exports" }
            verifyReader(reader, "/opt/jellyfin-test/music", "01 - By2 - 爱丫爱丫.flac")
        } finally {
            runCatching { reader.close() }
        }
    }

    @Test
    fun `真实 DLNA 组播发现 minidlna 并解析曲目`() {
        assumeTrue("未配置 CATCLAW_TEST_R3_HOST", configured)
        val p = profile(ProtocolType.Dlna, port = 1900)
        // 开发机到 LXC 之间可能不转发组播；设了 CATCLAW_TEST_R3_DLNA_LOCATION 就直接用该 description.xml 地址，
        // 跳过 SSDP 只验证描述解析 + SOAP Browse + DIDL 解析（SSDP 本身由模拟器端到端验证）
        val location = System.getenv("CATCLAW_TEST_R3_DLNA_LOCATION")
        val client = if (location.isNullOrBlank()) DlnaClient(p) else DlnaClient(p, locationFinder = { listOf(location) })
        val ping = client.ping()
        println("Dlna ping => ok=${ping.ok} version=${ping.version} message=${ping.message}")
        assert(ping.ok) { "DLNA 发现失败: ${ping.message}" }
        assert(ping.version == "CatClaw DLNA") { "友好名称不对: ${ping.version}" }
        val tracks = client.allTracks()
        tracks.forEach { println("  ${it.remoteId} | ${it.title} | ${it.artist} | ${it.album} | ${it.durationSeconds}s | ${it.sizeBytes}B | ${it.bitrateKbps}kbps") }
        assert(tracks.size == 3) { "应导入 3 首，实际 ${tracks.size}" }
        assert(tracks.all { it.streamUrl.startsWith("http://") && it.streamUrl.endsWith(".flac") }) { "res 地址不对" }
    }
}