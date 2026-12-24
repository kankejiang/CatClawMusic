package com.catclaw.music.kt.data.dlna

import android.os.SystemClock
import com.catclaw.music.kt.core.library.MediaScanRules
import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.data.db.CatClawDatabase
import com.catclaw.music.kt.data.remote.HttpFetcher
import com.catclaw.music.kt.data.remote.MediaServerImportResult
import com.catclaw.music.kt.data.remote.RemoteTrack
import com.catclaw.music.kt.data.remote.SyncProgress
import com.catclaw.music.kt.data.remote.UrlHttpFetcher
import com.catclaw.music.kt.data.remote.resolve
import com.catclaw.music.kt.data.remote.upsertMediaServerTracks
import java.io.ByteArrayInputStream
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.SocketTimeoutException
import java.net.URI
import javax.inject.Inject
import javax.inject.Singleton
import javax.xml.parsers.DocumentBuilderFactory
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.w3c.dom.Element
import org.w3c.dom.Node

/**
 * DLNA / UPnP 媒体服务器客户端：
 * SSDP M-SEARCH 发现（按连接里填的主机过滤）→ 取设备描述 description.xml 找 ContentDirectory
 * 的 controlURL → SOAP Browse 递归浏览容器 → 解析 DIDL-Lite 得到曲目与直链 res URL。
 *
 * DLNA 没有账号，也没有统一的登录；`res` 给的通常是 http 直链，播放器可以直接取流，所以不需要本地代理。
 * 只在局域网有效（SSDP 是组播发现，跨网段/反代不可用）。
 */
