package com.catclaw.music.kt.data.download

import android.content.Context
import com.catclaw.music.kt.core.diagnostic.AppLog
import com.catclaw.music.kt.core.download.DownloadGate
import com.catclaw.music.kt.core.download.RangeDownloader
import com.catclaw.music.kt.core.model.Song
import com.catclaw.music.kt.data.db.CatClawDatabase
import com.catclaw.music.kt.data.db.entity.CachedSongEntity
import dagger.hilt.android.qualifiers.ApplicationContext
import java.io.File
import javax.inject.Inject
import javax.inject.Singleton
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch

/** 与 C# `DownloadStatus` 对齐的几档（`Canceled` 本端不落行：取消即从列表移除） */
enum class DownloadState { Queued, Running, Paused, Done, Failed }

data class DownloadTask(
    val songId: Int,
    val title: String,
    val fileName: String,
    val downloaded: Long,
    val total: Long,
    val state: DownloadState,
    val artist: String = "",
    val coverPath: String? = null,
    val format: String = "",
)

/**
 * 远程曲下载到应用私有的 downloads 目录，完成后在 CachedSongs 记账
 * （该表在 C# 侧就是「网络曲 → 本地文件」的映射，供缓存大小与清空缓存用，
 * 不参与选路：播放仍然走远程 URL，与 MAUI 行为一致）。
 */
