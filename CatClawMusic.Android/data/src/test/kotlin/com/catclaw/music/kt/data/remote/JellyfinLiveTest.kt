package com.catclaw.music.kt.data.remote

import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.model.ProtocolType
import org.junit.Assume.assumeTrue
import org.junit.Test

/**
 * 用**真实 Jellyfin** 验证 Emby/Jellyfin 客户端。
 *
 * 和 [SubsonicLiveTest] 同样的道理：假 JSON 只能证明解析对，连不上时究竟是域名、明文 HTTP、
 * 认证头、路径前缀还是播放地址的问题，只能对着真服务器跑一次才分得清。
 * 环境不满足（没设 CATCLAW_TEST_JF_*）时整体跳过。
 */
class JellyfinLiveTest {

    private val host = System.getenv("CATCLAW_TEST_JF_HOST")
    private val port = System.getenv("CATCLAW_TEST_JF_PORT")?.toIntOrNull() ?: 8096
    private val user = System.getenv("CATCLAW_TEST_JF_USER")
    private val pass = System.getenv("CATCLAW_TEST_JF_PASS")

    private val configured get() = !host.isNullOrBlank() && !user.isNullOrBlank()

    private fun profile(
        protocol: ProtocolType = ProtocolType.Jellyfin,
        basePath: String = "",
    ) = ConnectionProfile(
        name = "live-jf",
        protocol = protocol,
        host = host.orEmpty(),
        port = port,
        userName = user.orEmpty(),
        password = pass.orEmpty(),
        basePath = basePath,
        useHttps = false,
    )

    @Test
    fun `真实 Jellyfin ping 通过并报出产品名与版本`() {
        assumeTrue("未配置 Jellyfin 测试凭据，跳过", configured)
        val ping = EmbyClient(profile()).ping()
        println("ping => ok=${ping.ok} version=${ping.version} message=${ping.message}")
        assert(ping.ok) { "ping 失败: ${ping.message}" }
        assert(ping.version.contains("Jellyfin")) { "版本里没认出 Jellyfin: ${ping.version}" }
    }

    @Test
    fun `真实 Jellyfin 曲目字段完整且流与封面地址能直接取到`() {
        assumeTrue("未配置 Jellyfin 测试凭据，跳过", configured)
        val client = EmbyClient(profile())
        val session = client.authenticate()
        val tracks = client.allTracks(session)
        println("tracks=${tracks.size}")
        tracks.forEach { println("  ${it.title} | ${it.artist} | ${it.album} | ${it.durationSeconds}s | ${it.sizeBytes}B | ${it.bitrateKbps}kbps") }
        assumeTrue("这个库没有曲目，跳过后续断言", tracks.isNotEmpty())
        val t = tracks.first()
        assert(t.title.isNotBlank() && t.remoteId.isNotBlank()) { "标题或 id 为空: $t" }
        assert(t.durationSeconds > 60) { "时长不对: ${t.durationSeconds}" }
        assert(t.sizeBytes > 1_000_000) { "文件大小没解析出来: ${t.sizeBytes}" }
        assert(t.bitrateKbps > 0) { "码率没解析出来: ${t.bitrateKbps}" }

        val stream = UrlHttpFetcher.call("GET", t.streamUrl, mapOf("Range" to "bytes=0-1023"), null)
        println("stream => HTTP ${stream.status}")
        assert(stream.status in 200..299) { "流地址取不到: HTTP ${stream.status}" }

        val coverUrl = t.coverArtUrl
        assert(!coverUrl.isNullOrBlank()) { "封面地址为空" }
        val cover = UrlHttpFetcher.call("GET", coverUrl.orEmpty(), emptyMap(), null)
        println("cover => HTTP ${cover.status} len=${cover.body.length}")
        assert(cover.status in 200..299) { "封面地址取不到: HTTP ${cover.status}" }
    }

    @Test
    fun `basePath 误填 emby 也能回落到根路径`() {
        assumeTrue("未配置 Jellyfin 测试凭据，跳过", configured)
        val ping = EmbyClient(profile(basePath = "/emby")).ping()
        println("ping(basePath=/emby) => ok=${ping.ok} ${ping.message}")
        assert(ping.ok) { "basePath 误填时失败: ${ping.message}" }
    }

    @Test
    fun `密码错误时提示用户名或密码不正确`() {
        assumeTrue("未配置 Jellyfin 测试凭据，跳过", configured)
        val bad = profile().copy(password = "definitely-wrong-password")
        val ping = EmbyClient(bad).ping()
        println("ping(bad pw) => ok=${ping.ok} message=${ping.message}")
        assert(!ping.ok)
        assert(ping.message.contains("密码")) { "错误提示不清楚: ${ping.message}" }
    }
}