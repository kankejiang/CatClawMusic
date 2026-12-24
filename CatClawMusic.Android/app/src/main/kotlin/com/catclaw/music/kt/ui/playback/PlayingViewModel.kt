package com.catclaw.music.kt.ui.playback

import android.content.Context
import android.content.Intent
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.catclaw.music.kt.core.model.ProtocolType
import com.catclaw.music.kt.core.model.isMediaServer
import com.catclaw.music.kt.core.model.Song
import com.catclaw.music.kt.core.model.SongSource
import com.catclaw.music.kt.core.playback.PlayerController
import com.catclaw.music.kt.data.db.ConnectionDao
import com.catclaw.music.kt.data.db.LibraryDao
import com.catclaw.music.kt.data.db.toModel
import com.catclaw.music.kt.data.db.toSong
import com.catclaw.music.kt.data.lyrics.DesktopLyricSettings
import com.catclaw.music.kt.data.lyrics.DesktopLyricStatus
import com.catclaw.music.kt.data.lyrics.OverlayPermission
import com.catclaw.music.kt.data.library.LibraryScanner
import com.catclaw.music.kt.data.lyrics.LyricsRefreshBus
import com.catclaw.music.kt.data.remote.RemoteMetadataBackfiller
import com.catclaw.music.kt.data.service.PlaybackSessionStarter
import com.catclaw.music.kt.lyrico.write.SongMetadataRefreshBus
import dagger.hilt.android.lifecycle.HiltViewModel
import dagger.hilt.android.qualifiers.ApplicationContext
import javax.inject.Inject
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.flatMapLatest
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.launch

