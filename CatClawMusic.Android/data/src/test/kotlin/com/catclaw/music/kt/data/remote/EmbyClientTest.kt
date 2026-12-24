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
 * Emby / Jellyfin 客户端测试：前缀探测、登录报文、翻页、曲目解析、流/封面地址形状。
 * JSON 形态取自 Emby 4.8 / Jellyfin 10.9 的 `System/Info/Public`、`Users/AuthenticateByName`、
 * `Users/{id}/Items?IncludeItemTypes=Audio` 真实响应字段名。
 */
class EmbyClientTest {

    private class FakeServer(
        val routes: (method: String, url: String, headers: Map<String, String>, body: String?) -> HttpResult,
    ) : HttpFetcher {
        val calls = ArrayList<Triple<String, String, Map<String, String>>>()
        override fun call(method: String, url: String, headers: Map<String, String>, body: String?): HttpResult {
            calls += Triple(method, url, headers)
            lastBody = body
            return routes(method, url, headers, body)
        }
        var lastBody: String? = null
    }

    private fun embyProfile(basePath: String = "") = ConnectionProfile(
        name = "emby",
        protocol = ProtocolType.Emby,
        host = "media.example.com",
        port = 8096,
        userName = "alice",
        password = "p@ss\"word",
        basePath = basePath,
    )

    private fun jellyfinProfile() = embyProfile().copy(protocol = ProtocolType.Jellyfin)

    private val publicInfoJson =
        """{"ServerName":"NAS","Version":"10.9.11","ProductName":"Jellyfin Server","Id":"srv-1"}"""
    private val authJson = """{"User":{"Id":"user-1","Name":"alice"},"AccessToken":"tok-123","ServerId":"srv-1"}"""

    @Test
    fun `Emby 优先探 emby 前缀并把它拼进后续地址`() {
        val server = FakeServer { _, url, _, _ ->
            when {
                url == "http://media.example.com:8096/emby/System/Info/Public" -> HttpResult(200, null, publicInfoJson)
                else -> HttpResult(404, null, "")
            }
        }
        val client = EmbyClient(embyProfile(), server)
        assertEquals("http://media.example.com:8096/emby", client.apiRoot())
        assertTrue(client.streamUrl("item-1", "tok").startsWith("http://media.example.com:8096/emby/Audio/item-1/stream?"))
        // 已缓存前缀，不会为 streamUrl 再探一次
        assertEquals(1, server.calls.size)
    }

    @Test
    fun `Emby 的 emby 前缀 404 时回落到根路径`() {
        val server = FakeServer { _, url, _, _ ->
            when {
                url == "http://media.example.com:8096/System/Info/Public" -> HttpResult(200, null, publicInfoJson)
                else -> HttpResult(404, null, "")
            }
        }
        val client = EmbyClient(embyProfile(), server)
        assertEquals("http://media.example.com:8096", client.apiRoot())
        assertEquals(2, server.calls.size)
    }

    @Test
    fun `Jellyfin 优先根路径`() {
        val server = FakeServer { _, url, _, _ ->
            when (url) {
                "http://media.example.com:8096/System/Info/Public" -> HttpResult(200, null, publicInfoJson)
                else -> HttpResult(404, null, "")
            }
        }
        val client = EmbyClient(jellyfinProfile(), server)
        assertEquals("http://media.example.com:8096", client.apiRoot())
    }

    @Test
    fun `BasePath 误填 emby 不会拼出 emby emby`() {
        val server = FakeServer { _, url, _, _ ->
            when (url) {
                "http://media.example.com:8096/emby/System/Info/Public" -> HttpResult(200, null, publicInfoJson)
                else -> HttpResult(404, null, "")
            }
        }
        val client = EmbyClient(embyProfile(basePath = "/emby"), server)
        assertEquals("http://media.example.com:8096/emby", client.apiRoot())
        assertEquals("http://media.example.com:8096/emby", client.apiRoot())
    }

    @Test
    fun `BasePath 子路径参与拼接`() {
        val server = FakeServer { _, url, _, _ ->
            when (url) {
                "http://media.example.com:8096/music/emby/System/Info/Public" -> HttpResult(200, null, publicInfoJson)
                else -> HttpResult(404, null, "")
            }
        }
        val client = EmbyClient(jellyfinProfile().copy(basePath = "/music"), server)
        assertEquals("http://media.example.com:8096/music/emby", client.apiRoot())
    }