@Singleton
class MusicDownloader @Inject constructor(
    @ApplicationContext private val context: Context,
    private val db: CatClawDatabase,
    private val settings: DownloadSettings,
    private val libraryScanner: com.catclaw.music.kt.data.library.LibraryScanner,
    private val taskStore: DownloadTaskStore,
) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    /** 收尾只摘自己那一份，理由见 [JobTable] */
    private val jobs = JobTable<Int>()

    private val directory: File
        get() = PublicMusicDir.ensure(context)

    // 限速走 provider：设置页改完，正在下的任务下一个数据块就按新速率走（与 C# 同一条语义）
    private val downloader = RangeDownloader(directory, bytesPerSecond = settings::speedBytesPerSecond)

    /** 并发闸门：每首歌一个 job，所以每个 job 开工前先在闸门这儿取名额（上限见 `DownloadGate`） */
    private val gate = DownloadGate(settings.concurrent)

    /** 设置页改并发上限：立刻生效（调高会唤醒排队中的任务，见 `DownloadGate.setLimit`） */
    fun setConcurrent(value: Int) {
        settings.concurrent = value
        gate.setLimit(settings.concurrent)
    }

    /** 下载目录的绝对路径，供设置页展示 */
    fun directoryPath(): String = directory.absolutePath

    /**
     * 把旧版本留在私有目录的下载文件迁到公共目录，并同步 `CachedSongs.LocalPath`。
     *
     * @return 成功迁移数 to 失败数（失败逐条跳过，不中断整体迁移）
     */
    suspend fun migrateLegacyDownloads(): Pair<Int, Int> {
        val legacy = File(context.getExternalFilesDir(null), "downloads")
        if (!legacy.exists()) return 0 to 0
        val target = directory
        var moved = 0
        var failed = 0
        legacy.listFiles()?.forEach { file ->
            if (!file.isFile || file.name.endsWith(".part")) return@forEach
            val dest = File(target, file.name)
            val ok = runCatching {
                if (dest.exists()) {
                    false
                } else {
                    file.copyTo(dest, overwrite = false)
                    file.delete()
                    true
                }
            }.getOrDefault(false)
            if (ok) {
                moved++
                db.libraryDao().updateCachedPath(file.absolutePath, dest.absolutePath)
                PublicMusicDir.scan(context, dest)
            } else {
                failed++
            }
        }
        return moved to failed
    }

    /** 下载目录占用（含未完成的任务） */
    fun directorySizeBytes(): Long = runCatching {
        directory.walkTopDown().filter { it.isFile }.sumOf { it.length() }
    }.getOrDefault(0L)

    /** 任务表只经这一处写；为什么不让它散着写见 [DownloadTaskRegistry] */
    private val registry = DownloadTaskRegistry { songIdIn(cancelled, it) }
    val tasks = registry.tasks

    init {
        // 重启后把已完成的下载行还原出来（下载中的任务没有可续传的直链，只保留完成态）
        registry.restore(taskStore.loadDone())
        scope.launch {
            var lastSignature: String? = null
            registry.tasks.collect { list ->
                val done = list.filter { it.state == DownloadState.Done }
                val signature = done.joinToString("|") { "${it.songId}:${it.title}:${it.total}" }
                if (signature != lastSignature) {
                    lastSignature = signature
                    taskStore.saveDone(done)
                }
            }
        }
    }

    val cachedSongIds = db.libraryDao().observeCachedSongIds()

    /**
     * 排队时按 songId 记住 Song：重试与「删除（含文件）」都要拿得回原来的直链与文件名。
     *
     * 任务表是内存态（进程死了就空），这份映射和它同生同死，不去库里重建 ——
     * 远程曲的 FilePath 是**带签名的临时地址**，从库里读出来重试大概率已经失效。
     */
    private val songsById = mutableMapOf<Int, Song>()

    /** 已取消的 songId：挡掉取消之后才到达的最后几次进度回调（否则那一行会复活成"下载中"） */
    private val cancelled = mutableSetOf<Int>()

    private fun makeTask(
        song: Song,
        fileName: String,
        done: Long,
        total: Long,
        state: DownloadState,
    ): DownloadTask = DownloadTask(
        songId = song.id,
        title = song.title,
        fileName = fileName,
        downloaded = done,
        total = total,
        state = state,
        artist = song.artist,
        coverPath = song.coverArtPath,
        format = fileName.substringAfterLast('.', "").uppercase(),
    )

    fun enqueue(song: Song) {
        if (jobs.isActive(song.id)) return
        if (urlOf(song) == null) return
        val fileName = fileNameFor(song)
        songsById[song.id] = song
        clearCancelled(song.id)
        // 先记「排队中」而不是「下载中」：并发上限之外的任务会在这儿等名额，
        // 记成下载中的话界面显示进度 0 却写着正在下载，看着像卡住了
        replace(makeTask(song, fileName, 0, 0, DownloadState.Queued))
        AppLog.d(TAG, "enqueue song=${song.id} file=$fileName url=${urlOf(song)?.take(140)}")
        val job = scope.launch {
            var holding = false
            try {
                gate.acquire()
                holding = true
                // 排队期间可能已经被暂停或取消：拿到名额后先看一眼，别白开一次请求
                if (isPaused(song.id) || songIdIn(cancelled, song.id)) return@launch
                replace(makeTask(song, fileName, 0, 0, DownloadState.Running))
                val result = downloader.download(fileName, urlOf(song)!!) { done, total ->
                    // cancel 是异步的：pause 写下 Paused 之后最后一批进度回调还可能到达，
                    // 这里再写 Running 会让页面上的「已暂停」闪回「下载中」
                    if (isPaused(song.id)) return@download
                    replace(makeTask(song, fileName, done, total, DownloadState.Running))
                }
                upsert(song.id, fileName, result.file.length())
                PublicMusicDir.scan(context, result.file)
                replace(makeTask(song, fileName, result.totalBytes, result.totalBytes, DownloadState.Done))
            } catch (e: CancellationException) {
                // 暂停/取消由调用方改状态。`runCatching` 会把 CancellationException 一起吞成失败，
                // 真机上表现成：点「暂停」，那一行写着「下载失败」
                throw e
            } catch (e: Exception) {
                AppLog.w(TAG, "download failed song=${song.id} file=$fileName: ${e.javaClass.simpleName}: ${e.message}")
                replace(makeTask(song, fileName, 0, 0, DownloadState.Failed))
            } finally {
                // 只有真拿到名额才交还：排队时被暂停/取消的，名额根本没占上
                if (holding) gate.release()
                // 认货再摘：这一格可能已经被 pause→resume 换成新任务了
                coroutineContext[Job]?.let { jobs.release(song.id, it) }
            }
        }
        jobs.put(song.id, job)
    }

    private fun isPaused(songId: Int): Boolean =
        registry.find(songId)?.state == DownloadState.Paused

    /** 「继续」/「重试」：任务还留在列表里，靠排队时记下的 Song 重新入队；`.part` 在就是断点续传 */
    fun resume(songId: Int) {
        songsById[songId]?.let { enqueue(it) }
    }

    /**
     * 「暂停」：停掉 Job 但**保留任务行与已下字节**。
     *
     * 已下量不能清零 —— RangeDownloader 留着 `.part`，进度条退回 0 会让人以为白下了。
     */
    fun pause(songId: Int) {
        jobs.cancel(songId)
        val task = registry.find(songId) ?: return
        replace(task.copy(state = DownloadState.Paused))
    }

    /** 从列表里去掉这条任务；不动文件，也不动 `.part` */
    fun dismiss(songId: Int) {
        cancel(songId)
        songsById.remove(songId)
    }

    /** 删掉已下载的文件并撤掉 CachedSongs 记账；任务一并从列表去掉 */
    fun deleteFile(songId: Int) {
        val fileName = registry.find(songId)?.fileName
        cancel(songId)
        songsById.remove(songId)
        scope.launch {
            if (fileName != null) runCatching { File(directory, fileName).delete() }
            db.libraryDao().removeCached(songId)
        }
    }

    /** 取消：RangeDownloader 会保留 .part，下次 enqueue 从断点续 */
    fun cancel(songId: Int) {
        jobs.cancel(songId)
        markCancelled(songId)
        registry.remove(songId)
    }

    /**
     * 「加入音乐库」：把已完成的下载文件登记进本地曲库（免整库扫描）。
     * 复用 [LibraryScanner.importFile]，已存在同路径时按 upsert 处理。
     */
    suspend fun addToLibrary(songId: Int): Int? {
        val task = registry.find(songId) ?: return null
        if (task.state != DownloadState.Done) return null
        val file = File(directory, task.fileName)
        if (!file.isFile) return null
        PublicMusicDir.scan(context, file)
        return libraryScanner.importFile(file.absolutePath)
    }

    suspend fun clearCache() {
        db.libraryDao().cachedSongs().forEach { entry ->
            val file = File(entry.localPath)
            if (file.canonicalPath.startsWith(directory.canonicalPath)) runCatching { file.delete() }
        }
        db.libraryDao().clearCached()
        registry.clear()
    }

    private fun urlOf(song: Song): String? =
        song.filePath.takeIf { it.startsWith("http", ignoreCase = true) }

    private fun fileNameFor(song: Song): String {
        val path = song.filePath.substringBefore('?')
        val pathExt = path.substringAfterLast('.', "").lowercase()
        // 音源脚本给的多是 .../kw.php?type=mp3 这类无扩展名直链：从 query 或默认 mp3 补，
        // 否则会把文件存成 .php，媒体库/播放器都认不出来。
        val extension = pathExt.takeIf { it in AUDIO_EXTENSIONS }
            ?: queryAudioExtension(song.filePath)
            ?: "mp3"
        val safe = song.title.filter { !"\"#%&*/:<=>?\\^|".contains(it) }.take(60).ifBlank { "song" }
        return "${song.id}_$safe.$extension"
    }

    private fun queryAudioExtension(url: String): String? {
        val query = url.substringAfter('?', "")
        if (query.isBlank()) return null
        for (pair in query.split('&')) {
            val key = pair.substringBefore('=').lowercase()
            val value = pair.substringAfter('=', "").lowercase()
            if (key in AUDIO_EXT_QUERY_KEYS && value in AUDIO_EXTENSIONS) return value
        }
        return null
    }

    private fun replace(task: DownloadTask) {
        // 取消之后 socket 上可能还有最后几次回调没走完，它们会把这一行重新"复活"成下载中
        registry.replace(task)
    }

    private fun songIdIn(set: MutableSet<Int>, songId: Int): Boolean = synchronized(set) { songId in set }

    private fun markCancelled(songId: Int) = synchronized(cancelled) { cancelled.add(songId) }

    private fun clearCancelled(songId: Int) = synchronized(cancelled) { cancelled.remove(songId) }

    private fun upsert(songId: Int, fileName: String, size: Long) {
        scope.launch {
            db.libraryDao().upsertCached(
                CachedSongEntity(
                    songId = songId,
                    localPath = File(directory, fileName).absolutePath,
                    cachedAt = System.currentTimeMillis(),
                    fileSize = size,
                ),
            )
        }
    }

    private companion object {
        const val TAG = "MusicDownloader"
        val AUDIO_EXTENSIONS = setOf("mp3", "flac", "m4a", "aac", "ogg", "opus", "wav", "wma", "ape", "alac", "mp4")
        val AUDIO_EXT_QUERY_KEYS = setOf("type", "format", "ext")
    }
}
