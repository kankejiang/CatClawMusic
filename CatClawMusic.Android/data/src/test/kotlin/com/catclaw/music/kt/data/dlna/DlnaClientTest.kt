package com.catclaw.music.kt.data.dlna

import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.model.ProtocolType
import com.catclaw.music.kt.data.remote.HttpFetcher
import com.catclaw.music.kt.data.remote.HttpResult
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * DLNA 客户端测试：设备描述解析（找 ContentDirectory）+ SOAP Browse 翻页 + DIDL-Lite 解析。
 * 报文形态取自 minidlna / Synology Media Server 的典型响应（Result 里是转义后的 DIDL-Lite XML）。
 */
class DlnaClientTest {

    private val profile = ConnectionProfile(
        name = "dlna",
        protocol = ProtocolType.Dlna,
        host = "192.168.1.20",
        port = 1900,
        basePath = "",
    )

    private val description = """
        <?xml version="1.0"?>
        <root xmlns="urn:schemas-upnp-org:device-1-0">
          <device>
            <deviceType>urn:schemas-upnp-org:device:MediaServer:1</deviceType>
            <friendlyName>NAS DLNA Server</friendlyName>
            <UDN>uuid:abc-123</UDN>
            <serviceList>
              <service>
                <serviceType>urn:schemas-upnp-org:service:ConnectionManager:1</serviceType>
                <controlURL>/ctl/cm</controlURL>
              </service>
              <service>
                <serviceType>urn:schemas-upnp-org:service:ContentDirectory:1</serviceType>
                <controlURL>/ctl/cd</controlURL>
              </service>
            </serviceList>
          </device>
        </root>
    """.trimIndent()

    private fun escape(xml: String): String = xml
        .replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace("\"", "&quot;")

    private fun didl(body: String) = """
        <DIDL-Lite xmlns="urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/"
          xmlns:dc="http://purl.org/dc/elements/1.1/"
          xmlns:upnp="urn:schemas-upnp-org:metadata-1-0/upnp/">
          $body
        </DIDL-Lite>
    """.trimIndent()

    private fun browseResponse(resultXml: String, returned: Int, total: Int): HttpResult = HttpResult(
        status = 200,
        location = null,
        body = """
            <?xml version="1.0"?>
            <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/">
              <s:Body>
                <u:BrowseResponse xmlns:u="urn:schemas-upnp-org:service:ContentDirectory:1">
                  <Result>${escape(resultXml)}</Result>
                  <NumberReturned>$returned</NumberReturned>
                  <TotalMatches>$total</TotalMatches>
                  <UpdateID>1</UpdateID>
                </u:BrowseResponse>
              </s:Body>
            </s:Envelope>
        """.trimIndent(),
    )

    private class FakeServer(
        private val handler: (method: String, url: String, body: String?) -> HttpResult,
    ) : HttpFetcher {
        val calls = ArrayList<Triple<String, String, String?>>()
        override fun call(method: String, url: String, headers: Map<String, String>, body: String?): HttpResult {
            calls += Triple(method, url, body)
            return handler(method, url, body)
        }
    }

    private fun client(handler: (method: String, url: String, body: String?) -> HttpResult): Pair<DlnaClient, FakeServer> {
        val server = FakeServer(handler)
        val client = DlnaClient(
            profile = profile,
            fetcher = server,
            ssdpTimeoutMs = 100,
            locationFinder = { listOf("http://192.168.1.20:8200/rootDesc.xml") },
        )
        return client to server
    }

    @Test
    fun `发现设备并解析 ContentDirectory 的控制地址与友好名称`() {
        val (client, server) = client { _, url, _ ->
            if (url.endsWith("rootDesc.xml")) HttpResult(200, null, description)
            else error("unexpected $url")
        }
        val device = client.discover()
        assertEquals("NAS DLNA Server", device.friendlyName)
        assertEquals("http://192.168.1.20:8200/ctl/cd", device.controlUrl)
        assertEquals("uuid:abc-123", device.udn)
        assertEquals("GET", server.calls.single().first)
    }