    @Test
    fun `登录是 POST AuthenticateByName 带 MediaBrowser 授权头与 JSON 报文`() {
        val server = FakeServer { method, url, _, _ ->
            when {
                url.endsWith("/System/Info/Public") -> HttpResult(200, null, publicInfoJson)
                method == "POST" && url.endsWith("/Users/AuthenticateByName") -> HttpResult(200, null, authJson)
                else -> HttpResult(404, null, "")
            }
        }
        val client = EmbyClient(jellyfinProfile(), server)
        val session = client.authenticate()
        assertEquals("tok-123", session.token)
        assertEquals("user-1", session.userId)
        assertEquals("NAS", session.serverName)
        assertEquals("10.9.11", session.version)

        val call = server.calls.last()
        assertEquals("POST", call.first)
        assertEquals("http://media.example.com:8096/Users/AuthenticateByName", call.second)
        val auth = call.third["Authorization"].orEmpty()
        assertTrue(auth, auth.startsWith("MediaBrowser "))
        assertTrue(auth, auth.contains("Client=\"CatClawMusic\""))
        assertTrue(auth, auth.contains("Device=\"Android\""))
        assertTrue(auth, auth.contains("DeviceId=\"catclawmusic-android\""))
        assertTrue(auth, auth.contains("Version=\"1.0.0\""))
        assertFalse("登录前不该带 Token", auth.contains("Token="))
        assertEquals("application/json", call.third["Content-Type"])
        // 密码里的引号必须被 JSON 转义，不能把报文拼坏
        assertEquals("""{"Username":"alice","Pw":"p@ss\"word"}""", server.lastBody)
    }

    @Test
    fun `ping 成功带产品名与版本`() {
        val server = FakeServer { _, url, _, _ ->
            when {
                url.endsWith("/System/Info/Public") -> HttpResult(200, null, publicInfoJson)
                url.endsWith("/Users/AuthenticateByName") -> HttpResult(200, null, authJson)
                else -> HttpResult(404, null, "")
            }
        }
        val ping = EmbyClient(jellyfinProfile(), server).ping()
        assertTrue(ping.message, ping.ok)
        assertEquals("Jellyfin Server 10.9.11", ping.version)
    }

    @Test
    fun `ping 遇到 401 报用户名或密码不正确`() {
        val server = FakeServer { _, url, _, _ ->
            when {
                url.endsWith("/System/Info/Public") -> HttpResult(200, null, publicInfoJson)
                else -> HttpResult(401, null, """{"Message":"Invalid username or password"}""")
            }
        }
        val ping = EmbyClient(jellyfinProfile(), server).ping()
        assertFalse(ping.ok)
        assertTrue(ping.message, ping.message.contains("用户名或密码不正确"))
    }

    @Test
    fun `不是 Emby 的地址 ping 报不是响应`() {
        val server = FakeServer { _, _, _, _ -> HttpResult(200, null, "<html>hello</html>") }
        val ping = EmbyClient(embyProfile(), server).ping()
        assertFalse(ping.ok)
        assertTrue(ping.message, ping.message.contains("不是 Emby/Jellyfin 响应"))
    }

    @Test
    fun `网络不通时 ping 不抛而是报 unreachable`() {
        val client = EmbyClient(
            embyProfile(),
            object : HttpFetcher {
                override fun call(method: String, url: String, headers: Map<String, String>, body: String?): HttpResult =
                    throw IOException("connect failed")
            },
        )
        val ping = client.ping()
        assertFalse(ping.ok)
        assertEquals("connect failed", ping.message)
    }

    private fun itemsJson(start: Int, limit: Int, total: Int): String {
        val items = ArrayList<String>()
        val from = start
        val to = minOf(start + limit, total)
        for (i in from until to) {
            items += if (i == 0) {
                """{"Name":"The Chain","Id":"item-$i","AlbumId":"alb-1","Album":"Rumours",
                    "Artists":["Fleetwood Mac","Lindsey Buckingham"],"RunTimeTicks":2640000000,
                    "MediaSources":[{"Id":"item-$i","Size":10485760,"BitRate":320000}]}"""
            } else {
                """{"Name":"Track $i","Id":"item-$i","AlbumId":"alb-1","Album":"Rumours",
                    "AlbumArtist":"Fleetwood Mac","RunTimeTicks":1620000000}"""
            }
        }
        return """{"Items":[${items.joinToString(",")}],"TotalRecordCount":$total,"StartIndex":$start}"""
    }

