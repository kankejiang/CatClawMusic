package com.catclaw.music.kt.service

import android.content.Context
import com.catclaw.music.kt.ui.songid.RecognizedSong
import org.json.JSONArray
import org.json.JSONObject

/** 识曲历史：只存结果，不存录音；最多 20 条。 */
internal object RecognitionHistory {
    private const val PREFS = "song_recognition"
    private const val KEY = "history_v1"
    private const val LIMIT = 20

    data class Entry(
        val id: Long,
        val title: String,
        val artists: String,
        val album: String,
        val coverUrl: String?,
        val time: Long,
    ) {
        fun toSong(): RecognizedSong = RecognizedSong(
            id = id,
            title = title,
            artists = artists,
            album = album,
            coverUrl = coverUrl,
        )
    }

    fun record(context: Context, song: RecognizedSong) {
        if (song.id <= 0L || song.title.isBlank()) return
        val entries = list(context).filterNot { it.id == song.id }
        val next = listOf(
            Entry(
                id = song.id,
                title = song.title,
                artists = song.artists,
                album = song.album,
                coverUrl = song.coverUrl,
                time = System.currentTimeMillis(),
            ),
        ) + entries
        save(context, next.take(LIMIT))
    }

    fun list(context: Context): List<Entry> {
        val raw = prefs(context).getString(KEY, null) ?: return emptyList()
        return runCatching {
            val array = JSONArray(raw)
            buildList {
                for (i in 0 until array.length()) {
                    val item = array.optJSONObject(i) ?: continue
                    val id = item.optLong("id")
                    val title = item.optString("title")
                    if (id <= 0L || title.isBlank()) continue
                    add(
                        Entry(
                            id = id,
                            title = title,
                            artists = item.optString("artists"),
                            album = item.optString("album"),
                            coverUrl = item.optString("cover").takeIf { it.isNotBlank() },
                            time = item.optLong("time"),
                        ),
                    )
                }
            }
        }.getOrDefault(emptyList())
    }

    fun clear(context: Context) {
        prefs(context).edit().remove(KEY).apply()
    }

    private fun save(context: Context, entries: List<Entry>) {
        val array = JSONArray()
        entries.forEach { entry ->
            array.put(
                JSONObject().apply {
                    put("id", entry.id)
                    put("title", entry.title)
                    put("artists", entry.artists)
                    put("album", entry.album)
                    put("cover", entry.coverUrl.orEmpty())
                    put("time", entry.time)
                },
            )
        }
        prefs(context).edit().putString(KEY, array.toString()).apply()
    }

    private fun prefs(context: Context) =
        context.applicationContext.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
}
