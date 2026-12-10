package com.catclaw.music.kt.ui.songid

import java.io.IOException
import java.util.UUID
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.FormBody
import okhttp3.OkHttpClient
import okhttp3.Request
import org.json.JSONArray
import org.json.JSONObject

internal data class RecognizedSong(
    val id: Long,
    val title: String,
    val artists: String,
    val album: String,
    val coverUrl: String?,
)

/**
 * 网易云官方「听歌识曲」端点。
 *
 * 它接收的不是音频文件，而是 AFP 指纹（rawdata）；指纹由 assets/afp 里的 WASM 生成。
 * 这个端点不需要登录态，也不需要 eapi/weapi 加密。
 */
internal class NeteaseAudioMatcher(
    private val client: OkHttpClient = OkHttpClient.Builder()
        .connectTimeout(10, TimeUnit.SECONDS)
        .readTimeout(15, TimeUnit.SECONDS)
        .build(),
) {
    suspend fun match(rawData: String): Result<RecognizedSong?> = withContext(Dispatchers.IO) {
        runCatching {
            require(rawData.isNotBlank()) { "指纹为空" }
            val body = FormBody.Builder()
                .add("sessionId", UUID.randomUUID().toString().replace("-", "").take(16))
                .add("algorithmCode", "shazam_v2")
                .add("duration", "6")
                .add("rawdata", rawData)
                .add("times", "1")
                .add("decrypt", "1")
                .build()
            val request = Request.Builder()
                .url(ENDPOINT)
                .post(body)
                .header("Accept", "application/json")
                .header("Referer", "https://music.163.com/")
                .header("User-Agent", "Mozilla/5.0")
                .build()
            client.newCall(request).execute().use { response ->
                if (!response.isSuccessful) throw IOException("网易云识曲 HTTP ${response.code}")
                val root = JSONObject(response.body?.string().orEmpty())
                if (root.optInt("code") != 200) throw IOException("网易云识曲返回 ${root.optInt("code")}")
                parse(root)
            }
        }
    }

    private fun parse(root: JSONObject): RecognizedSong? {
        val data = root.optJSONObject("data") ?: return null
        val result = data.optJSONArray("result") ?: return null
        val first = result.optJSONObject(0) ?: return null
        val song = first.optJSONObject("song") ?: return null
        val id = song.optLong("id")
        val name = song.optString("name")
        if (id <= 0L || name.isBlank()) return null
        val artists = song.optJSONArray("artists").names().joinToString("/")
        val album = song.optJSONObject("album")
        return RecognizedSong(
            id = id,
            title = name,
            artists = artists.ifBlank { "未知歌手" },
            album = album?.optString("name").orEmpty(),
            coverUrl = album?.optString("picUrl")?.takeIf { it.startsWith("http") },
        )
    }

    private fun JSONArray?.names(): List<String> {
        if (this == null) return emptyList()
        return buildList {
            for (i in 0 until length()) {
                val artist = optJSONObject(i) ?: continue
                artist.optString("name").takeIf { it.isNotBlank() }?.let(::add)
            }
        }
    }

    private companion object {
        const val ENDPOINT = "https://interface.music.163.com/api/music/audio/match"
    }
}