    @Test
    fun `allTracks 翻页拉全并解析曲目字段与带 api_key 的地址`() {
        val total = 203
        val segment = 200
        val server = FakeServer { _, url, _, _ ->
            when {
                url.contains("/System/Info/Public") -> HttpResult(200, null, publicInfoJson)
                url.contains("/Users/AuthenticateByName") -> HttpResult(200, null, authJson)
                url.contains("/Users/user-1/Items") -> {
                    val start = Regex("StartIndex=(\\d+)").find(url)!!.groupValues[1].toInt()
                    val limit = Regex("Limit=(\\d+)").find(url)!!.groupValues[1].toInt()
                    HttpResult(200, null, itemsJson(start, limit, total))
                }
                else -> HttpResult(404, null, "")
            }
        }
        val client = EmbyClient(jellyfinProfile(), server)
        val session = client.authenticate()
        val tracks = client.allTracks(session, pageSize = segment)

        assertEquals(total, tracks.size)
        val first = tracks[0]
        assertEquals("item-0", first.remoteId)
        assertEquals("The Chain", first.title)
        assertEquals("Fleetwood Mac / Lindsey Buckingham", first.artist)
        assertEquals("Rumours", first.album)
        assertEquals(264, first.durationSeconds)
        assertEquals(10_485_760L, first.sizeBytes)
        assertEquals(320, first.bitrateKbps)
        assertTrue(first.streamUrl, first.streamUrl.startsWith("http://media.example.com:8096/Audio/item-0/stream?static=true"))
        assertTrue(first.streamUrl, first.streamUrl.contains("api_key=tok-123"))
        assertTrue(first.coverArtUrl!!, first.coverArtUrl!!.contains("/Items/alb-1/Images/Primary"))
        assertTrue(first.coverArtUrl!!, first.coverArtUrl!!.contains("api_key=tok-123"))

        val second = tracks[1]
        assertEquals("Fleetwood Mac", second.artist) // 没有 Artists 时回落 AlbumArtist
        assertEquals(162, second.durationSeconds)
        assertEquals(0L, second.sizeBytes)

        // 首页请求必须带全这些参数：只拉音频、递归、翻页、字段、Authorization 与 api_key
        val itemsCalls = server.calls.filter { it.second.contains("/Users/user-1/Items") }
        assertEquals(2, itemsCalls.size)
        val url0 = itemsCalls[0].second
        assertTrue(url0, url0.contains("IncludeItemTypes=Audio"))
        assertTrue(url0, url0.contains("Recursive=true"))
        assertTrue(url0, url0.contains("StartIndex=0"))
        assertTrue(url0, url0.contains("Limit=200"))
        assertTrue(url0, url0.contains("Fields=MediaSources"))
        assertTrue(url0, url0.contains("api_key=tok-123"))
        val authHeader = itemsCalls[0].third["Authorization"].orEmpty()
        assertTrue(authHeader, authHeader.contains("Token=\"tok-123\""))
        assertEquals("tok-123", itemsCalls[0].third["X-Emby-Token"])
        assertTrue(itemsCalls[1].second.contains("StartIndex=200"))
    }

    @Test
    fun `allTracks 空库返回空列表`() {
        val server = FakeServer { _, url, _, _ ->
            when {
                url.contains("/System/Info/Public") -> HttpResult(200, null, publicInfoJson)
                url.contains("/Users/AuthenticateByName") -> HttpResult(200, null, authJson)
                else -> HttpResult(200, null, """{"Items":[],"TotalRecordCount":0}""")
            }
        }
        val client = EmbyClient(jellyfinProfile(), server)
        assertTrue(client.allTracks(client.authenticate()).isEmpty())
    }

    @Test
    fun `authenticate 回 404 抛带路径的 IOException`() {
        val server = FakeServer { _, url, _, _ ->
            when {
                url.contains("/System/Info/Public") -> HttpResult(200, null, publicInfoJson)
                else -> HttpResult(404, null, "")
            }
        }
        val e = assertThrows(IOException::class.java) { EmbyClient(jellyfinProfile(), server).authenticate() }
        assertTrue(e.message!!, e.message!!.contains("HTTP 404"))
        assertTrue(e.message!!, e.message!!.contains("/Users/AuthenticateByName"))
    }
}