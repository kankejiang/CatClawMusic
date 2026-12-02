package com.catclaw.music.kt.ui.download

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.catclaw.music.kt.data.download.DownloadState
import com.catclaw.music.kt.data.download.DownloadTask
import com.catclaw.music.kt.data.db.toSong
import com.catclaw.music.kt.data.repository.download.DownloadsRepository
import dagger.hilt.android.lifecycle.HiltViewModel
import javax.inject.Inject
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

/**
 * 下载管理 —— 按 demo（.trae/specs/download-redesign/demo.html）重做的状态层。
 *
 * 除了原有的任务/限速/并发，新增：筛选、每任务实时速度（1s 采样换算）、长按多选、
 * 批量暂停/继续/取消/删除（可选连文件一起删）、清空已完成/全部、清缓存与 toast 提示。
 */
@HiltViewModel
class DownloadsViewModel @Inject constructor(
    private val downloads: DownloadsRepository,
    private val library: com.catclaw.music.kt.data.repository.library.LibraryRepository,
) : ViewModel() {

    enum class Filter { All, Running, Done, Failed }

    /** 删除确认弹层：ids 为空表示弹层关闭 */
    data class DeleteRequest(val ids: List<Int>, val doneCount: Int, val runningCount: Int, val bytes: Long)

    val tasks: StateFlow<List<DownloadTask>> = downloads.tasks
    val speedKbps: StateFlow<Int> = downloads.speedKbps
    val concurrent: StateFlow<Int> = downloads.concurrent

    private val _snapshot = MutableStateFlow(DownloadsRepository.Snapshot())
    val snapshot: StateFlow<DownloadsRepository.Snapshot> = _snapshot.asStateFlow()

    private val _filter = MutableStateFlow(Filter.All)
    val filter: StateFlow<Filter> = _filter.asStateFlow()

    private val _multiSelect = MutableStateFlow(false)
    val multiSelect: StateFlow<Boolean> = _multiSelect.asStateFlow()

    private val _selected = MutableStateFlow<Set<Int>>(emptySet())
    val selected: StateFlow<Set<Int>> = _selected.asStateFlow()

    /** 每任务实时速度（字节/秒），由 1s 采样的 downloaded 差值换算 */
    private val _speeds = MutableStateFlow<Map<Int, Long>>(emptyMap())
    val speeds: StateFlow<Map<Int, Long>> = _speeds.asStateFlow()

    private val _deleteRequest = MutableStateFlow(DeleteRequest(emptyList(), 0, 0, 0))
    val deleteRequest: StateFlow<DeleteRequest> = _deleteRequest.asStateFlow()

    private val _showSettings = MutableStateFlow(false)
    val showSettings: StateFlow<Boolean> = _showSettings.asStateFlow()

    private val _notice = MutableStateFlow<String?>(null)
    val notice: StateFlow<String?> = _notice.asStateFlow()

    private var lastSample = emptyMap<Int, Long>()

    init {
        viewModelScope.launch {
            while (true) {
                val now = downloads.tasks.value
                val fresh = buildMap {
                    for (task in now) {
                        if (task.state != DownloadState.Running) continue
                        val prev = lastSample[task.songId]
                        if (prev != null && task.downloaded >= prev) {
                            put(task.songId, task.downloaded - prev)
                        }
                    }
                }
                _speeds.value = fresh
                lastSample = now.associate { it.songId to it.downloaded }
                delay(1000)
            }
        }
    }

    fun refresh() {
        viewModelScope.launch { _snapshot.value = downloads.snapshot() }
    }

    fun consumeNotice() { _notice.value = null }

    fun setFilter(value: Filter) { _filter.value = value }

    fun toggleSettings() { _showSettings.value = !_showSettings.value }

    fun cycleSpeedLimit() = downloads.cycleSpeedLimit()
    fun cycleConcurrent() = downloads.cycleConcurrent()

    // ── 单条任务 ──
    fun pause(songId: Int) = downloads.pause(songId)
    fun resume(songId: Int) = downloads.resume(songId)

    private suspend fun pathOf(songId: Int): String? {
        val task = downloads.tasks.value.firstOrNull { it.songId == songId } ?: return null
        val snapshot = downloads.snapshot()
        return java.io.File(snapshot.directoryPath, task.fileName).absolutePath
    }

    /**
     * 「歌曲信息」入口：先把文件入库拿到曲库 id，再复用曲库/播放页那套 [SongDetailScreen]。
     * 这样标签编辑、歌词匹配、封面匹配都走既有实现，不再重复造页面。
     */
    private val _songInfoId = MutableStateFlow<Int?>(null)
    val songInfoId: StateFlow<Int?> = _songInfoId.asStateFlow()

    fun openSongInfo(songId: Int) {
        viewModelScope.launch {
            val localId = runCatching { downloads.addToLibrary(songId) }.getOrNull()
            if (localId == null) {
                _notice.value = "找不到下载文件"
                return@launch
            }
            _songInfoId.value = localId
        }
    }

    fun closeSongInfo() { _songInfoId.value = null }

    suspend fun songDetail(id: Int) = library.songDetail(id)

    suspend fun lyricsFor(id: Int): List<String> = library.lyricsFor(id)

    fun playSongById(songId: Int) {
        viewModelScope.launch {
            val row = library.songListItemById(songId) ?: return@launch
            library.play(listOf(row.toSong()), 0)
        }
    }

    /** 「加入音乐库」：下载文件登记到本地曲库，之后无需再扫描 */
    fun addToLibrary(songId: Int) {
        viewModelScope.launch {
            val localId = runCatching { downloads.addToLibrary(songId) }.getOrNull()
            _notice.value = if (localId != null) "已加入音乐库" else "加入音乐库失败（文件可能不存在）"
        }
    }

    /** 去掉任务记录（不动文件） */
    fun dismiss(songId: Int) = downloads.dismiss(songId)

    /** 删除任务与本地文件 */
    fun deleteFile(songId: Int) {
        downloads.deleteFile(songId)
        viewModelScope.launch { _snapshot.value = downloads.snapshot() }
    }

    /** 取消下载：行从列表移除，.part 保留可续传 */
    fun cancel(songId: Int) = downloads.cancel(songId)

    fun requestDelete(songId: Int) {
        val task = downloads.tasks.value.firstOrNull { it.songId == songId } ?: return
        _deleteRequest.value = DeleteRequest(
            ids = listOf(songId),
            doneCount = if (task.state == DownloadState.Done) 1 else 0,
            runningCount = if (task.state == DownloadState.Running || task.state == DownloadState.Queued) 1 else 0,
            bytes = if (task.state == DownloadState.Done) task.total else 0,
        )
    }

    /** 批量删除入口：按当前选中的任务生成确认弹层 */
    fun requestDeleteSelected() {
        val picked = downloads.tasks.value.filter { it.songId in _selected.value }
        if (picked.isEmpty()) return
        _deleteRequest.value = DeleteRequest(
            ids = picked.map { it.songId },
            doneCount = picked.count { it.state == DownloadState.Done },
            runningCount = picked.count { it.state == DownloadState.Running || it.state == DownloadState.Queued },
            bytes = picked.filter { it.state == DownloadState.Done }.sumOf { it.total },
        )
    }

    fun dismissDeleteDialog() { _deleteRequest.value = DeleteRequest(emptyList(), 0, 0, 0) }

    /** 确认删除；deleteFiles=true 时连本地文件一起删 */
    fun confirmDelete(deleteFiles: Boolean) {
        val request = _deleteRequest.value
        if (request.ids.isEmpty()) return
        for (id in request.ids) {
            cancel(id)
            if (deleteFiles) {
                downloads.deleteFile(id)
            } else {
                downloads.dismiss(id)
            }
        }
        viewModelScope.launch { _snapshot.value = downloads.snapshot() }
        _selected.value = emptySet()
        _multiSelect.value = false
        _deleteRequest.value = DeleteRequest(emptyList(), 0, 0, 0)
    }

    // ── 多选 ──
    fun enterMultiSelect(songId: Int) {
        _multiSelect.value = true
        _selected.value = setOf(songId)
    }

    fun toggleSelected(songId: Int) {
        _selected.update { if (songId in it) it - songId else it + songId }
    }

    fun selectAll() { _selected.value = downloads.tasks.value.map { it.songId }.toSet() }

    fun exitMultiSelect() {
        _multiSelect.value = false
        _selected.value = emptySet()
    }

    fun pauseSelected() { _selected.value.forEach(downloads::pause) }

    fun resumeSelected() { _selected.value.forEach(downloads::resume) }

    /** 批量取消下载（行移除，.part 保留） */
    fun cancelSelected() {
        val count = _selected.value.size
        _selected.value.forEach(downloads::cancel)
        exitMultiSelect()
        _notice.value = "已取消 $count 个下载"
    }

    // ── 清空 / 设置 ──
    fun clearCompleted() {
        val done = downloads.tasks.value.filter { it.state == DownloadState.Done }
        done.forEach { downloads.dismiss(it.songId) }
        _notice.value = "已移除 ${done.size} 个已完成任务"
    }

    fun clearAll() {
        downloads.tasks.value.forEach { downloads.cancel(it.songId) }
        exitMultiSelect()
        _notice.value = "已清空全部任务"
    }

    fun clearCache() {
        viewModelScope.launch {
            _snapshot.value = downloads.clearCache()
            _notice.value = "下载缓存已清除"
        }
    }
}
