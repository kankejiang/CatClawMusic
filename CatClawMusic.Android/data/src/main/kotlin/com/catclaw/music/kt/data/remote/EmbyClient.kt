package com.catclaw.music.kt.data.remote

import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.model.ProtocolType
import java.io.IOException
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.longOrNull

/**
 * Emby / Jellyfin 客户端（MediaBrowser API）。两者 API 同源：Jellyfin 是 Emby 开源版的分支，
 * 认证端点、曲库查询、封面与流地址都一致，只有**路径前缀**不同 ——
 * Emby 官方路由挂在 `/emby` 下（裸路径有的版本也认），Jellyfin 挂在根上（有的版本也保留 `/emby` 别名）。
 *
 * 所以这里不按协议硬编码前缀，而是按候选顺序探一次 `System/Info/Public`，探到一个缓存一个
 * （[apiRoot]），后面所有请求都挂在这个前缀下。用户把 BasePath 错填成 `/emby` 也能回落成功。
 *
 * 认证：`POST Users/AuthenticateByName` 换 `AccessToken`；之后请求带
 * `Authorization: MediaBrowser Client=..., Device=..., DeviceId=..., Version=..., Token=...`
 * （两个服务端都认的写法，同时附 `X-Emby-Token` 兼容老版本）。
 * 播放与封面地址把 `api_key=<token>` 放 query 里 —— ExoPlayer 与封面加载器只会直接 GET 一个 URL。
 *
 * 全部方法是阻塞的：调用方负责放到 IO 线程上。
 */
