package com.catclaw.music.kt.data.download

import android.content.Context
import com.catclaw.music.kt.core.diagnostic.AppLog
import dagger.hilt.android.qualifiers.ApplicationContext
import javax.inject.Inject
import javax.inject.Singleton
import org.json.JSONArray
import org.json.JSONObject

/**
 * 下载任务持久化（重启后列表不再清空）。
 *
 * 任务表本身是内存态（进度回调高频），这里只在「已完成集合」发生变化时写一次
 * `catclaw_download_tasks`，重启后把已完成的行还原回来。
 *
 * 为什么只存 Done：下载中的任务靠内存里的原始 `Song`（签名直链 / LX 取链结果）续传，
 * 进程重启后直链通常已过期，原样回填只会得到点不动的死行；已完成只用于展示、删除、
 * 加入音乐库/歌曲信息，这些只需要文件名与元数据。
 */
@Singleton
class DownloadTaskStore @Inject constructor(
    @ApplicationContext private val context: Context,
) {

    private val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    fun loadDone(): List<DownloadTask> = runCatching {
        val raw = prefs.getString(KEY_TASKS, null) ?: return emptyList()
        val array = JSONArray(raw)
        buildList {
            for (i in 0 until array.length()) {
                val obj = array.optJSONObject(i) ?: continue
                val songId = obj.optInt("songId", 0)
                if (songId == 0) continue
                add(
                    DownloadTask(
                        songId = songId,
                        title = obj.optString("title"),
                        fileName = obj.optString("fileName"),
                        downloaded = obj.optLong("total", 0L),
                        total = obj.optLong("total", 0L),
                        state = DownloadState.Done,
                        artist = obj.optString("artist"),
                        coverPath = obj.optString("coverPath").takeIf { it.isNotBlank() },
                        format = obj.optString("format"),
                    ),
                )
            }
        }
    }.onFailure { AppLog.w(TAG, "loadDone failed: ${it.message}") }
        .getOrDefault(emptyList())

    fun saveDone(tasks: List<DownloadTask>) {
        runCatching {
            val array = JSONArray()
            for (task in tasks) {
                array.put(
                    JSONObject().apply {
                        put("songId", task.songId)
                        put("title", task.title)
                        put("fileName", task.fileName)
                        put("total", task.total)
                        put("artist", task.artist)
                        put("coverPath", task.coverPath.orEmpty())
                        put("format", task.format)
                    },
                )
            }
            prefs.edit().putString(KEY_TASKS, array.toString()).apply()
        }.onFailure { AppLog.w(TAG, "saveDone failed: ${it.message}") }
    }

    private companion object {
        const val TAG = "DownloadTaskStore"
        const val PREFS = "catclaw_download_tasks"
        const val KEY_TASKS = "done_tasks"
    }
}
