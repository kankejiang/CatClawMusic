package com.catclaw.music.kt.data.remote

import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.model.ProtocolType
import java.io.IOException
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * Plex 客户端测试：token 两条来源（账号密码换 token / 直接填 token）、
 * `?type=10` 直取曲目与「艺人 → 专辑 → 曲目」兜底、流与封面地址带 X-Plex-Token。
 */
class PlexClientTest {

    private class FakePlex(
        val handler: (method: String, url: String, headers: Map<String, String>, body: String?) -> HttpResult?,
    ) : HttpFetcher {
        val calls = ArrayList<Triple<String, String, Map<String, String>>>()
        var lastBody: String? = null
        override fun call(method: String, url: String, headers: Map<String, String>, body: String?): HttpResult {
            calls += Triple(method, url, headers)
            lastBody = body
            return handler(method, url, headers, body) ?: HttpResult(404, null, "")
        }
    }

    private fun profile(user: String = "alice", pass: String = "secret") = ConnectionProfile(
        name = "plex",
        protocol = ProtocolType.Plex,
        host = "plex.example.com",
        port = 32400,
        userName = user,
        password = pass,
    )

    private val identityJson = """{"MediaContainer":{"size":0,"claimed":true,"machineIdentifier":"abc123","version":"1.41.3.9314"}}"""
    private val sectionsJson = """{"MediaContainer":{"size":2,"Directory":[
        {"key":"1","type":"artist","title":"Music","language":"en"},
        {"key":"2","type":"movie","title":"Movies"}]}}"""
    private val signInJson = """{"user":{"id":1,"username":"alice","authToken":"plex-tok-1"}}"""

    private fun trackJson(
        ratingKey: String,
        title: String,
        duration: Long = 264000,
        partKey: String = "/library/parts/900/1700000000/file.flac",
        size: Long = 10485760,
        bitrate: Int = 320,
    ) = """{"type":"track","ratingKey":"$ratingKey","key":"/library/metadata/$ratingKey",
        "parentRatingKey":"alb-$ratingKey","grandparentRatingKey":"art-$ratingKey",
        "title":"$title","grandparentTitle":"Fleetwood Mac","parentTitle":"Rumours",
        "duration":$duration,"parentThumb":"/library/metadata/alb-$ratingKey/thumb/1700000000",
        "Media":[{"id":1,"bitrate":$bitrate,"container":"flac","Part":[{"id":9,"key":"$partKey","size":$size,"duration":$duration}]}]}"""

    @Test
    fun `用户名留空时密码栏就是 X-Plex-Token，不走 plex tv`() {
        val cloud = FakePlex { _, _, _, _ -> HttpResult(500, null, "should not be called") }
        val client = PlexClient(profile(user = "", pass = "pasted-token"), FakePlex { _, _, _, _ -> null }, cloud)
        assertEquals("pasted-token", client.resolveToken())
        assertTrue(cloud.calls.isEmpty())
    }

    @Test
    fun `账号密码去 plex tv 换 authToken 并带 Plex 客户端头`() {
        val cloud = FakePlex { method, url, _, _ ->
            if (method == "POST" && url == "https://plex.tv/users/sign_in.json") HttpResult(201, null, signInJson) else null
        }
        val client = PlexClient(profile(), FakePlex { _, _, _, _ -> null }, cloud)
        assertEquals("plex-tok-1", client.resolveToken())
        val call = cloud.calls.single()
        assertEquals("POST", call.first)
        assertEquals("application/x-www-form-urlencoded", call.third["Content-Type"])
        assertTrue(call.third["X-Plex-Client-Identifier"].orEmpty().isNotBlank())
        assertTrue(call.third["X-Plex-Product"].orEmpty().isNotBlank())
        assertEquals("user[login]=alice&user[password]=secret", cloud.lastBody)
        // 第二次取 token 命中缓存，不再打 plex.tv
        assertEquals("plex-tok-1", client.resolveToken())
        assertEquals(1, cloud.calls.size)
    }

