package com.catclaw.music.kt.lxmusic

import com.catclaw.music.kt.core.model.ProtocolType
import com.catclaw.music.kt.core.model.Song
import com.catclaw.music.kt.core.model.SongSource
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonPrimitive

/**
 * lx `MusicInfo`（旧的扁平结构）在 Kotlin 侧的投影。
 *
 * [rawJson] 保留原始对象：取链/歌词要还给它（lx 源实现按字段名读 hash/copyrightId 等）。
 */
data class LxSong(
    val source: String,
    val songId: String,
    val name: String,
    val singer: String,
    val albumName: String,
    val albumId: String,
    val interval: String,
    val img: String?,
    val typesJson: String,
    val rawJson: String,
) {
    val remoteId: String get() = "lx:$source:$songId"

    /** 源返回的可用音质（flac24bit > flac > 320k > 128k），用于列表徽标与取链降级。 */
    val qualities: List<String> by lazy { LxQuality.parseTypes(typesJson) }

    val durationSeconds: Int
        get() {
            if (interval.isBlank() || interval == "--/--") return 0
            val parts = interval.split(':')
            if (parts.size < 2) return 0
            val minutes = parts[parts.size - 2].toIntOrNull() ?: return 0
            val seconds = parts[parts.size - 1].toIntOrNull() ?: return 0
            return minutes * 60 + seconds
        }

    /** 映射到播放队列模型：id 用负数，避免与本地自增 id 冲突（与网易云映射一致）。 */
    fun toQueueSong(): Song {
        val hashed = kotlin.math.abs(remoteId.hashCode().toLong()).mod(1_000_000_000L)
        return Song(
            id = -(hashed.toInt() + 2),
            title = name,
            artist = singer,
            album = albumName,
            durationSeconds = durationSeconds,
            filePath = "lx://$source/$songId",
            coverArtPath = img,
            source = SongSource.WebDAV,
            protocol = ProtocolType.WebDAV,
            remoteId = remoteId,
            remoteCoverPath = img,
        )
    }

    companion object {
        /** 从 lx 源返回的扁平对象解析；缺字段时保持空串而不是抛异常。 */
        fun fromJson(source: String, obj: JsonObject): LxSong? {
            val songId = obj.string("songmid") ?: obj.string("songId") ?: return null
            return LxSong(
                source = obj.string("source") ?: source,
                songId = songId,
                name = obj.string("name").orEmpty(),
                singer = obj.string("singer").orEmpty(),
                albumName = obj.string("albumName").orEmpty(),
                albumId = obj.string("albumId").orEmpty(),
                interval = obj.string("interval").orEmpty(),
                img = obj.string("img")?.takeIf { it.isNotBlank() },
                typesJson = obj["types"]?.toString() ?: "[]",
                rawJson = obj.toString(),
            )
        }

        private fun JsonObject.string(key: String): String? =
            runCatching { this[key]?.jsonPrimitive?.contentOrNull }.getOrNull()
    }
}

/** 搜索/榜单/歌单的统一分组。 */
data class LxSongGroupResult(
    val source: String,
    val songs: List<LxSong>,
    val total: Int = 0,
    val allPage: Int = 1,
    val page: Int = 1,
    val limit: Int = 30,
)

/** 榜单（lx 的 leaderboard.list 项）。 */
data class LxBoard(val id: String, val name: String)

/** 歌单（lx 的 songList.list 项）。 */
data class LxPlaylistItem(
    val id: String,
    val name: String,
    val coverUrl: String? = null,
    val description: String = "",
    val playCount: String = "",
    /** 歌单作者（搜索歌单时源里会给 author） */
    val author: String = "",
    /** 歌单内歌曲数（广场列表里叫 total/songCount） */
    val songCount: String = "",
)

/** 歌单排序项（最新/最热/推荐……）。 */
data class LxSongListSort(val id: String, val name: String)

/** 搜索歌单的结果分组（与歌曲搜索同构，方便 UI 复用分页）。 */
data class LxPlaylistGroupResult(
    val source: String,
    val items: List<LxPlaylistItem>,
    val total: Int = 0,
    val allPage: Int = 1,
    val page: Int = 1,
    val limit: Int = 20,
)

/** 歌单分类标签。 */
data class LxSongListTag(val id: String, val name: String)

/** 取链结果。 */
data class LxUrlResult(val url: String, val type: String = "128k")