@HiltViewModel
class PlayingViewModel @Inject constructor(
    @ApplicationContext private val context: Context,
    private val controller: PlayerController,
    private val scanner: LibraryScanner,
    private val libraryDao: LibraryDao,
    private val desktopLyric: DesktopLyricSettings,
    private val lyricStatus: DesktopLyricStatus,
    private val session: PlaybackSessionStarter,
    private val neteaseLikes: com.catclaw.music.kt.data.repository.netease.NeteaseLikeRepository,
    private val connectionDao: ConnectionDao,
    private val backfiller: RemoteMetadataBackfiller,
    private val metadataRefreshBus: SongMetadataRefreshBus,
    private val lyricsRefreshBus: LyricsRefreshBus,
) : ViewModel() {

    /** 本轮进程里已经自动补过的歌曲，避免同一首反复请求。 */
    private val autoBackfilledSongs = mutableSetOf<Int>()

    /** 标签要说的是**实况**：意图为开 **且** 窗口真的在屏幕上 */
    val desktopLyricEnabled: StateFlow<Boolean> =
        combine(desktopLyric.enabled, lyricStatus.attached) { wanted, attached -> wanted && attached }
            .stateIn(viewModelScope, SharingStarted.WhileSubscribed(5_000), false)

    init {
        // 播放器与队列恢复都必须在主线程发生（ExoPlayer 的线程约束）
        controller.start()
    }

    init {
        // 远程曲的骨架行只有文件名；播到哪首就补哪首，不必等用户手动点全库补全。
        viewModelScope.launch {
            controller.state
                .map { it.currentSong }
                .distinctUntilChanged()
                .collect { song ->
                    if (song != null) {
                        hydrateCurrentSong(song)
                        autoBackfillIfNeeded(song)
                    }
                }
        }
    }

    init {
        // 标签编辑、手动补全、播放时自动补全最后都会发这个事件 —— 队列里还是旧 Song，
        // 这里统一从库里取最新行刷进播放器，播放页/迷你条标题不会再停在文件名上。
        viewModelScope.launch {
            metadataRefreshBus.events.collect { changedId ->
                val current = controller.state.value.currentSong ?: return@collect
                if (changedId > 0 && changedId != current.id) return@collect
                libraryDao.songListItemById(current.id)?.toSong()?.let { fresh ->
                    controller.updateSongMetadata(current.id, fresh)
                }
                // 标题/歌手变了以后，歌词里的联网译文/罗马音匹配也要按新文本重来一次。
                lyricsRefreshBus.notifyChanged(current.id)
            }
        }
    }

    private fun autoBackfillIfNeeded(song: Song) {
        if (song.id <= 0) return
        if (song.source != SongSource.WebDAV && song.source != SongSource.SMB) return
        // 媒体服务器（Subsonic/Navidrome、Emby、Jellyfin、Plex）清单本身带元数据；Source=WebDAV 不代表一定是 WebDAV 协议。
        if (song.protocol.isMediaServer) return
        // 旧版本把 WAV/AIFF 的时长按 MP3 帧扫错了（4:26 算成 43:44）；
        // 这类行 duration>0、artist 也可能已有值，必须强制重读一次才能修回来。
        val riffRepair = mayNeedRiffBackfill(song.filePath)
        if (!riffRepair && song.durationSeconds > 0 && song.artist.isNotBlank()) return
        if (!autoBackfilledSongs.add(song.id)) return
        viewModelScope.launch {
            val profile = connectionDao.all()
                .firstOrNull { it.protocol == song.protocol.ordinal }
                ?.toModel() ?: return@launch
            val result = runCatching {
                backfiller.run(profile, onlySongId = song.id, force = riffRepair)
            }.getOrNull() ?: return@launch
            if (result.updated > 0) {
                // 正在播的队列里还是旧的骨架 Song，播放页读的是 controller.state；
                // 只刷详情页不够，必须把新元数据同步进播放器状态。
                libraryDao.songListItemById(song.id)?.toSong()?.let { fresh ->
                    controller.updateSongMetadata(song.id, fresh)
                }
                metadataRefreshBus.notifyChanged(song.id)
            }
        }
    }

    private fun mayNeedRiffBackfill(filePath: String): Boolean {
        val name = filePath.substringBefore('?').substringBefore('#').substringAfterLast('/').lowercase()
        return name.endsWith(".wav") || name.endsWith(".wave") ||
            name.endsWith(".aif") || name.endsWith(".aiff") || name.endsWith(".aifc")
    }

    /**
     * 队列快照/旧列表里可能是骨架 Song（尤其升级后恢复的队列）。每次切歌先从库里的
     * 联表行刷新一次：标题、歌手、专辑、歌词地址都以 DB 为准，不再只在“补全成功”时刷。
     */
    private fun hydrateCurrentSong(song: Song) {
        if (song.id <= 0) return
        viewModelScope.launch {
            val fresh = libraryDao.songListItemById(song.id)?.toSong() ?: return@launch
            if (controller.updateSongMetadata(song.id, fresh)) {
                lyricsRefreshBus.notifyChanged(song.id)
            }
        }
    }

    val state = controller.state

    /** 网易云「我喜欢的音乐」镜像：在线曲的红心只读这里，不进本地 Favorites */
    val neteaseLikedIds: kotlinx.coroutines.flow.StateFlow<Set<String>> = neteaseLikes.likedIds
    val neteaseHint: kotlinx.coroutines.flow.StateFlow<String?> = neteaseLikes.hint

    init { neteaseLikes.refresh() }

    fun toggleNeteaseLike(songId: String) = neteaseLikes.toggle(songId)

    fun consumeNeteaseHint() = neteaseLikes.consumeHint()

    /** 睡眠定时的实况（剩余秒、是否在等曲目播完）。倒计时与音量淡出都在播放器那一侧走，
     *  页面只是读它——关掉页面定时也该继续。 */
    val sleep = controller.sleep

    fun startSleepTimer(minutes: Int, stopAfterSong: Boolean, fadeOut: Boolean) =
        controller.startSleepTimer(minutes, stopAfterSong, fadeOut)

    fun cancelSleepTimer() = controller.cancelSleepTimer()

    val queueSongs = controller.queueSongs.stateIn(
        scope = viewModelScope,
        started = SharingStarted.WhileSubscribed(5_000),
        initialValue = emptyList(),
    )

    /** 历史播放：PlayHistory 的响应式快照（一行一歌，按最近播放倒序，只含本地曲库里的歌） */
    val historySongs: StateFlow<List<com.catclaw.music.kt.core.model.Song>> =
        libraryDao.observeRecentSongs(100)
            .map { rows -> rows.map { it.toSong() } }
            .stateIn(viewModelScope, SharingStarted.WhileSubscribed(5_000), emptyList())

    /** 播放页可见性（2026-10-18）：原来这个流用默认 250ms，进度条每秒只动 4 下；
     *  可见时提到 16ms（进度条与横屏歌词都用它），不可见时让出主线程。 */
    private val playingSurfaceVisible = MutableStateFlow(false)

    fun setPlayingSurfaceVisible(visible: Boolean) {
        playingSurfaceVisible.value = visible
    }

    @OptIn(ExperimentalCoroutinesApi::class)
    val positionMs: StateFlow<Long> = playingSurfaceVisible
        .flatMapLatest { visible -> controller.positionMsFlow(if (visible) 16L else 250L) }
        .stateIn(viewModelScope, SharingStarted.WhileSubscribed(2_000), 0L)

    private val _busy = MutableStateFlow(false)
    val busy: StateFlow<Boolean> = _busy

    private val _lastScan = MutableStateFlow<ScanCounts?>(null)
    val lastScan: StateFlow<ScanCounts?> = _lastScan

    /** 扫描结果只带计数，文案由资源出（多语言不能在 VM 里拼中文） */
    data class ScanCounts(val scanned: Int, val inserted: Int, val removed: Int)

    /** 扫描入库后，把曲库整表入队并从第一首开始播 */
    fun scanAndPlayAll() {
        if (_busy.value) return
        viewModelScope.launch {
            _busy.value = true
            try {
                val result = kotlinx.coroutines.withContext(Dispatchers.IO) { scanner.scanFull() }
                val songs = libraryDao.observeLocalSongs().first().map { it.toSong() }
                _lastScan.value = ScanCounts(result.scanned, result.inserted + result.updated, result.removed)
                if (songs.isNotEmpty()) {
                    ensureSessionService()
                    controller.playSongs(songs, startIndex = 0)
                }
            } finally {
                _busy.value = false
            }
        }
    }

    fun playSongs(songs: List<com.catclaw.music.kt.core.model.Song>, startIndex: Int) {
        if (songs.isEmpty()) return
        ensureSessionService()
        controller.playSongs(songs, startIndex)
    }

    fun playAt(index: Int) {
        ensureSessionService()
        controller.playSongAt(index)
    }

    /** 冷启动后队列会恢复，此时按「播放」只是就地 resume，不走 playSongs/playAt —— 少了这一步，通知栏、媒体会话、桌面歌词宿主都不会起来 */
    fun toggle() {
        ensureSessionService()
        controller.togglePlayPause()
    }

    /** 上一曲/下一曲同样能直接把声音放出去（`moveToCurrent` 里有 `player.play()`），所以和 toggle 一样要先拉会话 */
    fun next() {
        ensureSessionService()
        controller.next()
    }

    fun previous() {
        ensureSessionService()
        controller.previous()
    }

    fun cycleMode() = controller.cycleMode()

    fun seekTo(ms: Long) = controller.seekTo(ms)

    fun removeAt(songId: Int) = controller.removeFromQueue(songId)

    /** 播放列表拖动排序：把第 from 首挪到第 to 首（不打断当前曲） */
    fun moveAt(from: Int, to: Int) = controller.moveInQueue(from, to)

    /** 队列弹窗右上角的垃圾桶：清空并停播（`PlayerController.clearQueue` 的既有语义） */
    fun clearQueue() = controller.clearQueue()

    /** @return 是否已授予悬浮窗权限；未授予时调用方应去设置页申请 */
    fun toggleDesktopLyric(): Boolean {
        if (desktopLyric.enabled.value) {
            desktopLyric.setEnabled(false)
            return true
        }
        if (!OverlayPermission.granted(context)) return false
        desktopLyric.setEnabled(true)
        return true
    }

    fun overlayPermissionIntent(): Intent = OverlayPermission.requestIntent(context)

    private fun ensureSessionService() = session.ensure()
}