    @Test
    fun `plex tv 登录 401 抛带提示的 IOException`() {
        val cloud = FakePlex { _, _, _, _ -> HttpResult(401, null, "Unauthorized") }
        val client = PlexClient(profile(), FakePlex { _, _, _, _ -> null }, cloud)
        val e = assertThrows(IOException::class.java) { client.resolveToken() }
        assertTrue(e.message!!, e.message!!.contains("账号或密码不正确"))
        assertTrue(e.message!!, e.message!!.contains("X-Plex-Token"))
    }

    @Test
    fun `ping 先读 identity 再用 token 校验 sections`() {
        val server = FakePlex { _, url, headers, _ ->
            when {
                url == "http://plex.example.com:32400/identity" -> HttpResult(200, null, identityJson)
                url == "http://plex.example.com:32400/library/sections" -> {
                    if (headers["X-Plex-Token"] == "plex-tok-1") HttpResult(200, null, sectionsJson) else HttpResult(401, null, "")
                }
                url == "https://plex.tv/users/sign_in.json" -> HttpResult(201, null, signInJson)
                else -> null
            }
        }
        val client = PlexClient(profile(user = "", pass = "plex-tok-1"), server, server)
        val ping = client.ping()
        assertTrue(ping.message, ping.ok)
        assertEquals("Plex 1.41.3.9314", ping.version)
        // 服务器请求都带 Accept: application/json（否则 Plex 回 XML）
        val sectionsCall = server.calls.first { it.second.endsWith("/library/sections") }
        assertEquals("application/json", sectionsCall.third["Accept"])
        assertEquals("plex-tok-1", sectionsCall.third["X-Plex-Token"])
    }

    @Test
    fun `ping 遇到 401 提示 token 无效`() {
        val server = FakePlex { _, url, _, _ ->
            when {
                url.endsWith("/identity") -> HttpResult(200, null, identityJson)
                else -> HttpResult(401, null, "")
            }
        }
        val ping = PlexClient(profile(user = "", pass = "bad"), server, server).ping()
        assertFalse(ping.ok)
        assertTrue(ping.message, ping.message.contains("X-Plex-Token"))
    }

    @Test
    fun `musicSections 只留 artist 类型的分区`() {
        val server = FakePlex { _, url, _, _ ->
            if (url.endsWith("/library/sections")) HttpResult(200, null, sectionsJson) else null
        }
        val sections = PlexClient(profile(user = "", pass = "t"), server, server).musicSections("t")
        assertEquals(1, sections.size)
        assertEquals("1", sections[0].key)
        assertEquals("Music", sections[0].title)
    }

    @Test
    fun `type=10 直取曲目并解析流与封面地址`() {
        val page0 = """{"MediaContainer":{"size":2,"totalSize":2,"Metadata":[
            ${trackJson("101", "The Chain")},
            ${trackJson("102", "Dreams", duration = 257000, partKey = "/library/parts/901/1700/second%20song.mp3", size = 5000, bitrate = 192)}
        ]}}"""
        val server = FakePlex { _, url, headers, _ ->
            when {
                url.startsWith("http://plex.example.com:32400/library/sections/1/all?type=10") && headers["X-Plex-Token"] == "tok" ->
                    HttpResult(200, null, page0)
                else -> null
            }
        }
        val client = PlexClient(profile(user = "", pass = "tok"), server, server)
        val tracks = client.allTracks("1", "tok")
        assertEquals(2, tracks.size)
        val first = tracks[0]
        assertEquals("101", first.remoteId)
        assertEquals("The Chain", first.title)
        assertEquals("Fleetwood Mac", first.artist)
        assertEquals("Rumours", first.album)
        assertEquals(264, first.durationSeconds)
        assertEquals(10_485_760L, first.sizeBytes)
        assertEquals(320, first.bitrateKbps)
        assertEquals("http://plex.example.com:32400/library/parts/900/1700000000/file.flac?X-Plex-Token=tok", first.streamUrl)
        assertTrue(first.coverArtUrl!!, first.coverArtUrl!!.startsWith("http://plex.example.com:32400/library/metadata/alb-101/thumb/1700000000?X-Plex-Token=tok"))

        val second = tracks[1]
        assertEquals(257, second.durationSeconds)
        assertEquals(5000L, second.sizeBytes)
        assertEquals(192, second.bitrateKbps)
        assertTrue(second.streamUrl, second.streamUrl.contains("/library/parts/901/1700/second%20song.mp3?X-Plex-Token=tok"))

        val all = server.calls.single()
        assertTrue(all.second, all.second.contains("X-Plex-Container-Start=0"))
        assertTrue(all.second, all.second.contains("X-Plex-Container-Size=200"))
        assertEquals("application/json", all.third["Accept"])
    }

