package com.catclaw.music.kt.lxmusic

import com.catclaw.music.kt.core.diagnostic.AppLog
import com.catclaw.music.kt.lxmusic.runtime.LxEngine
import com.catclaw.music.kt.lxmusic.scripts.LxUserScriptManager
import com.catclaw.music.kt.lxmusic.store.LxSongMetaStore
import java.io.IOException
import java.util.concurrent.ConcurrentHashMap
import javax.inject.Singleton
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive

/**
 * lx 能力的 Kotlin 侧入口。
 *
 * 所有方法都在 IO 线程执行（[LxEngine] 内部是单线程串行），失败抛 [IOException]，
 * 调用方（ViewModel）负责展示错误。
 */
@Singleton
class LxMusicRepository(
    private val engine: LxEngine,
    private val metaStore: LxSongMetaStore,
    private val settings: LxSettingsStore,
    private val userScripts: LxUserScriptManager,
) {

    private val json = Json { ignoreUnknownKeys = true; isLenient = true }

    suspend fun search(
        source: String?,
        name: String,
        singer: String = "",
        page: Int = 1,
        limit: Int = 30,
    ): List<LxSongGroupResult> = withContext(Dispatchers.IO) {
        val params = buildJson(
            "name" to name,
            "singer" to singer,
            "page" to page,
            "limit" to limit,
        ).let { base ->
            if (source.isNullOrBlank() || source == SOURCE_ALL) {
                base.putStringArray("sources", settings.enabledSources.value.toList())
            } else {
                base.put("source", JsonPrimitive(source))
            }
        }
        val value = valueOf("search", params.toString())
        value.jsonArray.mapNotNull { element ->
            val obj = element.jsonObjectOrNull() ?: return@mapNotNull null
            val groupSource = obj.str("source").orEmpty()
            val songs = obj["list"]?.let { parseSongArray(groupSource, it) }.orEmpty()
            if (songs.isEmpty()) return@mapNotNull null
            LxSongGroupResult(
                source = groupSource,
                songs = songs,
                total = obj.str("total")?.toIntOrNull() ?: songs.size,
                allPage = obj.str("allPage")?.toIntOrNull() ?: 1,
                page = obj.str("page")?.toIntOrNull() ?: page,
                limit = obj.str("limit")?.toIntOrNull() ?: limit,
            )
        }
    }

    suspend fun hotSearch(source: String): List<String> = withContext(Dispatchers.IO) {
        val value = valueOf("hotSearch", buildJson("source" to source).toString())
        val list = listPayload(value)
        list.arrayOrEmpty().mapNotNull { item ->
            when (item) {
                is JsonPrimitive -> item.contentOrNull
                is JsonObject -> item.str("name") ?: item.str("keyword")
                else -> null
            }
        }.filter { it.isNotBlank() }
    }

    suspend fun tipSearch(source: String, keyword: String): List<String> = withContext(Dispatchers.IO) {
        if (keyword.isBlank()) return@withContext emptyList()
        val value = valueOf("tipSearch", buildJson("source" to source, "str" to keyword).toString())
        value.arrayOrEmpty().mapNotNull { (it as? JsonPrimitive)?.contentOrNull }.filter { it.isNotBlank() }
    }

    suspend fun leaderboardList(source: String): List<LxBoard> = withContext(Dispatchers.IO) {
        val value = valueOf("leaderboardList", buildJson("source" to source).toString())
        val list = listPayload(value)
        list.arrayOrEmpty().mapNotNull { element ->
            val obj = element.jsonObjectOrNull() ?: return@mapNotNull null
            val id = obj.str("id") ?: obj.str("bangid") ?: return@mapNotNull null
            LxBoard(id = id, name = obj.str("name").orEmpty())
        }
    }

    suspend fun leaderboardSongs(source: String, id: String, page: Int = 1): LxSongGroupResult =
        withContext(Dispatchers.IO) {
            val value = valueOf(
                "leaderboardSongs",
                buildJson("source" to source, "id" to id, "page" to page).toString(),
            )
            parseGroup(source, value, page)
        }

    suspend fun songListTags(source: String): List<LxSongListTag> = withContext(Dispatchers.IO) {
        val value = valueOf("songListTags", buildJson("source" to source).toString())
        val list = listPayload(value)
        list.arrayOrEmpty().mapNotNull { element ->
            val obj = element.jsonObjectOrNull() ?: return@mapNotNull null
            val id = obj.str("id") ?: return@mapNotNull null
            LxSongListTag(id = id, name = obj.str("name").orEmpty())
        }
    }

    suspend fun songLists(
        source: String,
        sortId: String = "hot",
        tagId: String = "",
        page: Int = 1,
    ): List<LxPlaylistItem> = withContext(Dispatchers.IO) {
        val value = valueOf(
            "songLists",
            buildJson(
                "source" to source,
                "sortId" to sortId,
                "tagId" to tagId,
                "page" to page,
            ).toString(),
        )
        val list = listPayload(value)
        list.arrayOrEmpty().mapNotNull { element -> parsePlaylistItem(element) }
    }

    /** 歌单排序项（最新/最热/推荐…）；源没有 sortList 时返回空。 */
    suspend fun songListSorts(source: String): List<LxSongListSort> = withContext(Dispatchers.IO) {
        val value = valueOf("songListSorts", buildJson("source" to source).toString())
        listPayload(value).arrayOrEmpty().mapNotNull { element ->
            val obj = element.jsonObjectOrNull() ?: return@mapNotNull null
            val id = obj.str("id") ?: obj.str("tid") ?: return@mapNotNull null
            LxSongListSort(id = id, name = obj.str("name").orEmpty().ifBlank { id })
        }
    }

    /** 搜索歌单（lx 的「搜索类型：歌单」）；多源时与歌曲搜索一样聚合返回。 */
    suspend fun searchSongLists(
        source: String?,
        keyword: String,
        page: Int = 1,
        limit: Int = 20,
    ): List<LxPlaylistGroupResult> = withContext(Dispatchers.IO) {
        if (keyword.isBlank()) return@withContext emptyList()
        val params = buildJson(
            "name" to keyword,
            "page" to page,
            "limit" to limit,
        ).let { base ->
            if (source.isNullOrBlank() || source == SOURCE_ALL) {
                base.putStringArray("sources", settings.enabledSources.value.toList())
            } else {
                base.put("source", JsonPrimitive(source))
            }
        }
        val value = valueOf("songListSearch", params.toString())
        value.arrayOrEmpty().mapNotNull { element ->
            val obj = element.jsonObjectOrNull() ?: return@mapNotNull null
            val groupSource = obj.str("source").orEmpty()
            val items = obj["list"]?.arrayOrEmpty()?.mapNotNull { parsePlaylistItem(it) }.orEmpty()
            if (items.isEmpty()) return@mapNotNull null
            val total = obj.str("total")?.toIntOrNull() ?: items.size
            LxPlaylistGroupResult(
                source = groupSource,
                items = items,
                total = total,
                allPage = obj.str("allPage")?.toIntOrNull() ?: 1,
                page = obj.str("page")?.toIntOrNull() ?: page,
                limit = obj.str("limit")?.toIntOrNull() ?: limit,
            )
        }
    }

    suspend fun songListSongs(source: String, id: String, page: Int = 1): LxSongGroupResult =
        withContext(Dispatchers.IO) {
            val value = valueOf(
                "songListSongs",
                buildJson("source" to source, "id" to id, "page" to page).toString(),
            )
            parseGroup(source, value, page)
        }

    suspend fun lyric(song: LxSong): String? = withContext(Dispatchers.IO) {
        val raw = metaStore.get(song.remoteId) ?: song.rawJson.also { metaStore.put(song.remoteId, it) }
        val value = valueOf("lyric", buildJson("source" to song.source, "musicInfo" to json.parseToJsonElement(raw)).toString())
        value.takeIf { it !is JsonPrimitive || it.contentOrNull != "" }?.toString()
    }

    suspend fun pic(song: LxSong): String? = withContext(Dispatchers.IO) {
        val raw = metaStore.get(song.remoteId) ?: song.rawJson
        val value = runCatching {
            valueOf("pic", buildJson("source" to song.source, "musicInfo" to json.parseToJsonElement(raw)).toString())
        }.getOrNull() ?: return@withContext null
        (value as? JsonPrimitive)?.contentOrNull?.takeIf { it.startsWith("http") }
    }

    /**
     * 列表/播放页封面：内存缓存 + 失败占位。
     *
     * LX 的搜索/榜单结果大多不带 `img`（kw 尤其），lx 原件是按需调 `pic` 拉图。
     * 失败过一次就记住（避免每帧重试），缓存超过上限整体清空（无持久化，重启重取）。
     */
    private val coverCache = ConcurrentHashMap<String, String>()
    private val coverMisses = ConcurrentHashMap.newKeySet<String>()

    fun coverCached(remoteId: String): String? = coverCache[remoteId]

    suspend fun coverFor(song: LxSong): String? {
        song.img?.takeIf { it.startsWith("http") }?.let {
            coverCache.putIfAbsent(song.remoteId, it)
            return it
        }
        coverCache[song.remoteId]?.let { return it }
        if (song.remoteId in coverMisses) return null
        val url = runCatching { pic(song) }.getOrNull()
        return if (url.isNullOrBlank()) {
            coverMisses.add(song.remoteId)
            null
        } else {
            if (coverCache.size > COVER_CACHE_MAX) coverCache.clear()
            coverCache[song.remoteId] = url
            url
        }
    }

    /** 歌曲在源站的详情页（复制/分享链接用）。 */
    suspend fun musicDetailUrl(song: LxSong): String? = withContext(Dispatchers.IO) {
        val raw = metaStore.get(song.remoteId) ?: song.rawJson
        val value = runCatching {
            valueOf(
                "musicDetailUrl",
                buildJson("source" to song.source, "musicInfo" to json.parseToJsonElement(raw)).toString(),
            )
        }.getOrNull() ?: return@withContext null
        (value as? JsonPrimitive)?.contentOrNull?.takeIf { it.startsWith("http") }
    }

    /**
     * 取播放直链；无用户音源脚本时抛 [IOException]（与 lx 无脚本时一致）。
     *
     * 品质按 [LxQuality.chooseCandidates] 逐档尝试（设置品质 → 歌曲可用 → 脚本声明），
     * 某一档取链失败自动换下一档；都失败才抛最后一个错误。实际品质在 [LxUrlResult.type] 返回。
     */
    suspend fun musicUrl(song: LxSong, quality: String? = null): LxUrlResult = withContext(Dispatchers.IO) {
        val raw = metaStore.get(song.remoteId) ?: song.rawJson.also { metaStore.put(song.remoteId, it) }
        val preferred = quality ?: settings.quality.value
        val scriptQualities = runCatching { userScripts.qualitiesFor(song.source) }.getOrDefault(emptySet())
        val candidates = LxQuality.chooseCandidates(preferred, song.qualities, scriptQualities)
        var lastError: Throwable? = null
        for (candidate in candidates) {
            // 1) 用户音源脚本（本项目主路径）
            val scriptUrl = runCatching { userScripts.musicUrl(song.source, raw, candidate) }.getOrNull()
            if (!scriptUrl.isNullOrBlank()) {
                if (candidate != preferred) {
                    AppLog.i(TAG, "musicUrl fallback ${LxQuality.displayName(preferred)} -> ${LxQuality.displayName(candidate)}")
                }
                return@withContext LxUrlResult(url = scriptUrl, type = candidate)
            }
            // 2) 引擎入口（对齐 lx host 路径；无脚本时它会抛 no_user_script）
            try {
                val value = valueOf(
                    "musicUrl",
                    buildJson(
                        "source" to song.source,
                        "musicInfo" to json.parseToJsonElement(raw),
                        "quality" to candidate,
                    ).toString(),
                    timeoutMs = 15_000L,
                )
                val url = when (value) {
                    is JsonPrimitive -> value.contentOrNull
                    is JsonObject -> value.str("url")
                    else -> null
                }
                if (!url.isNullOrBlank()) {
                    val type = (value as? JsonObject)?.str("type") ?: candidate
                    return@withContext LxUrlResult(url = url, type = type)
                }
            } catch (t: Throwable) {
                lastError = t
                // 没脚本时换品质没有意义，直接收尾（错误文案在 valueOf 里已转成中文提示）
                if (t is IOException && t.message == NO_USER_SCRIPT_MESSAGE) break
            }
        }
        throw (lastError as? IOException) ?: IOException("lx musicUrl 未返回 url")
    }

    /**
     * 供播放内核 / 歌词按 remoteId 还原 lx 歌曲：从 meta 缓存读原始 JSON。
     * 队列重启后 meta 仍在（lx.db），因此旧队列也能续播。
     */
    suspend fun songByRemoteId(remoteId: String): LxSong? {
        val parts = remoteId.split(':')
        if (parts.size < 3 || parts[0] != "lx") return null
        val source = parts[1]
        val raw = metaStore.get(remoteId) ?: return null
        val obj = runCatching { json.parseToJsonElement(raw).jsonObject }.getOrNull() ?: return null
        return LxSong.fromJson(source, obj)
    }

    /** 播放内核按 remoteId 刷新直链的入口。 */
    suspend fun musicUrlForRemote(remoteId: String, quality: String? = null): String? {
        val song = songByRemoteId(remoteId) ?: return null
        return runCatching { musicUrl(song, quality).url }.getOrNull()
    }

    // ───────────────────────────── 内部 ─────────────────────────────

    private suspend fun parseGroup(source: String, value: JsonElement, page: Int): LxSongGroupResult {
        val obj = value.jsonObjectOrNull() ?: return LxSongGroupResult(source, emptyList(), page = page)
        return LxSongGroupResult(
            source = obj.str("source") ?: source,
            songs = obj["list"]?.let { parseSongArray(source, it) }.orEmpty(),
            total = obj.str("total")?.toIntOrNull() ?: 0,
            allPage = obj.str("allPage")?.toIntOrNull() ?: 1,
            page = obj.str("page")?.toIntOrNull() ?: page,
            limit = obj.str("limit")?.toIntOrNull() ?: 30,
        )
    }

    private suspend fun parseSongArray(source: String, element: JsonElement): List<LxSong> {
        val songs = element.arrayOrEmpty().mapNotNull { item ->
            (item as? JsonObject)?.let { LxSong.fromJson(source, it) }
        }
        songs.forEach { metaStore.put(it.remoteId, it.rawJson) }
        return songs
    }

    /** 歌单条目：兼容「广场列表」与「搜索歌单」两套字段名。 */
    private fun parsePlaylistItem(element: JsonElement): LxPlaylistItem? {
        val obj = element.jsonObjectOrNull() ?: return null
        val id = obj.str("id") ?: return null
        return LxPlaylistItem(
            id = id,
            name = obj.str("name").orEmpty(),
            coverUrl = (obj.str("img") ?: obj.str("coverUrl") ?: obj.str("cover"))
                ?.takeIf { it.isNotBlank() },
            description = (obj.str("desc") ?: obj.str("description")).orEmpty(),
            playCount = (obj.str("playCount") ?: obj.str("play_count")).orEmpty(),
            author = obj.str("author").orEmpty(),
            songCount = (obj.str("total") ?: obj.str("songCount") ?: obj.str("count")).orEmpty(),
        )
    }

    private fun valueOf(method: String, paramsJson: String, timeoutMs: Long = 20_000L): JsonElement {
        val result = engine.call(method, paramsJson, timeoutMs)
        if (!result.ok) {
            val message = result.error ?: "lx $method failed"
            throw IOException(if (message == NO_USER_SCRIPT) NO_USER_SCRIPT_MESSAGE else message)
        }
        val valueJson = result.valueJson ?: return JsonPrimitive("")
        return runCatching { json.parseToJsonElement(valueJson) }
            .getOrElse { throw IOException("lx $method 返回无法解析: ${valueJson.take(120)}") }
    }

    private fun buildJson(vararg pairs: Pair<String, Any>): JsonObject {
        val map = LinkedHashMap<String, JsonElement>()
        pairs.forEach { (key, value) ->
            map[key] = when (value) {
                is JsonElement -> value
                is Number -> JsonPrimitive(value)
                is Boolean -> JsonPrimitive(value)
                else -> JsonPrimitive(value.toString())
            }
        }
        return JsonObject(map)
    }

    private fun JsonObject.put(key: String, value: JsonElement): JsonObject =
        JsonObject(this + (key to value))

    private fun JsonObject.putStringArray(key: String, values: List<String>): JsonObject =
        put(key, JsonArray(values.map { JsonPrimitive(it) }))

    /** 兼容 `{list:[...]}` 与裸数组两种返回。 */
    private fun listPayload(value: JsonElement): JsonElement =
        (value as? JsonObject)?.get("list") ?: value

    private fun JsonElement?.jsonObjectOrNull(): JsonObject? = this as? JsonObject

    private fun JsonElement?.arrayOrEmpty(): JsonArray = this as? JsonArray ?: JsonArray(emptyList())

    private fun JsonObject.str(key: String): String? =
        runCatching { this[key]?.jsonPrimitive?.contentOrNull }.getOrNull()

    companion object {
        const val SOURCE_ALL = "all"

        private const val TAG = "LxRepository"
        private const val COVER_CACHE_MAX = 512
        private const val NO_USER_SCRIPT = "no_user_script"
        const val NO_USER_SCRIPT_MESSAGE = "尚未导入音源脚本，无法取播放地址"
    }
}