class EmbyClient(
    private val profile: ConnectionProfile,
    private val fetcher: HttpFetcher = UrlHttpFetcher,
) {

    data class Ping(val ok: Boolean, val message: String, val version: String = "")

    /** 一次登录的结果；token 会写进 stream/cover URL，所以导入期间一直带着 */
    data class Session(
        val token: String,
        val userId: String,
        val serverName: String = "",
        val version: String = "",
        val productName: String = "",
    )

    data class SystemInfo(
        val serverName: String = "",
        val version: String = "",
        val productName: String = "",
        val id: String = "",
    )

    private data class Probe(val prefix: String, val info: SystemInfo)

    private val json = Json { ignoreUnknownKeys = true; isLenient = true }

    private val isEmby: Boolean get() = profile.protocol == ProtocolType.Emby

    @Volatile
    private var probe: Probe? = null

    /** 用户自己把 /emby 写进 BasePath 时剥掉，避免拼出 /emby/emby */
    private fun cleanBasePath(): String {
        val base = profile.basePath.trim().trimEnd('/')
        return if (base.equals("/emby", ignoreCase = true)) "" else base
    }

    private fun candidatePrefixes(): List<String> =
        if (isEmby) listOf("/emby", "") else listOf("", "/emby")

    private fun rootFor(prefix: String): String = "${profile.origin}${cleanBasePath()}$prefix"

    private fun probeServer(): Probe {
        probe?.let { return it }
        var lastError: IOException? = null
        for (prefix in candidatePrefixes()) {
            val url = "${rootFor(prefix)}/System/Info/Public"
            try {
                val result = fetcher.call("GET", url, mapOf("Accept" to "application/json"), null)
                if (result.status !in 200..299) {
                    lastError = IOException("HTTP ${result.status} /System/Info/Public")
                    continue
                }
                val o = json.parseToJsonElement(result.body).jsonObject
                // 反代/门户可能回 200 的 HTML 或别的 JSON：至少要能认出是媒体服务器
                if (!o.containsKey("Version") && !o.containsKey("ServerName") && !o.containsKey("Id")) {
                    lastError = IOException("不是 Emby/Jellyfin 响应")
                    continue
                }
                val p = Probe(
                    prefix = prefix,
                    info = SystemInfo(
                        serverName = o.str("ServerName"),
                        version = o.str("Version"),
                        productName = o.str("ProductName"),
                        id = o.str("Id"),
                    ),
                )
                probe = p
                return p
            } catch (e: IOException) {
                lastError = e
            } catch (e: IllegalArgumentException) {
                lastError = IOException("不是 Emby/Jellyfin 响应")
            }
        }
        throw lastError ?: IOException("无法连接服务器")
    }

    /** 当前生效的 API 根（含前缀），没探测过就先探一次 */
    fun apiRoot(): String = rootFor(probeServer().prefix)

    fun systemInfoPublic(): SystemInfo = probeServer().info

    /** 登录换 AccessToken。用户名密码错会得到 401，消息里把服务端提示带出来 */
    fun authenticate(): Session {
        val text = requestText(
            method = "POST",
            url = "${apiRoot()}/Users/AuthenticateByName",
            headers = baseHeaders(null) + ("Content-Type" to "application/json"),
            body = buildString {
                append("{\"Username\":")
                append(jsonString(profile.userName))
                append(",\"Pw\":")
                append(jsonString(profile.password))
                append("}")
            },
        )
        val root = json.parseToJsonElement(text).jsonObject
        val token = root.str("AccessToken")
        val userId = (root["User"] as? JsonObject)?.str("Id").orEmpty()
        if (token.isBlank() || userId.isBlank()) throw IOException("服务器没有返回登录凭据")
        val info = systemInfoPublic()
        return Session(
            token = token,
            userId = userId,
            serverName = info.serverName,
            version = info.version,
            productName = info.productName,
        )
    }

    fun ping(): Ping = try {
        val session = authenticate()
        val kind = session.productName.ifBlank { if (isEmby) "Emby" else "Jellyfin" }
        val version = listOf(kind, session.version).filter { it.isNotBlank() }.joinToString(" ")
        Ping(ok = true, message = "ok", version = version)
    } catch (e: IOException) {
        Ping(ok = false, message = e.message ?: "unreachable")
    } catch (e: IllegalArgumentException) {
        Ping(ok = false, message = "不是 Emby/Jellyfin 响应")
    }

    /**
     * 翻页拉全部音频曲目。
     *
     * 用 `/Users/{userId}/Items?IncludeItemTypes=Audio&Recursive=true` 直接按曲目翻：
     * 比「专辑 → 每张专辑取曲目」少一层请求，也不会因为某张专辑取失败就漏歌。
     * 每页 [pageSize] 条，靠 `TotalRecordCount` 与「本页不满」两个信号停下。
     */
    fun allTracks(
        session: Session,
        pageSize: Int = 200,
        maxPages: Int = 200,
        onPage: (done: Int, total: Int) -> Unit = { _, _ -> },
    ): List<RemoteTrack> {
        val acc = ArrayList<RemoteTrack>()
        var start = 0
        for (page in 0 until maxPages) {
            val url = "${apiRoot()}/Users/${pathEncode(session.userId)}/Items" +
                "?IncludeItemTypes=Audio&Recursive=true&SortBy=SortName" +
                "&StartIndex=$start&Limit=$pageSize&Fields=MediaSources,Path,Genres" +
                "&api_key=${queryEncode(session.token)}"
            val root = json.parseToJsonElement(getText(url, authHeaders(session.token))).jsonObject
            val items = root["Items"] as? JsonArray ?: JsonArray(emptyList())
            val total = root["TotalRecordCount"]?.jsonPrimitive?.intOrNull ?: 0
            for (el in items) {
                val item = el as? JsonObject ?: continue
                acc += track(item, session.token)
            }
            start += items.size
            onPage(acc.size, maxOf(total, acc.size))
            if (items.isEmpty() || items.size < pageSize) break
            if (total > 0 && start >= total) break
        }
        return acc
    }

    /** 播放地址：原始文件直出（static=true），带 api_key 让 ExoPlayer 能自己取流 */
    fun streamUrl(itemId: String, token: String): String =
        "${apiRoot()}/Audio/${pathEncode(itemId)}/stream?static=true&MediaSourceId=${queryEncode(itemId)}" +
            "&api_key=${queryEncode(token)}"

    /** 封面：优先用专辑图（同一张专辑的歌共用一张），没有 AlbumId 时退回曲目自己的图 */
    fun coverUrl(itemId: String, albumId: String, token: String): String {
        val id = albumId.ifBlank { itemId }
        return "${apiRoot()}/Items/${pathEncode(id)}/Images/Primary?maxHeight=800&quality=90" +
            "&api_key=${queryEncode(token)}"
    }

    private fun track(item: JsonObject, token: String): RemoteTrack {
        val id = item.str("Id")
        val albumId = item.str("AlbumId")
        val media = (item["MediaSources"] as? JsonArray)?.firstOrNull() as? JsonObject
        val artists = (item["Artists"] as? JsonArray)
            ?.mapNotNull { (it as? kotlinx.serialization.json.JsonPrimitive)?.contentOrNull }
            ?.filter { it.isNotBlank() }
            .orEmpty()
        val artist = when {
            artists.isNotEmpty() -> artists.joinToString(" / ")
            item.str("AlbumArtist").isNotBlank() -> item.str("AlbumArtist")
            else -> item.str("Artist")
        }
        val ticks = item.longOrNull("RunTimeTicks") ?: media?.longOrNull("RunTimeTicks") ?: 0L
        // 实测 Jellyfin 10.11：MediaSource 里的 `Bitrate` 为 null，真正的码率在 MediaStreams 的音频流 BitRate（bps）
        val streams = (media?.get("MediaStreams") as? JsonArray)?.mapNotNull { it as? JsonObject }.orEmpty()
        val audioStream = streams.firstOrNull { it.str("Type") == "Audio" } ?: streams.firstOrNull()
        val bitrateBps = media?.intOrNull("Bitrate")?.takeIf { it > 0 }
            ?: media?.intOrNull("BitRate")?.takeIf { it > 0 }
            ?: (audioStream?.intOrNull("BitRate") ?: 0)
        return RemoteTrack(
            remoteId = id,
            title = item.str("Name"),
            artist = artist,
            album = item.str("Album"),
            durationSeconds = (ticks / TICKS_PER_SECOND).toInt(),
            streamUrl = streamUrl(id, token),
            coverArtUrl = coverUrl(id, albumId, token),
            sizeBytes = media?.longOrNull("Size") ?: item.longOrNull("Size") ?: 0L,
            bitrateKbps = bitrateBps / 1000,
        )
    }

    private fun baseHeaders(token: String?): Map<String, String> = buildMap {
        put("Accept", "application/json")
        put("Authorization", authHeaderValue(token))
        if (!token.isNullOrBlank()) put("X-Emby-Token", token)
    }

    private fun authHeaders(token: String): Map<String, String> = baseHeaders(token)

    private fun authHeaderValue(token: String?): String = buildString {
        append("MediaBrowser")
        append(" Client=\"").append(sanitize(profile.clientName.ifBlank { "CatClawMusic" })).append('"')
        append(", Device=\"Android\"")
        append(", DeviceId=\"").append(DEVICE_ID).append('"')
        append(", Version=\"").append(APP_VERSION).append('"')
        if (!token.isNullOrBlank()) append(", Token=\"").append(sanitize(token)).append('"')
    }

    private fun sanitize(value: String): String = value.filter { it != '"' && it != '\\' && it >= ' ' }

    private fun getText(url: String, headers: Map<String, String>): String {
        val result = fetcher.call("GET", url, headers, null)
        if (result.status !in 200..299) throw httpError(result, url)
        return result.body
    }

    private fun requestText(
        method: String,
        url: String,
        headers: Map<String, String>,
        body: String?,
    ): String {
        val result = fetcher.call(method, url, headers, body)
        if (result.status !in 200..299) throw httpError(result, url)
        return result.body
    }

    private fun httpError(result: HttpResult, url: String): IOException {
        val serverMessage = runCatching {
            val o = json.parseToJsonElement(result.body).jsonObject
            o.str("Message").ifBlank { o.str("message") }
        }.getOrDefault("")
        val detail = serverMessage.ifBlank { result.body.take(120).replace('\n', ' ').trim() }
        val hint = when (result.status) {
            401, 403 -> "用户名或密码不正确"
            else -> detail
        }
        val path = url.substringAfter("://").substringAfter('/', "")
        return IOException("HTTP ${result.status} /${path.substringBefore('?')}${if (hint.isNotBlank()) "：$hint" else ""}")
    }

    private fun JsonObject.str(key: String): String =
        this[key]?.jsonPrimitive?.contentOrNull.orEmpty()

    private fun JsonObject.longOrNull(key: String): Long? =
        this[key]?.jsonPrimitive?.longOrNull

    private fun JsonObject.intOrNull(key: String): Int? =
        this[key]?.jsonPrimitive?.intOrNull

    private fun jsonString(value: String): String = buildString {
        append('"')
        for (ch in value) {
            when (ch) {
                '\\' -> append("\\\\")
                '"' -> append("\\\"")
                '\n' -> append("\\n")
                '\r' -> append("\\r")
                '\t' -> append("\\t")
                else -> if (ch < ' ') append("\\u%04x".format(ch.code)) else append(ch)
            }
        }
        append('"')
    }

    companion object {
        private const val TICKS_PER_SECOND = 10_000_000L
        private const val DEVICE_ID = "catclawmusic-android"
        private const val APP_VERSION = "1.0.0"

        private fun pathEncode(value: String): String =
            java.net.URLEncoder.encode(value, "UTF-8").replace("+", "%20")

        private fun queryEncode(value: String): String =
            java.net.URLEncoder.encode(value, "UTF-8")
    }
}