    @Test
    fun `type=10 翻页直到不满一页`() {
        val total = 203
        val server = FakePlex { _, url, _, _ ->
            if (!url.contains("/library/sections/1/all?type=10")) return@FakePlex null
            val start = Regex("X-Plex-Container-Start=(\\d+)").find(url)!!.groupValues[1].toInt()
            val limit = Regex("X-Plex-Container-Size=(\\d+)").find(url)!!.groupValues[1].toInt()
            val to = minOf(start + limit, total)
            val items = (start until to).joinToString(",") { trackJson("t$it", "Song $it") }
            HttpResult(200, null, """{"MediaContainer":{"size":${to - start},"totalSize":$total,"Metadata":[$items]}}""")
        }
        val tracks = PlexClient(profile(user = "", pass = "tok"), server, server).allTracks("1", "tok")
        assertEquals(total, tracks.size)
    }

    @Test
    fun `type=10 只回了艺人目录时走 艺人到专辑到曲目 兜底`() {
        val artists = """{"MediaContainer":{"size":1,"totalSize":1,"Directory":[{"key":"/library/metadata/10/children","type":"artist","title":"Fleetwood Mac","ratingKey":"10"}]}}"""
        val albums = """{"MediaContainer":{"size":1,"totalSize":1,"Metadata":[{"key":"/library/metadata/20/children","type":"album","title":"Rumours","ratingKey":"20"}]}}"""
        val tracksJson = """{"MediaContainer":{"size":1,"totalSize":1,"Metadata":[${trackJson("301", "Go Your Own Way")}]}}"""
        val server = FakePlex { _, url, _, _ ->
            when {
                url.contains("/library/sections/1/all?type=10") -> HttpResult(200, null, artists)
                url.endsWith("/library/sections/1/all?X-Plex-Container-Start=0&X-Plex-Container-Size=200") -> HttpResult(200, null, artists)
                url.endsWith("/library/metadata/10/children") -> HttpResult(200, null, albums)
                url.endsWith("/library/metadata/20/children") -> HttpResult(200, null, tracksJson)
                else -> null
            }
        }
        val tracks = PlexClient(profile(user = "", pass = "tok"), server, server).allTracks("1", "tok")
        assertEquals(1, tracks.size)
        assertEquals("Go Your Own Way", tracks[0].title)
        assertEquals("http://plex.example.com:32400/library/parts/900/1700000000/file.flac?X-Plex-Token=tok", tracks[0].streamUrl)
    }

    @Test
    fun `baseUrl 参与地址拼接且 HTTPS 用 https`() {
        val server = FakePlex { _, url, _, _ ->
            if (url.startsWith("https://plex.example.com:32400/identity")) HttpResult(200, null, identityJson) else null
        }
        val client = PlexClient(profile(user = "", pass = "t").copy(useHttps = true), server, server)
        assertEquals("abc123", client.identity().machineIdentifier)
    }
}