    @Test
    fun `Browse 递归容器、过滤非音频、解析 DIDL 元数据`() {
        val rootDidl = didl(
            """
            <container id="c1" parentID="0" restricted="1">
              <dc:title>华语</dc:title>
              <upnp:class>object.container.storageFolder</upnp:class>
            </container>
            <item id="t1" parentID="0" restricted="1">
              <dc:title>淘汰 (国)</dc:title>
              <upnp:class>object.item.audioItem.musicTrack</upnp:class>
              <upnp:artist>陈奕迅</upnp:artist>
              <upnp:album>认了吧</upnp:album>
              <upnp:albumArtURI>http://192.168.1.20:8200/art/t1.jpg</upnp:albumArtURI>
              <res protocolInfo="http-get:*:audio/flac:*" size="34567890" duration="0:04:26.000" bitrate="1411200">http://192.168.1.20:8200/media/t1.flac</res>
            </item>
            """.trimIndent(),
        )
        val c1Didl = didl(
            """
            <item id="t2" parentID="c1" restricted="1">
              <dc:title>红玫瑰</dc:title>
              <upnp:class>object.item.audioItem.musicTrack</upnp:class>
              <dc:creator>陈奕迅</dc:creator>
              <res protocolInfo="http-get:*:audio/mpeg:*" size="98765" duration="00:03:45.5">/media/t2.mp3</res>
            </item>
            <item id="v1" parentID="c1" restricted="1">
              <dc:title>MV</dc:title>
              <upnp:class>object.item.videoItem</upnp:class>
              <res protocolInfo="http-get:*:video/mp4:*">http://192.168.1.20:8200/media/v1.mp4</res>
            </item>
            """.trimIndent(),
        )
        val (client, server) = client { _, url, body ->
            when {
                url.endsWith("rootDesc.xml") -> HttpResult(200, null, description)
                url.endsWith("/ctl/cd") -> when {
                    body!!.contains("<ObjectID>0</ObjectID>") -> browseResponse(rootDidl, returned = 2, total = 2)
                    body.contains("<ObjectID>c1</ObjectID>") -> browseResponse(c1Didl, returned = 2, total = 2)
                    else -> error("unexpected browse body: $body")
                }
                else -> error("unexpected $url")
            }
        }
        val device = client.discover()
        val tracks = client.allTracks(device)
        assertEquals(listOf("t1", "t2"), tracks.map { it.remoteId })

        val first = tracks[0]
        assertEquals("淘汰 (国)", first.title)
        assertEquals("陈奕迅", first.artist)
        assertEquals("认了吧", first.album)
        assertEquals(266, first.durationSeconds)
        assertEquals("http://192.168.1.20:8200/media/t1.flac", first.streamUrl)
        assertEquals("http://192.168.1.20:8200/art/t1.jpg", first.coverArtUrl)
        assertEquals(34567890L, first.sizeBytes)
        assertEquals(11289, first.bitrateKbps)

        val second = tracks[1]
        assertEquals("红玫瑰", second.title)
        assertEquals("陈奕迅", second.artist)
        assertEquals(225, second.durationSeconds)
        // 相对 res 地址按 description.xml 的位置补全
        assertEquals("http://192.168.1.20:8200/media/t2.mp3", second.streamUrl)

        // 两个 Browse 都应该带 SOAPACTION 头
        val browseCall = server.calls.first { it.second.endsWith("/ctl/cd") }
        assertTrue(browseCall.third!!.contains("BrowseDirectChildren"))
    }

    @Test
    fun `没有 ContentDirectory 的设备 ping 失败而不是抛异常`() {
        val noCd = description.replace("ContentDirectory", "SomeOtherService")
        val (client, _) = client { _, _, _ -> HttpResult(200, null, noCd) }
        val ping = client.ping()
        assertFalse(ping.ok)
        assertTrue(ping.message.isNotBlank())
    }

    @Test
    fun `发现成功时 ping 返回友好名称`() {
        val (client, _) = client { _, _, _ -> HttpResult(200, null, description) }
        val ping = client.ping()
        assertTrue(ping.ok)
        assertEquals("NAS DLNA Server", ping.version)
    }

    @Test
    fun `设备描述 HTTP 失败时给出错误`() {
        val (client, _) = client { _, _, _ -> HttpResult(404, null, "") }
        val ping = client.ping()
        assertFalse(ping.ok)
        assertTrue(ping.message.contains("404"))
    }
}