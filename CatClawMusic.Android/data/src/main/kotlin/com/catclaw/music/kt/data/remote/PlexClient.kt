package com.catclaw.music.kt.data.remote

import com.catclaw.music.kt.core.model.ConnectionProfile
import java.io.IOException
import java.util.concurrent.TimeUnit
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.longOrNull
import okhttp3.MediaType.Companion.toMediaTypeOrNull
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody

/**
 * 访问 plex.tv 云端的取数口子。
 *
 * 服务器的请求走 [UrlHttpFetcher]（套 [com.catclaw.music.kt.core.net.RemoteHttp] 的自签证书策略），
 * 但 plex.tv 是公网，必须用**正常校验证书**的 client —— 不能把「信任所有证书」带到公网上。
 */
object PlexCloudFetcher : HttpFetcher {
    private val client = OkHttpClient.Builder()
        .connectTimeout(10, TimeUnit.SECONDS)
        .readTimeout(20, TimeUnit.SECONDS)
        .callTimeout(25, TimeUnit.SECONDS)
        .followRedirects(true)
        .build()

    override fun call(
        method: String,
        url: String,
        headers: Map<String, String>,
        body: String?,
    ): HttpResult {
        val contentType = headers.entries.firstOrNull { it.key.equals("Content-Type", true) }?.value
        val requestBody = body?.toRequestBody(contentType?.toMediaTypeOrNull())
        val request = Request.Builder()
            .url(url)
            .method(method, requestBody)
            .apply { headers.forEach { (k, v) -> header(k, v) } }
            .build()
        client.newCall(request).execute().use { response ->
            return HttpResult(response.code, response.header("Location"), response.body?.string().orEmpty())
        }
    }
}

/**
 * Plex Media Server 客户端（X-Plex-Token 体系，与 Emby/Jellyfin 那套 MediaBrowser 完全不同）。
 *
 * ## 地址与认证
 * - 服务器地址就是 `http://host:32400`，`X-Plex-Token` 放在请求头（或 query）里。
 * - Token 两条路拿：
 *   1. 用户名 + 密码 → `POST https://plex.tv/users/sign_in.json` 换 `authToken`（需要联网）；
 *   2. 用户名留空、密码栏填 `X-Plex-Token` → 直接当 token 用（第三方登录账号走这条）。
 * - 播放/封面地址把 `X-Plex-Token` 放 query 里，ExoPlayer 与封面加载器才能直接取。
 *
 * ## 曲目
 * 先 `GET /library/sections` 找 `type=artist` 的音乐库，再逐库取曲目：
 * 优先 `GET /library/sections/{key}/all?type=10`（Plex 的 track 类型）；
 * 如果服务端没按类型过滤、只回了艺人目录，则退回「艺人 → 专辑 → 曲目」逐层 `/children`。
 * 响应要求 `Accept: application/json`（不带的话 Plex 默认回 XML）。
 *
 * 全部方法是阻塞的：调用方负责放到 IO 线程上。
 */