class DlnaClient(
    private val profile: ConnectionProfile,
    private val fetcher: HttpFetcher = UrlHttpFetcher,
    private val ssdpTimeoutMs: Int = 3_500,
    /** 测试口：直接给 discovery 结果（description.xml 的 URL 列表），单测不用真发 SSDP 组播 */
    private val locationFinder: (() -> List<String>)? = null,
) {

    data class Ping(val ok: Boolean, val message: String, val version: String = "")

    data class Device(
        val location: String,
        val friendlyName: String,
        val controlUrl: String,
        val udn: String = "",
    )

    private data class BrowsePage(
        val containers: List<String>,
        val items: List<RemoteTrack>,
        val total: Int,
        /** 服务端说本页返回了多少条（含被过滤掉的视频/图片），翻页游标必须按它前进 */
        val returned: Int,
    )

    @Volatile
    private var cachedDevice: Device? = null

    fun ping(): Ping = try {
        val device = discover()
        Ping(ok = true, message = "ok", version = device.friendlyName.ifBlank { "DLNA" })
    } catch (e: IOException) {
        Ping(ok = false, message = e.message ?: "unreachable")
    }

    fun discover(): Device {
        cachedDevice?.let { return it }
        val locations = locationFinder?.invoke() ?: ssdpLocations()
        if (locations.isEmpty()) {
            throw IOException("没有发现 DLNA 服务器（确认手机与设备在同一局域网）")
        }
        var lastError: Exception? = null
        for (location in locations) {
            // 局域网 Wi-Fi 偶发一次连接超时/丢包很常见，同一个 description.xml 再试一次
            repeat(2) { attempt ->
                try {
                    val result = fetcher.call("GET", location, mapOf("Accept" to "text/xml"), null)
                    if (result.status !in 200..299) {
                        lastError = IOException("HTTP ${result.status} description.xml")
                        return@repeat
                    }
                    val device = parseDescription(result.body, location)
                    if (device == null) {
                        lastError = IOException("DLNA 设备没有 ContentDirectory 服务")
                        return@repeat
                    }
                    cachedDevice = device
                    return device
                } catch (e: Exception) {
                    lastError = e
                }
            }
        }
        throw IOException(lastError?.message?.let { "发现 DLNA 设备但读不到描述：$it" } ?: "DLNA 设备没有 ContentDirectory 服务")
    }

    /** 递归浏览全部容器，返回可播音频条目（保留服务端给的标题/歌手/专辑/时长） */
    fun allTracks(
        device: Device = discover(),
        maxContainers: Int = 500,
        maxItems: Int = 20_000,
    ): List<RemoteTrack> {
        val tracks = ArrayList<RemoteTrack>()
        val queue = ArrayDeque<String>()
        val visited = HashSet<String>()
        queue += "0"
        visited += "0"
        var containers = 0
        while (queue.isNotEmpty() && containers < maxContainers && tracks.size < maxItems) {
            val objectId = queue.removeFirst()
            containers++
            var start = 0
            var pageCount = 0
            while (pageCount++ < MAX_PAGES_PER_CONTAINER && tracks.size < maxItems) {
                val page = browse(device, objectId, start, PAGE_SIZE)
                tracks += page.items
                for (child in page.containers) {
                    if (visited.add(child)) queue += child
                }
                start += page.returned
                if (page.returned <= 0 || start >= page.total) break
            }
        }
        return tracks
    }

    private fun ssdpLocations(): List<String> {
        val locations = LinkedHashSet<String>()
        val targets = listOf("urn:schemas-upnp-org:device:MediaServer:1", "ssdp:all")
        DatagramSocket().use { socket ->
            val group = InetAddress.getByName(SSDP_GROUP)
            val deadline = System.currentTimeMillis() + ssdpTimeoutMs
            var sentAt = 0L
            var targetIndex = 0
            while (System.currentTimeMillis() < deadline && targetIndex < targets.size) {
                if (System.currentTimeMillis() - sentAt > 700) {
                    val message = "M-SEARCH * HTTP/1.1\r\n" +
                        "HOST: $SSDP_GROUP:1900\r\n" +
                        "MAN: \"ssdp:discover\"\r\n" +
                        "MX: 2\r\n" +
                        "ST: ${targets[targetIndex]}\r\n\r\n"
                    runCatching {
                        val bytes = message.toByteArray(Charsets.UTF_8)
                        socket.send(DatagramPacket(bytes, bytes.size, group, 1900))
                    }
                    sentAt = System.currentTimeMillis()
                    targetIndex++
                }
                val left = (deadline - System.currentTimeMillis()).toInt()
                if (left <= 0) break
                val buffer = ByteArray(4096)
                val packet = DatagramPacket(buffer, buffer.size)
                try {
                    socket.soTimeout = minOf(left, 800)
                    socket.receive(packet)
                } catch (e: SocketTimeoutException) {
                    continue
                }
                val text = String(buffer, 0, packet.length, Charsets.UTF_8)
                val location = parseLocationHeader(text) ?: continue
                val host = runCatching { URI(location).host }.getOrNull() ?: continue
                if (sameHost(host)) locations += location
            }
        }
        return locations.toList()
    }

    private fun parseLocationHeader(response: String): String? =
        response.lineSequence()
            .map { it.trim() }
            .firstOrNull { it.startsWith("LOCATION:", ignoreCase = true) }
            ?.substringAfter(':')
            ?.trim()
            ?.takeIf { it.startsWith("http://", true) || it.startsWith("https://", true) }

    private fun sameHost(locationHost: String): Boolean {
        val wanted = profile.host.trim()
        if (locationHost.equals(wanted, ignoreCase = true)) return true
        return runCatching {
            InetAddress.getByName(wanted).hostAddress.equals(InetAddress.getByName(locationHost).hostAddress, ignoreCase = true)
        }.getOrDefault(false)
    }

    private fun parseDescription(xml: String, location: String): Device? {
        val root = parseXml(xml) ?: return null
        val friendlyName = root.firstByLocal("friendlyName")?.textContent?.trim().orEmpty()
        val udn = root.firstByLocal("UDN")?.textContent?.trim().orEmpty()
        val services = root.allByLocal("service")
        for (service in services) {
            val type = service.firstByLocal("serviceType")?.textContent.orEmpty()
            if (!type.contains("ContentDirectory", ignoreCase = true)) continue
            val control = service.firstByLocal("controlURL")?.textContent?.trim().orEmpty()
            if (control.isEmpty()) continue
            return Device(
                location = location,
                friendlyName = friendlyName,
                controlUrl = resolve(location, control),
                udn = udn,
            )
        }
        return null
    }

    private fun browse(device: Device, objectId: String, startingIndex: Int, requestedCount: Int): BrowsePage {
        val body = buildString {
            append("<?xml version=\"1.0\" encoding=\"utf-8\"?>")
            append("<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" ")
            append("s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body>")
            append("<u:Browse xmlns:u=\"$CONTENT_DIRECTORY\">")
            append("<ObjectID>").append(xmlEscape(objectId)).append("</ObjectID>")
            append("<BrowseFlag>BrowseDirectChildren</BrowseFlag>")
            append("<Filter>*</Filter>")
            append("<StartingIndex>").append(startingIndex).append("</StartingIndex>")
            append("<RequestedCount>").append(requestedCount).append("</RequestedCount>")
            append("<SortCriteria></SortCriteria>")
            append("</u:Browse></s:Body></s:Envelope>")
        }
        val result = fetcher.call(
            "POST",
            device.controlUrl,
            mapOf(
                "Content-Type" to "text/xml; charset=\"utf-8\"",
                "SOAPACTION" to "\"$CONTENT_DIRECTORY#Browse\"",
                "Accept" to "text/xml",
            ),
            body,
        )
        if (result.status !in 200..299) throw IOException("DLNA Browse HTTP ${result.status}")
        val envelope = parseXml(result.body) ?: throw IOException("DLNA Browse 响应不是 XML")
        val didlText = envelope.firstByLocal("Result")?.textContent?.trim().orEmpty()
        val total = envelope.firstByLocal("TotalMatches")?.textContent?.trim()?.toIntOrNull() ?: 0
        val reportedReturned = envelope.firstByLocal("NumberReturned")?.textContent?.trim()?.toIntOrNull() ?: -1
        if (didlText.isEmpty()) return BrowsePage(emptyList(), emptyList(), total, reportedReturned.coerceAtLeast(0))
        val didlXml = if (didlText.startsWith("&lt;")) xmlUnescape(didlText) else didlText
        val didlRoot = parseXml(didlXml) ?: return BrowsePage(emptyList(), emptyList(), total, reportedReturned.coerceAtLeast(0))
        val containers = ArrayList<String>()
        val items = ArrayList<RemoteTrack>()
        var rawItems = 0
        for (node in didlRoot.childElements()) {
            when (node.localName) {
                "container" -> {
                    val id = node.getAttribute("id").trim()
                    if (id.isNotEmpty()) containers += id
                }
                "item" -> {
                    rawItems++
                    val track = itemToTrack(node, device) ?: continue
                    items += track
                }
            }
        }
        val returned = if (reportedReturned >= 0) reportedReturned else containers.size + rawItems
        return BrowsePage(containers, items, total, returned)
    }

    private fun itemToTrack(item: Element, device: Device): RemoteTrack? {
        val resources = item.elementsByLocal("res").filter { res -> resUrl(res).isNotEmpty() }
        if (resources.isEmpty()) return null
        val upnpClass = item.firstByLocal("class")?.textContent.orEmpty()
        val isAudioClass = upnpClass.contains("audioItem", ignoreCase = true)
        // 音频扩展名白名单里有 mp4/mkv/webm/3gp（C# 的本地音乐扩展名表），但 protocolInfo 明确标了
        // video/、image/ 的 res 不能靠扩展名混进来，否则 DLNA 里的视频会被当作歌曲导入。
        fun explicitlyNonAudio(res: Element): Boolean {
            val info = res.getAttribute("protocolInfo")
            return info.contains("video/", ignoreCase = true) || info.contains("image/", ignoreCase = true)
        }
        val audioRes = resources.firstOrNull { it.getAttribute("protocolInfo").contains("audio/", ignoreCase = true) }
            ?: resources.firstOrNull { res ->
                if (explicitlyNonAudio(res)) return@firstOrNull false
                val url = resUrl(res).substringBefore('?')
                MediaScanRules.isAudioFile(url)
            }
            ?: resources.firstOrNull { isAudioClass && !explicitlyNonAudio(it) }
            ?: return null
        val rawUrl = resUrl(audioRes)
        val streamUrl = resolve(device.location, rawUrl)
        val id = item.getAttribute("id").trim().ifEmpty { streamUrl }
        val title = item.firstByLocal("title")?.textContent?.trim().orEmpty()
            .ifEmpty { MediaScanRules.titleFromFileName(rawUrl) }
        val artist = item.firstByLocal("artist")?.textContent?.trim().orEmpty()
            .ifBlank { item.firstByLocal("creator")?.textContent?.trim().orEmpty() }
        val album = item.firstByLocal("album")?.textContent?.trim().orEmpty()
        val coverRaw = item.firstByLocal("albumArtURI")?.textContent?.trim().orEmpty()
        val cover = coverRaw.takeIf { it.isNotEmpty() }?.let { resolve(device.location, it) }
        val duration = parseDuration(audioRes.getAttribute("duration"))
        val size = audioRes.getAttribute("size").trim().toLongOrNull() ?: 0L
        // UPnP res@bitrate 单位是字节/秒；换算成 kbps
        val bitrateBytes = audioRes.getAttribute("bitrate").trim().toLongOrNull() ?: 0L
        return RemoteTrack(
            remoteId = id,
            title = title,
            artist = artist,
            album = album,
            durationSeconds = duration,
            streamUrl = streamUrl,
            coverArtUrl = cover,
            sizeBytes = size,
            bitrateKbps = if (bitrateBytes > 0) (bitrateBytes * 8 / 1000).toInt() else 0,
        )
    }

    private fun resUrl(res: Element): String = res.textContent?.trim().orEmpty()

    private fun parseDuration(raw: String): Int {
        // DIDL-Lite 的 res@duration：H+:MM:SS[.F+] 或 H+:MM:SS.F0/F1
        val text = raw.trim()
        if (text.isEmpty()) return 0
        val parts = text.substringBefore('.').substringBefore('/').split(':')
        if (parts.size != 3) return 0
        val h = parts[0].toIntOrNull() ?: return 0
        val m = parts[1].toIntOrNull() ?: return 0
        val sec = parts[2].toIntOrNull() ?: return 0
        return h * 3600 + m * 60 + sec
    }

    private fun parseXml(xml: String): Element? {
        val text = xml.trim().removePrefix("\uFEFF")
        if (text.isEmpty()) return null
        return runCatching {
            val factory = DocumentBuilderFactory.newInstance()
            factory.isNamespaceAware = true
            runCatching { factory.setFeature("http://apache.org/xml/features/disallow-doctype-decl", true) }
            runCatching { factory.setFeature("http://xml.org/sax/features/external-general-entities", false) }
            runCatching { factory.setFeature("http://xml.org/sax/features/external-parameter-entities", false) }
            val builder = factory.newDocumentBuilder()
            builder.parse(ByteArrayInputStream(text.toByteArray(Charsets.UTF_8))).documentElement
        }.getOrNull()
    }

    private fun Element.childElements(): List<Element> {
        val out = ArrayList<Element>()
        var node: Node? = firstChild
        while (node != null) {
            if (node is Element) out += node
            node = node.nextSibling
        }
        return out
    }

    private fun Element.allByLocal(name: String): List<Element> {
        val nodes = getElementsByTagNameNS("*", name)
        val out = ArrayList<Element>(nodes.length)
        for (i in 0 until nodes.length) (nodes.item(i) as? Element)?.let { out += it }
        return out
    }

    private fun Element.firstByLocal(name: String): Element? =
        (getElementsByTagNameNS("*", name).item(0) as? Element)

    private fun Element.elementsByLocal(name: String): List<Element> =
        childElements().filter { it.localName == name }

    private fun xmlEscape(value: String): String = buildString {
        for (ch in value) {
            when (ch) {
                '&' -> append("&amp;")
                '<' -> append("&lt;")
                '>' -> append("&gt;")
                '"' -> append("&quot;")
                '\'' -> append("&apos;")
                else -> append(ch)
            }
        }
    }

    private fun xmlUnescape(value: String): String = value
        .replace("&lt;", "<").replace("&gt;", ">")
        .replace("&quot;", "\"").replace("&apos;", "'")
        .replace("&amp;", "&")

    companion object {
        const val SSDP_GROUP = "239.255.255.250"
        const val CONTENT_DIRECTORY = "urn:schemas-upnp-org:service:ContentDirectory:1"
        const val PAGE_SIZE = 200
        const val MAX_PAGES_PER_CONTAINER = 200
    }
}

/** DLNA 导入：曲目清单与 Emby/Jellyfin/Plex 走同一条落库路径（Source=WebDAV，Protocol=Dlna） */
@Singleton
class DlnaImporter @Inject constructor(
    private val db: CatClawDatabase,
) {

    suspend fun importAll(
        profile: ConnectionProfile,
        client: DlnaClient = DlnaClient(profile),
        onProgress: (SyncProgress) -> Unit = {},
    ): MediaServerImportResult = withContext(Dispatchers.IO) {
        val startedAt = SystemClock.elapsedRealtime()
        onProgress(SyncProgress(0, 0))
        val device = client.discover()
        val tracks = client.allTracks(device)
        onProgress(SyncProgress(0, tracks.size))
        val (inserted, updated) = upsertMediaServerTracks(db, tracks, profile.protocol, onProgress)
        MediaServerImportResult(
            tracks = tracks.size,
            inserted = inserted,
            updated = updated,
            elapsedMs = SystemClock.elapsedRealtime() - startedAt,
        )
    }
}