class PlexClient(
    private val profile: ConnectionProfile,
    private val fetcher: HttpFetcher = UrlHttpFetcher,
    private val cloud: HttpFetcher = PlexCloudFetcher,
) {

    data class Ping(val ok: Boolean, val message: String, val version: String = "")

    data class Identity(val machineIdentifier: String, val version: String, val name: String = "")

    data class Section(val key: String, val title: String, val type: String)

    private val json = Json { ignoreUnknownKeys = true; isLenient = true }

    private val base: String get() = profile.baseUrl().trimEnd('/')

    @Volatile
    private var tokenCache: String? = null

    /** 拿 token：用户名留空 → 密码栏里是 X-Plex-Token；否则用账号密码找 plex.tv 换 authToken */
    fun resolveToken(): String {
        tokenCache?.let { return it }
        val user = profile.userName.trim()
        if (user.isEmpty()) {
            val pasted = profile.password.trim()
            if (pasted.isBlank()) throw IOException("请填写 Plex 账号密码；或用第三方账号登录时，用户名留空、密码栏填 X-Plex-Token")
            tokenCache = pasted
            return pasted
        }
        val result = cloud.call(
            method = "POST",
            url = "https://plex.tv/users/sign_in.json",
            headers = buildMap {
                put("Content-Type", "application/x-www-form-urlencoded")
                put("Accept", "application/json")
                putAll(clientHeaders(null))
            },
            body = "user[login]=${formEncode(user)}&user[password]=${formEncode(profile.password)}",
        )
        if (result.status !in 200..299) {
            val hint = when (result.status) {
                401, 403 -> "账号或密码不正确"
                422 -> "账号或密码不正确"
                else -> result.body.take(100).replace('\n', ' ').trim()
            }
            throw IOException(
                "Plex 账号登录失败（HTTP ${result.status}${if (hint.isNotBlank()) "：$hint" else ""}）；" +
                    "用 Google/Apple 登录的账号请在密码栏填 X-Plex-Token、用户名留空",
            )
        }
        val token = runCatching {
            json.parseToJsonElement(result.body).jsonObject["user"]
                ?.jsonObject?.get("authToken")?.jsonPrimitive?.contentOrNull
        }.getOrNull().orEmpty()
        if (token.isBlank()) throw IOException("Plex 登录响应里没有 authToken")
        tokenCache = token
        return token
    }

    fun identity(): Identity {
        val container = getContainer("$base/identity", null)
        val id = container.str("machineIdentifier")
        val version = container.str("version")
        if (id.isBlank() && version.isBlank()) throw IOException("不是 Plex 服务器响应")
        return Identity(machineIdentifier = id, version = version, name = container.str("name"))
    }

    fun ping(): Ping = try {
        val id = identity()
        val token = resolveToken()
        sections(token) // 认证校验：token 不对这里会 401
        Ping(true, "ok", listOf("Plex", id.version).filter { it.isNotBlank() }.joinToString(" "))
    } catch (e: IOException) {
        Ping(ok = false, message = e.message ?: "unreachable")
    } catch (e: IllegalArgumentException) {
        Ping(ok = false, message = "不是 Plex 响应")
    }

    fun sections(token: String): List<Section> {
        val container = getContainer("$base/library/sections", token)
        return container.array("Directory").mapNotNull { d ->
            val key = d.str("key")
            if (key.isBlank()) null else Section(key = key, title = d.str("title"), type = d.str("type"))
        }
    }

    /** 音乐库：Plex 的音乐分区类型是 `artist`（媒体类型名，不是 `music`） */
    fun musicSections(token: String): List<Section> =
        sections(token).filter { it.type.equals("artist", ignoreCase = true) || it.type.equals("music", ignoreCase = true) }

    /** 拉一个音乐库里的全部曲目 */
    fun allTracks(
        sectionKey: String,
        token: String,
        pageSize: Int = 200,
        maxPages: Int = 200,
        onPage: (done: Int, total: Int) -> Unit = { _, _ -> },
    ): List<RemoteTrack> {
        val direct = tracksWithTypeFilter(sectionKey, token, pageSize, maxPages, onPage)
        if (direct != null) return direct
        return tracksViaHierarchy(sectionKey, token)
    }

    /** 优先 `?type=10` 一把取曲目；返回 null 表示服务端没按类型过滤（拿到的是艺人目录），交给逐层兜底 */
    private fun tracksWithTypeFilter(
        sectionKey: String,
        token: String,
        pageSize: Int,
        maxPages: Int,
        onPage: (done: Int, total: Int) -> Unit,
    ): List<RemoteTrack>? {
        val acc = ArrayList<RemoteTrack>()
        var start = 0
        for (page in 0 until maxPages) {
            val url = "$base/library/sections/${pathEncode(sectionKey)}/all?type=10" +
                "&X-Plex-Container-Start=$start&X-Plex-Container-Size=$pageSize"
            val container = getContainer(url, token)
            val items = container.array("Metadata")
            if (items.isEmpty()) {
                if (page == 0 && container.array("Directory").isNotEmpty()) return null
                break
            }
            val tracks = items.mapNotNull { item -> track(item, token) }
            // 有内容但一首曲目都解析不出 → 说明返回的不是 track 列表（如专辑/艺人），走兜底
            if (page == 0 && tracks.isEmpty()) return null
            acc += tracks
            start += items.size
            val total = container.int("totalSize").takeIf { it > 0 } ?: container.int("total")
            onPage(acc.size, maxOf(total, acc.size))
            if (items.size < pageSize) break
            if (total > 0 && start >= total) break
        }
        return acc
    }

    /** 兜底：艺人 → 专辑 → 曲目（`/library/metadata/{ratingKey}/children` 逐层下钻） */
    private fun tracksViaHierarchy(sectionKey: String, token: String): List<RemoteTrack> {
        val acc = ArrayList<RemoteTrack>()
        var start = 0
        val pageSize = 200
        for (page in 0 until 200) {
            val container = getContainer(
                "$base/library/sections/${pathEncode(sectionKey)}/all" +
                    "?X-Plex-Container-Start=$start&X-Plex-Container-Size=$pageSize",
                token,
            )
            val artists = container.items()
            if (artists.isEmpty()) break
            for (artist in artists) {
                val artistKey = artist.str("ratingKey").ifBlank { artist.str("key") }
                if (artistKey.isBlank()) continue
                for (album in childrenOf(artistKey, token)) {
                    val albumKey = album.str("ratingKey").ifBlank { album.str("key") }
                    if (albumKey.isBlank()) continue
                    val tracks = childrenOf(albumKey, token).mapNotNull { track(it, token) }
                    if (tracks.isEmpty()) {
                        // 个别服务端把曲目直接挂在艺人下面：上面一层拿到的就是曲目
                        track(album, token)?.let { acc += it }
                    } else {
                        acc += tracks
                    }
                }
            }
            start += artists.size
            val total = container.int("totalSize").takeIf { it > 0 } ?: container.int("total")
            if (artists.size < pageSize || (total > 0 && start >= total)) break
        }
        return acc.distinctBy { it.remoteId }
    }

    private fun childrenOf(ratingKeyOrPath: String, token: String): List<JsonObject> {
        val path = if (ratingKeyOrPath.startsWith("/")) {
            ratingKeyOrPath.trimEnd('/') + "/children"
        } else {
            "/library/metadata/$ratingKeyOrPath/children"
        }
        return getContainer("$base$path", token).items()
    }

    private fun track(o: JsonObject, token: String): RemoteTrack? {
        val ratingKey = o.str("ratingKey")
        val media = (o["Media"] as? JsonArray)?.firstOrNull() as? JsonObject
        val part = (media?.get("Part") as? JsonArray)?.firstOrNull() as? JsonObject
        val partKey = part?.str("key").orEmpty()
        if (ratingKey.isBlank() || partKey.isBlank()) return null
        val ms = o.long("duration")
        val thumb = o.str("parentThumb").ifBlank { o.str("thumb") }.ifBlank { o.str("grandparentThumb") }
        return RemoteTrack(
            remoteId = ratingKey,
            title = o.str("title"),
            artist = o.str("grandparentTitle").ifBlank { o.str("originalTitle") },
            album = o.str("parentTitle"),
            durationSeconds = (ms / 1000).toInt(),
            streamUrl = withToken(plexUrl(partKey), token),
            coverArtUrl = thumb.takeIf { it.isNotBlank() }?.let { withToken(plexUrl(it), token) },
            sizeBytes = part?.long("size") ?: 0L,
            bitrateKbps = media?.int("bitrate") ?: 0,
        )
    }

    private fun clientHeaders(token: String?): Map<String, String> = buildMap {
        put("Accept", "application/json")
        put("X-Plex-Product", "CatClawMusic")
        put("X-Plex-Version", "1.0.0")
        put("X-Plex-Client-Identifier", CLIENT_ID)
        put("X-Plex-Device", "Android")
        put("X-Plex-Device-Name", "CatClawMusic Android")
        put("X-Plex-Platform", "Android")
        if (!token.isNullOrBlank()) put("X-Plex-Token", token)
    }

    /** Plex 的 JSON 顶层可能是 `{"MediaContainer":{...}}`，测试/个别接口也可能直接给容器本身 */
    private fun getContainer(url: String, token: String?): JsonObject {
        val result = fetcher.call("GET", url, clientHeaders(token), null)
        if (result.status !in 200..299) {
            val hint = when (result.status) {
                401 -> "X-Plex-Token 无效或已过期"
                else -> result.body.take(100).replace('\n', ' ').trim()
            }
            val path = url.substringBefore('?').removePrefix(base)
            throw IOException("HTTP ${result.status} $path${if (hint.isNotBlank()) "：$hint" else ""}")
        }
        val root = json.parseToJsonElement(result.body).jsonObject
        return (root["MediaContainer"] as? JsonObject) ?: root
    }

    private fun plexUrl(pathOrUrl: String): String =
        if (pathOrUrl.startsWith("http://", ignoreCase = true) || pathOrUrl.startsWith("https://", ignoreCase = true)) {
            pathOrUrl
        } else {
            "$base/${pathOrUrl.trimStart('/')}"
        }

    private fun withToken(url: String, token: String): String {
        val sep = if (url.contains('?')) "&" else "?"
        return "$url${sep}X-Plex-Token=${queryEncode(token)}"
    }

    private fun JsonObject.str(key: String): String =
        this[key]?.let { el ->
            // 有的字段可能给成数字/布尔
            runCatching { el.jsonPrimitive.contentOrNull }.getOrNull()
        }.orEmpty()

    private fun JsonObject.int(key: String): Int = this[key]?.let { runCatching { it.jsonPrimitive.intOrNull }.getOrNull() } ?: 0

    private fun JsonObject.long(key: String): Long = this[key]?.let { runCatching { it.jsonPrimitive.longOrNull }.getOrNull() } ?: 0L

    /** 宽松数组：Plex 只有一项时也可能直接把对象放在键上（与 Subsonic 同类坑） */
    private fun JsonObject.array(key: String): List<JsonObject> = when (val el = this[key]) {
        is JsonArray -> el.mapNotNull { it as? JsonObject }
        is JsonObject -> listOf(el)
        else -> emptyList()
    }

    /** `Metadata` 与 `Directory` 都可能是条目列表，统一取出来 */
    private fun JsonObject.items(): List<JsonObject> = array("Metadata") + array("Directory")

    private fun formEncode(value: String): String = java.net.URLEncoder.encode(value, "UTF-8")

    private fun pathEncode(value: String): String =
        java.net.URLEncoder.encode(value, "UTF-8").replace("+", "%20")

    private fun queryEncode(value: String): String = java.net.URLEncoder.encode(value, "UTF-8")

    private companion object {
        const val CLIENT_ID = "catclawmusic-android"
    }
}