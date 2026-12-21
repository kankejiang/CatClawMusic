package com.catclaw.music.kt.core.playback

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.net.Uri
import android.os.Looper
import com.catclaw.music.kt.core.diagnostic.AppLog
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.exoplayer.DefaultRenderersFactory
import androidx.media3.exoplayer.ExoPlayer
import io.github.anilbeesetti.nextlib.media3ext.ffdecoder.NextRenderersFactory
import com.catclaw.music.kt.core.audio.AudioCache
import com.catclaw.music.kt.core.model.Song
import java.io.File
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

data class PlaybackUiState(
    val currentSong: Song? = null,
    val isPlaying: Boolean = false,
    val isBuffering: Boolean = false,
    val mode: PlayMode = PlayMode.ListRepeat,
    /** 私人漫游电台模式（决定模式档位与「无限」图标，见 MAUI PlayQueue.IsFmMode） */
    val isFmMode: Boolean = false,
    val queueSize: Int = 0,
    val durationMs: Long = 0,
    val error: String? = null,
)

/**
 * 播放内核：[PlayQueue] 决定顺序与模式，ExoPlayer 持有同一顺序的媒体列表并被 MediaSession 直接暴露，
 * 这样锁屏 / 车机的上一曲下一曲才与 App 内一致。
 *
 * 与 MAUI 侧一致的取舍：
 * - **无 gapless**：仅有"下一首网络曲目提前落盘"的预缓冲（同 C# AudioCacheService.PreBufferSeconds 语义）；
 * - 随机模式复用同一份洗牌序循环，直到用户再次洗牌（洗牌序体现在列表顺序上，不开 ExoPlayer 自带 shuffle）；
 * - 上一曲走历史栈；
 * - 必须显式设 AudioAttributes：MIUI/HyperOS 上不设会路由错误表现为静音。
 */
class PlayerController(
    context: Context,
    private val cache: AudioCache,
    private val store: KeyValueStore,
    private val scope: CoroutineScope,
) : PlayerApi {
    private val appContext = context.applicationContext
    private val queue = PlayQueue()
    private val idToIndex = HashMap<Int, Int>()
    private var preBufferedForId = -1
    private var lastPlayerErrorAtMs = 0L
    private var prebufferWatcher: kotlinx.coroutines.Job? = null
    private var started = false

    private val _state = MutableStateFlow(PlaybackUiState())
    override val state: StateFlow<PlaybackUiState> = _state.asStateFlow()

    private val _queueSongs = MutableStateFlow<List<Song>>(emptyList())
    val queueSongs: StateFlow<List<Song>> = _queueSongs.asStateFlow()

    val player: ExoPlayer by lazy {
        ExoPlayer.Builder(appContext)
            // FFmpeg 软解兜底：EXTENSION_RENDERER_MODE_ON = 平台解码器优先，
            // 平台不支持的格式才落到 FFmpeg（不让软解抢了硬解，省电、也避免高码率掉帧）
            .setRenderersFactory(
                NextRenderersFactory(appContext)
                    .setExtensionRendererMode(DefaultRenderersFactory.EXTENSION_RENDERER_MODE_ON),
            )
            .setMediaSourceFactory(
                androidx.media3.exoplayer.source.DefaultMediaSourceFactory(
                    RemoteAuthDataSources.factory(appContext),
                ),
            )
            // 官方预加载：当前曲播放时自动把 timeline 下一首预加载 30s，
            // 预加载数据走 CacheDataSource 直接落进 player_cache —— 切歌秒开。
            // （替代旧 AudioCache 整首预取：那份缓存 ExoPlayer 不读，纯双份下载）
            .build().apply {
            // setPreloadConfiguration 是 ExoPlayer 实例方法（1.4+），不在 Builder 上
            setPreloadConfiguration(ExoPlayer.PreloadConfiguration(30_000_000L))
            setAudioAttributes(
                AudioAttributes.Builder()
                    .setUsage(C.USAGE_MEDIA)
                    .setContentType(C.AUDIO_CONTENT_TYPE_MUSIC)
                    .build(),
                /* handleAudioFocus = */ true,
            )
            addListener(playerListener)
        }
    }

    private val noisyReceiver = object : BroadcastReceiver() {
        override fun onReceive(ctx: Context, intent: Intent) {
            if (intent.action == ACTION_AUDIO_BECOMING_NOISY && player.isPlaying) player.pause()
        }
    }

    /**
     * 必须在主线程调用：ExoPlayer 的构造与全部 setter 都带 application-looper 线程校验，
     * 跨线程访问会抛 IllegalStateException 或造成 native 数据竞争。
     * 播放器不在构造函数里建、队列不在构造函数里恢复，避免 Hilt 在任意线程构造本类时踩到该约束。
     */
    fun start() {
        if (started) return
        check(Looper.myLooper() == Looper.getMainLooper()) { "PlayerController.start() 必须在主线程调用" }
        started = true
        player
        scope.launch { restore() }
        runCatching { appContext.registerReceiver(noisyReceiver, IntentFilter(ACTION_AUDIO_BECOMING_NOISY)) }
    }

    /**
     * 用户音量。自己存一份，不能拿 `player.volume` 回读 ——
     * 淡入淡出期间播放器上的那个值是"用户音量 × 系数"，回读会把音量越调越小。
     */
    private var userVolume = 1f

    override var volume: Float
        get() = userVolume
        set(value) {
            userVolume = value.coerceIn(0f, 1f)
            applyVolume()
        }

    // ── 淡入淡出（尾段淡出 + 新曲淡入，规则在 [CrossfadeRules]）──

    var crossfadeEnabled = false
        private set
    var crossfadeWindowSec = CrossfadeRules.DEFAULT_WINDOW_SEC
        private set

    private var xfadePhase = CrossfadePhase.Idle
    private var xfadeFactor = 1.0
    private var xfadeSongId = -1
    private var xfadeElapsedSec = 0.0
    private var xfadeLastTickAtMs = 0L
    private var xfadeLoggedSec = -1
    private var xfadeWatcher: kotlinx.coroutines.Job? = null

    /** 由设置侧调用：改完立刻把音量交还用户（关掉时不该停在半路上） */
    fun setCrossfade(enabled: Boolean, windowSec: Int) {
        crossfadeEnabled = enabled
        crossfadeWindowSec = windowSec.coerceIn(0, CrossfadeRules.MAX_WINDOW_SEC)
        if (!enabled || crossfadeWindowSec <= 0) {
            xfadePhase = CrossfadePhase.Idle
            xfadeFactor = 1.0
            applyVolume()
        }
    }

    private fun applyVolume() {
        // 设置一恢复就会调这里，播放器还没建时不该顺手把它建出来（start() 在主线程，构造有线程约束）
        if (!started) return
        player.volume = CrossfadeRules.volumeOf(userVolume, xfadeFactor * sleepFactor)
    }

    /** 每个滴答推进一次系数；只在播放中跑，暂停时把计时基准对齐到恢复那一刻 */
    private fun tickCrossfade() {
        val songId = queue.currentSong?.id ?: 0
        if (songId <= 0) return
        val now = android.os.SystemClock.elapsedRealtime()
        if (songId != xfadeSongId) {
            xfadeSongId = songId
            val start = CrossfadeRules.onSongChanged(crossfadeEnabled, crossfadeWindowSec)
            xfadePhase = start.phase
            xfadeFactor = start.factor
            xfadeElapsedSec = 0.0
            xfadeLastTickAtMs = now
            applyVolume()
            logCrossfade()
            return
        }
        if (xfadePhase == CrossfadePhase.Idle && !crossfadeEnabled) return
        // 没在播就别推进：暂停期间时长与位置都不动，淡入会被墙钟一路推完，
        // 恢复播放时等于跳过了开头几秒的淡入
        if (!player.isPlaying) return
        val dt = (now - xfadeLastTickAtMs) / 1000.0
        xfadeLastTickAtMs = now
        if (dt <= 0.0) return
        xfadeElapsedSec += dt
        val durSec = if (player.duration > 0) player.duration / 1000.0 else 0.0
        val next = CrossfadeRules.tick(
            phase = xfadePhase,
            elapsedInPhaseSec = xfadeElapsedSec,
            positionSec = player.currentPosition / 1000.0,
            durationSec = durSec,
            windowSec = crossfadeWindowSec,
        )
        if (next.phase == CrossfadePhase.Idle && xfadeFactor == 1.0) {
            xfadePhase = CrossfadePhase.Idle
            logCrossfade()
            return
        }
        xfadePhase = next.phase
        xfadeFactor = next.factor
        applyVolume()
        logCrossfade()
    }

    /**
     * 每秒一条。淡入淡出的效果只有"过程"可看，100ms 一条就是刷屏；
     * 而没有这条日志时，"到底淡没淡"在设备侧完全无从取证。
     */
    private fun logCrossfade() {
        val active = xfadePhase != CrossfadePhase.Idle || xfadeFactor < 1.0
        if (!active) {
            if (xfadeLoggedSec != -1) AppLog.d(TAG, "crossfade done")
            xfadeLoggedSec = -1
            return
        }
        val sec = xfadeElapsedSec.toInt()
        if (sec == xfadeLoggedSec) return
        xfadeLoggedSec = sec
        AppLog.d(TAG, "crossfade phase=$xfadePhase factor=$xfadeFactor vol=${player.volume}")
    }

    private fun startCrossfadeTicker() {
        if (xfadeWatcher?.isActive == true) return
        xfadeLastTickAtMs = android.os.SystemClock.elapsedRealtime()
        xfadeWatcher = scope.launch {
            while (true) {
                tickCrossfade()
                delay(CROSSFADE_TICK_MS)
            }
        }
    }

    private fun stopCrossfadeTicker() {
        xfadeWatcher?.cancel()
        xfadeWatcher = null
    }

    // ── 睡眠定时（倒计时结束后暂停；规则在 [SleepTimerRules]）──

    private val _sleep = MutableStateFlow(SleepTimerRules.State())

    /** UI 读这条流显示剩余时间；不持久化，进程没了定时也就没了（与 C# 一致） */
    val sleep: StateFlow<SleepTimerRules.State> = _sleep.asStateFlow()

    private var sleepFactor = 1.0
    private var sleepWatcher: kotlinx.coroutines.Job? = null

    fun startSleepTimer(minutes: Int, stopAfterSong: Boolean, fadeOut: Boolean) {
        _sleep.value = SleepTimerRules.start(minutes, stopAfterSong, fadeOut)
        sleepFactor = 1.0
        applyVolume()
        startSleepTicker()
        AppLog.i(TAG, "sleep start minutes=$minutes stopAfterSong=$stopAfterSong fade=$fadeOut")
    }

    fun cancelSleepTimer() {
        if (!_sleep.value.running) return
        val t = SleepTimerRules.cancel(_sleep.value)
        _sleep.value = t.state
        sleepFactor = t.factor
        stopSleepTicker()
        applyVolume()
        AppLog.i(TAG, "sleep cancelled")
    }

    /** 一首歌结束（含单曲循环回到本曲）：只有处于等待阶段才在这里收尾 */
    private fun onTrackEnded() {
        val t = SleepTimerRules.onSongCompleted(_sleep.value)
        _sleep.value = t.state
        sleepFactor = t.factor
        applyVolume()
        if (t.pause) {
            stopSleepTicker()
            player.pause()
        }
    }

    private fun tickSleep() {
        val t = SleepTimerRules.tick(_sleep.value, player.isPlaying)
        _sleep.value = t.state
        sleepFactor = t.factor
        applyVolume()
        if (t.pause) {
            stopSleepTicker()
            AppLog.i(TAG, "sleep elapsed -> pause")
            player.pause()
        }
    }

    private fun startSleepTicker() {
        if (sleepWatcher?.isActive == true) return
        sleepWatcher = scope.launch {
            while (_sleep.value.running) {
                delay(SLEEP_TICK_MS)
                tickSleep()
            }
        }
    }

    private fun stopSleepTicker() {
        sleepWatcher?.cancel()
        sleepWatcher = null
    }

    /** 用一批歌替换队列并从 startIndex 播 */
    override fun playSongs(songs: List<Song>, startIndex: Int) {
        if (songs.isEmpty()) return
        // 任何显式新队列都意味着离开私人漫游（FM 续播走 appendSongs，不经过这里）
        queue.isFmMode = false
        queue.setSongs(songs)
        val start = songs.getOrNull(startIndex) ?: return
        queue.selectSong(start.id)
        // 调用方（网易云页面）通常已经解析过当前曲；给它记一个时间戳，
        // 避免这里再白白重取一次。outer 占位不受影响（needsResolve 仍为 true）。
        if (start.filePath.startsWith("http", ignoreCase = true) && !start.filePath.contains("outer/url")) {
            markResolved(start.id)
        }
        syncPlayerList(resumeAtMs = 0, autoplay = true)
        publish()
        preBufferedForId = -1
        save()
        // 库里存的网易云曲（导入歌单）只有 outer 占位，起播后立刻补一次直链
        ensureCurrentDirect()
    }

    /**
     * 单曲起播但**不替换队列**（搜索页单击用）。
     *
     * 与 [playSongs] 的差别只在「不动原有列表」：搜索不该把用户已经攒好的队列换成一屏搜索结果。
     * - 已在队列里：直接选中它，不重复加一份；
     * - 不在队列里：插到当前曲之后，这一首播完仍顺着原顺序继续；
     * - 正好是正在播的这首：不打断，暂停态则恢复。
     */
    fun playSingle(song: Song) {
        // 0 / -1 是「未分配」id（见 NeteaseSongMapper），进队列后既没法去重也没法恢复
        if (song.id == 0 || song.id == -1) return
        if (queue.currentSong?.id == song.id) {
            if (!player.isPlaying) resume()
            return
        }
        if (!queue.containsSong(song.id)) queue.addNext(song)
        queue.selectSong(song.id)
        syncPlayerList(resumeAtMs = 0, autoplay = true)
        publish()
        save()
        ensureCurrentDirect()
    }

    /**
     * 末尾追加曲目并同步给播放器（私人漫游续播）。
     *
     * 用 `addMediaItems` 而不是重建整张列表：后者会打断当前播放；
     * 只有队列原本是空的时候才退回整表同步。
     */
    fun appendSongs(songs: List<Song>) {
        if (songs.isEmpty()) return
        queue.appendAll(songs)
        if (player.mediaItemCount > 0) {
            player.addMediaItems(songs.map { buildMediaItem(it) })
            publishQueue(queue.songs())
        } else {
            syncPlayerList(resumeAtMs = 0)
        }
        // 只追加不会触发 READY，不在这里预取的话，新一批歌会带着 outer 占位地址
        // 一直等到播到它才解析 —— 私人漫游每次换批恰好卡在边界（解析没完成就 prepare outer，
        // 直接报 parsing 错）。这里趁当前曲还在播，把后面几首的直链先换好。
        upgradeUpcoming()
        save()
    }

    /** 队列的只读快照，供 AI 工具与统计展示；改队列必须走下面的显式方法 */
    override fun queueSongs(): List<Song> = queue.songs()

    /**
     * 整张表进队列并随机播放：先切随机模式，再从**随机那一首**开始。
     *
     * 这条规则在 MAUI 侧写在 `PlayQueue.PlayMode` 的 setter 里（空闲态随机选起点），
     * 全部歌曲页与歌单详情页都调它 —— 所以放播放器这一侧，而不是两个 ViewModel 各抄一遍
     * 抄出两种"随机"（从第一首开始再随机，等于没随机）。
     */
    fun playShuffled(songs: List<Song>) {
        if (songs.isEmpty()) return
        setMode(PlayMode.Shuffle)
        playSongs(songs, startIndex = songs.indices.random())
    }

    /** 当前播放位置（毫秒）。UI 走 positionMsFlow 轮询，工具这种一次性读取用这个 */
    override fun currentPositionMs(): Long = player.currentPosition

    /**
     * 分享导出用：在线曲（网易云）必要时解析一条新鲜直链，其他源原样返回。
     *
     * 正在播的这首优先用播放器里的快照 —— 它可能已经在起播前被换成了解析后的直链。
     * 解析失败仍回原地址（至少还有 outer 试听），导出侧再决定静音兜底。
     */
    suspend fun audioUrlForExport(song: Song): String {
        val target = state.value.currentSong?.takeIf { it.id == song.id } ?: song
        if (!needsResolve(target)) return target.filePath
        val better = runCatching { uriUpgrader?.invoke(target, false) }.getOrNull()
        if (better.isNullOrBlank()) return target.filePath
        markResolved(target.id)
        return better
    }

    private var jumpJob: kotlinx.coroutines.Job? = null

    /**
     * 用户在播放列表里主动点某一首。
     *
     * 网易云在线曲**先取新链再起播**：队列里存的是 outer 占位或早已过期的直链，
     * 旧实现直接 `prepare` 旧地址、再异步补救，链接失效时第一声就是 403，
     * 表现成「在播放列表里切歌不播，要回歌单重新点」。
     * 解析失败时回退队列里的原地址，并仍走一次 [ensureCurrentDirect] 兜底。
     */
    fun playSongAt(index: Int) {
        val picked = queue.songs().getOrNull(index) ?: return
        val refresher = uriRefresher
        val isResolvable = isOnlineResolvable(picked)
        if (refresher == null || !isResolvable) {
            startAt(index)
            return
        }
        // 连点两首时只保留最后一次：否则先解析完的旧目标会把后点的那首覆盖掉
        jumpJob?.cancel()
        jumpJob = scope.launch {
            val fresh = runCatching { refresher.invoke(picked) }.getOrNull()
            if (!fresh.isNullOrBlank()) {
                queue.replaceSong(picked.id, picked.copy(filePath = fresh))
                markResolved(picked.id)
                AppLog.d(TAG, "playSongAt refreshed id=${picked.id}")
            } else {
                AppLog.w(TAG, "playSongAt refresh failed id=${picked.id}，回退队列地址")
            }
            // 解析期间队列可能变化（拖动/删除），按 id 重新定位而不是直接用旧下标
            val now = queue.songs().indexOfFirst { it.id == picked.id }
            if (now < 0) return@launch
            startAt(now)
        }
    }

    /** 选中并起播队列表里的某一首（不取链，调用方负责地址是否新鲜） */
    private fun startAt(index: Int) {
        queue.songs().getOrNull(index)?.let {
            queue.selectSong(it.id)
            syncPlayerList(resumeAtMs = 0, autoplay = true)
            publish()
            save()
            ensureCurrentDirect()
        }
    }

    /**
     * 播放/暂停翻的是**用户意图** `playWhenReady`，不是 `player.isPlaying`。
     *
     * `isPlaying == playWhenReady && playbackState == READY`，所以缓冲期间它是 false 而意图是 true。
     * 若按 `isPlaying` 判断再决定 play/pause，缓冲中点按钮会走到 `play()` —— 而 `playWhenReady` 本来就是 true，
     * 于是**什么都不变**，按钮看起来是死的（真机上就是这么复现的：日志 playing=true，按钮仍是 ▶，点三次无反应）。
     */
    fun togglePlayPause() {
        if (player.mediaItemCount == 0) {
            queue.songs().firstOrNull()?.let { playSongAt(0) }
            return
        }
        val next = !player.playWhenReady
        // 报错/恢复失败后播放器会停在 IDLE；只翻 playWhenReady 不会重新加载，
        // 表现就是按钮一直是 ▶、日志 playing=true、点几次都没反应。
        if (next && player.playbackState == Player.STATE_IDLE) player.prepare()
        player.playWhenReady = next
        // 恢复播放前确认链接新鲜：冷启动恢复的队列全是 outer 占位，
        // 直接播会卡在 302/HTML 上（用户看到的就是"点了播放一直不动"）
        if (next) queue.currentSong?.let { ensureCurrentDirect() }
    }

    override fun pause() = player.pause()

    override fun resume() {
        queue.currentSong?.let { ensureCurrentDirect() }
        if (player.playbackState == Player.STATE_IDLE) player.prepare()
        player.play()
    }

    override fun seekTo(positionMs: Long) = player.seekTo(positionMs.coerceAtLeast(0))

    override fun next() {
        queue.next()?.let { moveToCurrent(it, resumeAtMs = 0) }
        publish()
        save()
    }

    /**
     * 上一曲走历史栈；播放超 3 秒时先回到本曲开头。
     * 注意这条「>3 秒回开头」是**本端有意加的**：C# 的 PlayPreviousAsync 直接 _queue.Previous()
     * 再 LoadCurrentSongAsync()，没有这个判断（旧注释写成「MAUI 同行为」与代码不符）。
     * 保留它是因为主流播放器都这么做，但别再声称和 MAUI 一致。
     */
    override fun previous() {
        if (player.currentPosition > 3_000) {
            player.seekTo(0)
            return
        }
        queue.previous()?.let { moveToCurrent(it, resumeAtMs = 0) }
        publish()
        save()
    }

    /** 进入/退出私人漫游电台态（插件 PlayFmSongAsync / LeaveFmMode 对应物） */
    fun setFmMode(enabled: Boolean) {
        queue.isFmMode = enabled
        publish()
    }

    fun setMode(mode: PlayMode) {
        queue.playMode = mode
        syncPlayerList(resumeAtMs = player.currentPosition)
        publish()
        save()
    }

    /** 按钮循环对齐 MAUI：列表循环 → 单曲循环 → 随机 → 列表循环。
     *  顺序播放不进这个环——它和列表循环共用同一颗 repeat_all 图标，排进来会出现
     *  「点一下图标纹丝不动」的档位（真机反馈 2026-10-01）；MAUI 也只在 FM 电台模式下用顺序播放。
     *  当前若是顺序播放（agent / FM 设进来的），下一跳落到列表循环。
     *  私人漫游：只有「无限(Sequential) ↔ 单曲循环」两档，规则在 [nextCycleMode]。 */
    fun cycleMode() {
        setMode(nextCycleMode(queue.playMode, queue.isFmMode))
    }

    override fun addToQueue(song: Song, nextUp: Boolean) {
        if (nextUp) queue.addNext(song) else queue.addToEnd(song)
        syncPlayerList(resumeAtMs = player.currentPosition)
        publish()
        save()
    }

    fun removeFromQueue(songId: Int) {
        // 删的是不是**正在放的那一首**，处理方式完全不同（对齐 C# RemoveSongFromQueueAsync：
        // 只有 wasCurrent 才 LoadCurrentSongAsync，否则根本不碰播放器）
        val wasCurrent = queue.currentSong?.id == songId
        if (!queue.removeSong(songId)) return

        if (wasCurrent) {
            // 队列被删空了：C# 侧走到「无歌可播」分支会停播并撤掉前台通知，这里同一条出路
            if (queue.currentSong == null) {
                clearQueue()
                return
            }
            // 队列已推进到下一首，必须**从头**起播。原先这里无条件传 resumeAtMs = player.currentPosition，
            // 于是下一首接着上一首的进度开始放（用户听到一首歌从中间起头）；playWhenReady 也不会被重置，
            // 所以它是真的在放——这是唯一一处会直接毁掉一首歌听感的缺陷
            syncPlayerList(resumeAtMs = 0, autoplay = true)
        } else {
            // 删别的歌：位置一动不能动，只把新列表灌回去（否则媒体会话与队列页还留着那一行）
            syncPlayerList(resumeAtMs = player.currentPosition)
        }
        publish()
        save()
    }

    /**
     * 队列拖动排序。[Player.moveMediaItem] 只重排 timeline、**不**重新 setMediaItems ——
     * 后者会 prepare 整张表并回到起播流程，正在放的那一首会被硬切一下。
     * 顺序先落队列（publishQueue）再动播放器：moveMediaItem 触发的 timeline 事件里，
     * [syncQueueIndexToPlayer] 要用到与新顺序一致的 `_queueSongs`。
     */
    fun moveInQueue(from: Int, to: Int) {
        if (!queue.moveSong(from, to)) return
        val songs = queue.songs()
        publishQueue(songs)
        if (player.mediaItemCount == songs.size && from in songs.indices && to in songs.indices) {
            player.moveMediaItem(from, to)
        } else {
            // 播放器与队列不同步（恢复途中、外部改过 timeline）：退回整表灌入，位置不动
            syncPlayerList(resumeAtMs = player.currentPosition)
        }
        save()
    }

    override fun clearQueue() {
        queue.setSongs(emptyList())
        player.stop()
        _queueSongs.value = emptyList()
        idToIndex.clear()
        publish(current = null)
        save()
    }

    /**
     * 冷流：仅在前台 collect 期间轮询进度，不留常驻定时器。
     *
     * **2026-10-18 修「逐字歌词卡、滚动却流畅」**：`player.currentPosition` 只在音频缓冲边界更新
     * （真机实测约 45ms 一跳 ≈22 次/秒），而这条流的下游是 `StateFlow` —— 相同值会被去重，
     * 所以即使把 intervalMs 设成 16ms，下游每秒也只收到 20 来次：逐字着色就是一格一格跳。
     * 滚动是帧驱动的（每个 vsync 都动），体感差异就是这么来的。
     *
     * 加一层 [PositionInterpolator] 之后，每个 tick 的值都在前进（锚点只在播放器给新值时重设），
     * 去重不再吃掉帧；播放器报来新值时立刻对齐，不累积漂移。
     */
    fun positionMsFlow(intervalMs: Long = 250): Flow<Long> = interpolatedPositionFlow(
        intervalMs = intervalMs,
        nowMs = { System.nanoTime() / 1_000_000 },
        sample = { player.currentPosition.coerceAtLeast(0) to player.isPlaying },
    )

    fun release() {
        if (!started) return
        // 淡入淡出是 100ms 一跳直接摸 player 的，release 之后不取消就会踩到已释放实例
        stopCrossfadeTicker()
        stopSleepTicker()
        // 服务销毁不一定经过 onIsPlayingChanged，最后这一段收听位置只能在这里交出去
        stopListenSampler()
        emitListenSample()
        runCatching { appContext.unregisterReceiver(noisyReceiver) }
        player.removeListener(playerListener)
        player.release()
    }

    /** 把队列当前顺序灌进播放器；ExoPlayer 的列表即 UI / 媒体会话看到的列表 */
    private fun syncPlayerList(resumeAtMs: Long, autoplay: Boolean = false) {
        val songs = queue.songs()
        publishQueue(songs)
        // 一次性批量设置：clearMediaItems + 逐条 addMediaItem 在几百首时会把主线程拖到 ANR
        applyItems(songs.map { buildMediaItem(it) }, resumeAtMs, autoplay)
    }

    private fun publishQueue(songs: List<Song>) {
        idToIndex.clear()
        songs.forEachIndexed { i, s -> idToIndex[s.id] = i }
        _queueSongs.value = songs
    }

    private fun applyItems(items: List<MediaItem>, resumeAtMs: Long, autoplay: Boolean) {
        player.setMediaItems(items)
        applyRepeatAndShuffle()

        val index = queue.currentSong?.let { idToIndex[it.id] } ?: -1
        if (index >= 0) {
            player.seekTo(index, resumeAtMs)
            player.prepare()
            // 只有显式的播放指令才置 playWhenReady；换模式/增删曲目不该顺手开播
            if (autoplay) player.playWhenReady = true
        } else {
            player.prepare()
        }
    }

    private fun applyRepeatAndShuffle() {
        player.shuffleModeEnabled = false
        player.repeatMode = when (queue.playMode) {
            PlayMode.Sequential -> Player.REPEAT_MODE_OFF
            PlayMode.SingleRepeat -> Player.REPEAT_MODE_ONE
            PlayMode.ListRepeat, PlayMode.Shuffle -> Player.REPEAT_MODE_ALL
        }
    }

    /** 队列已推进到 currentSong，只移动播放器位置，不重排列表 */
    private fun moveToCurrent(song: Song, resumeAtMs: Long) {
        val index = idToIndex[song.id] ?: run {
            syncPlayerList(resumeAtMs, autoplay = true)
            return
        }
        // 同一首歌且只是从暂停恢复：直接 play()，重新加载会从头播（C# 侧同规则）
        if (player.currentMediaItem?.mediaId == song.id.toString() && !player.isPlaying && resumeAtMs == 0L) {
            player.play()
            publish(song)
            return
        }
        // 在线曲流式起播（CacheDataSource 边下边播 + 落盘）。
        // 但**不能播 outer 免登录外链**：它对 VIP 歌只给 30s 试听、CDN 限速（卡顿根源）。
        // 命中 outer 时先等一次直链解析（单次请求 ~300ms，比整首下载快得多），再开播。
        preBufferedForId = -1
        if (needsResolve(song) && (uriRefresher != null || uriUpgrader != null)) {
            scope.launch {
                // 切歌场景一律强制刷新：缓存里的直链可能刚好过期，拿回来等于没修
                val better = runCatching {
                    uriRefresher?.invoke(song) ?: uriUpgrader?.invoke(song, true)
                }.getOrNull()
                val idx = idToIndex[song.id] ?: return@launch
                if (better.isNullOrBlank()) {
                    // 取不到直链：退回队列里的原地址（总比没声音强）
                    player.seekTo(idx, resumeAtMs)
                    // 上一首刚报错时播放器处于 IDLE：只改 playWhenReady 不会触发加载，
                    // 这里必须显式 prepare，否则队列走到下一首却停住，用户再点播放才响
                    if (player.playbackState == Player.STATE_IDLE) player.prepare()
                    player.playWhenReady = true
                    publish(song)
                    return@launch
                }
                val upgraded = song.copy(filePath = better)
                queue.replaceSong(song.id, upgraded)
                markResolved(song.id)
                player.replaceMediaItem(idx, buildMediaItem(upgraded))
                player.seekTo(idx, 0)
                // 同上：报错后的 IDLE 状态换 item 不会自己 prepare
                if (player.playbackState == Player.STATE_IDLE) player.prepare()
                player.playWhenReady = true
                publish(upgraded)
            }
        } else {
            player.seekTo(index, resumeAtMs)
            if (player.playbackState == Player.STATE_IDLE) player.prepare()
            player.playWhenReady = true
            publish(song)
        }
    }

    private fun buildMediaItem(song: Song): MediaItem {
        val builder = MediaItem.Builder()
            .setUri(uriOf(song))
            .setMediaId(song.id.toString())
        // 网易云直链每次签名都不同：缓存 key 必须与 URL 解耦（对齐 customCacheKey 用法），
        // 否则同一首歌两次播放是两个缓存条目，CacheDataSource 永远 miss。
        // "netease:" 前缀与 :data 的 NeteasePlaylistClient.REMOTE_PREFIX 保持一致（core 不依赖 data）。
        //
        // **必须区分 outer 与直链**：outer 对 VIP 歌返回的是 30 秒试听片段，锁定歌甚至是
        // HTML 404 页；两者共用 key 时，先播过 outer 之后的直链会命中这段脏缓存，
        // 表现成"取链成功（trial=false、size=85MB）但实际仍放 30 秒/直接报源错误"。
        song.remoteId?.takeIf { it.startsWith("netease:") }?.let { rid ->
            val kind = if (song.filePath.contains("outer/url")) "outer" else "direct"
            builder.setCustomCacheKey("$rid:$kind")
        }
        // 通知栏/锁屏/蓝牙歌词页的封面：在线曲是 http URL、本地曲是文件路径，都要塞进 metadata，
        // 否则状态栏媒体条只有一个灰块（media3 的 BitmapLoader 自己会去加载 http 或 file）
        val cover = song.coverArtPath?.takeIf { it.isNotBlank() } ?: song.remoteCoverPath?.takeIf { it.isNotBlank() }
        val artworkUri = cover?.let { path ->
            if (path.startsWith("http", ignoreCase = true)) Uri.parse(path) else runCatching { Uri.fromFile(File(path)) }.getOrNull()
        }
        return builder
            .setMediaMetadata(
                MediaMetadata.Builder()
                    .setTitle(song.title)
                    .setArtist(song.artist)
                    .setAlbumTitle(song.album)
                    .setMediaType(MediaMetadata.MEDIA_TYPE_MUSIC)
                    .setDurationMs(if (song.durationSeconds > 0) song.durationSeconds * 1000L else null)
                    .apply { artworkUri?.let { setArtworkUri(it) } }
                    .build(),
            )
            .build()
    }

    private fun uriOf(song: Song): Uri {
        val path = song.filePath
        return if (path.contains("://")) Uri.parse(path) else Uri.fromFile(File(path))
    }

    /**
     * 数据层注入的直链升级器：给在线曲换更高音质的直链（缓存 key 不变）。
     * 第二个参数为 true 表示**跳过直链缓存强制重取**（播放器报源错误时用）。
     */
    var uriUpgrader: (suspend (Song, Boolean) -> String?)? = null

    /**
     * 强制刷新直链：跳过/清空解析器缓存后重新取链。
     *
     * 与 [uriUpgrader] 的 `force=true` 是同一语义，单独留一个入口是为了让调用点
     * 不必知道第二个参数的约定；解析失败返回 null，由调用方回退原地址。
     */
    var uriRefresher: (suspend (Song) -> String?)? = null

    /**
     * 队列耗尽（顺序播放播完最后一首）时的补货钩子，返回实际追加的曲目数。
     *
     * 私人漫游用它把「3 首一批」接成无限电台：`STATE_ENDED` 时补一嘴再继续播，
     * 不再只能停在最后一首等用户手点。非 FM 场景为 null，行为与旧版一致（暂停）。
     */
    var autoExtendQueue: (suspend () -> Int)? = null

    /** 队列耗尽补货进行中：防止连续 ENDED 回调并发起多轮补货 */
    private var emptyEndGuard = false

    private var ensureJob: kotlinx.coroutines.Job? = null
    /** 本次切歌内已经为哪一首做过"错误后强制重取"，防止 next() 循环 */
    private var repairedSongId = -1
    /** 卡缓冲看门狗：BUFFERING 长时间不动时强制换一条新直链；同一 BUFFERING 窗口最多重试 2 次 */
    private var stallWatcher: kotlinx.coroutines.Job? = null
    private var stallRetryCount = 0

    /**
     * 每首在线曲最近一次成功取直链的时间（毫秒）。
     *
     * 直链带时效（网易云 `expi=1200`，即 20 分钟），而队列可能存活远超这个时长：
     * 冷启动恢复的队列、暂停几小时再继续、随机播回同一首……都会踩到过期链接。
     * 没有记录的一律视为"不知道新不新"→ 起播前重新取一次（一次请求 ~150ms）。
     */
    private val resolvedAt = java.util.concurrent.ConcurrentHashMap<Int, Long>()

    /** 该曲的播放链接是否需要（重新）解析：outer 外链、lx 占位、或直链已超过安全时长 */
    private fun needsResolve(song: Song): Boolean {
        // 只处理在线可解析曲；WebDAV/SMB 等远程源的 URL 是稳定的，不能重取
        if (!isOnlineResolvable(song)) return false
        val path = song.filePath
        if (!path.startsWith("http", ignoreCase = true)) return true
        if (song.remoteId?.startsWith("netease:") == true && path.contains("outer/url")) return true
        val at = resolvedAt[song.id] ?: return true
        return System.currentTimeMillis() - at > URL_TTL_MS
    }

    /** 网易云与 LX 的直链都会过期，需要走 [uriUpgrader]/[uriRefresher] 重新解析。 */
    private fun isOnlineResolvable(song: Song): Boolean {
        val remoteId = song.remoteId ?: return false
        return remoteId.startsWith("netease:") || remoteId.startsWith("lx:")
    }

    private fun markResolved(songId: Int) {
        resolvedAt[songId] = System.currentTimeMillis()
    }

    /**
     * 卡缓冲看门狗：URL 过期 / CDN 节点异常时，播放器常常**不报错**，
     * 只是永远停在 BUFFERING（用户看到的就是"卡播放"）。
     * 连续 [STALL_TIMEOUT_MS] 没有进入 READY 就强制重取一条新直链，
     * 从卡住的位置续播；同一首只修一次，避免网络真的不通时反复重试。
     */
    private fun startStallWatch() {
        if (stallWatcher?.isActive == true) return
        stallWatcher = scope.launch {
            val since = android.os.SystemClock.elapsedRealtime()
            while (true) {
                delay(STALL_POLL_MS)
                if (player.playbackState != Player.STATE_BUFFERING || !player.playWhenReady) {
                    stallWatcher = null
                    return@launch
                }
                val now = android.os.SystemClock.elapsedRealtime()
                if (now - since < STALL_TIMEOUT_MS) continue
                val song = queue.currentSong ?: run { stallWatcher = null; return@launch }
                // 只修网易云在线曲：本地/WebDAV 卡住重取没有意义
                if (song.remoteId?.startsWith("netease:") != true) {
                    stallWatcher = null
                    return@launch
                }
                if (stallRetryCount >= STALL_MAX_RETRY) return@launch
                stallRetryCount++
                val upgrader = uriUpgrader ?: run { stallWatcher = null; return@launch }
                val pos = player.currentPosition
                AppLog.w(TAG, "卡缓冲 ${now - since}ms(第${stallRetryCount}次) → 重取直链 song=${song.title}")
                val better = runCatching { upgrader.invoke(song, true) }.getOrNull()
                if (better.isNullOrBlank()) {
                    AppLog.w(TAG, "卡缓冲重取失败，保持原地址 song=${song.title}")
                    return@launch
                }
                val idx = idToIndex[song.id] ?: return@launch
                if (queue.currentSong?.id != song.id) return@launch
                val upgraded = song.copy(filePath = better)
                queue.replaceSong(song.id, upgraded)
                markResolved(song.id)
                player.replaceMediaItem(idx, buildMediaItem(upgraded))
                if (pos > 0) player.seekTo(idx, pos)
                player.playWhenReady = true
                publish(upgraded)
                return@launch
            }
        }
    }

    /**
     * 起播/切歌兜底：确保当前曲用的是新鲜直链。
     *
     * 覆盖三条此前漏掉的路径：
     * 1. 播放器自己推进（播完/系统控件）不走 [moveToCurrent]；
     * 2. 冷启动从快照恢复的队列，在线曲存的是 outer 占位，用户直接点播放不会取链；
     * 3. 会话内的直链超过 20 分钟有效期，重播时报 403 / 卡缓冲。
     * 切换瞬间播放位置还是 0，替换 media item 不会丢进度。
     */
    private fun ensureCurrentDirect() {
        val song = queue.currentSong ?: return
        if (!needsResolve(song)) return
        if (uriRefresher == null && uriUpgrader == null) return
        ensureJob?.cancel()
        ensureJob = scope.launch {
            val wasPlaying = player.playWhenReady
            // 需要解析 = 手上的地址是 outer 或已超过安全时长，必须强制新链；
            // 用非强制缓存会把同一条过期直链再写回去（「切歌不播」的根因之一）
            val better = runCatching {
                uriRefresher?.invoke(song) ?: uriUpgrader?.invoke(song, true)
            }.getOrNull() ?: return@launch
            val idx = idToIndex[song.id] ?: return@launch
            // 解析期间可能又切歌了：只在它仍是当前曲时替换
            if (player.currentMediaItemIndex != idx || queue.currentSong?.id != song.id) return@launch
            val upgraded = song.copy(filePath = better)
            queue.replaceSong(song.id, upgraded)
            // 先记时间戳再换 item：replaceMediaItem 会同步触发 transition 回调，
            // 否则回调里的 ensureCurrentDirect 会认为"还没解析过"再取一次
            markResolved(song.id)
            val resumeAt = player.currentPosition.coerceAtLeast(0)
            player.replaceMediaItem(idx, buildMediaItem(upgraded))
            // 保留当前位置：暂停超过直链有效期再点播放也会走到这里（needsResolve=true），
            // seekTo(idx, 0) 会把用户进度清回开头
            player.seekTo(idx, resumeAt)
            // 上一次报错后可能停在 IDLE：换 item 后必须显式 prepare，
            // 否则 playWhenReady 已是 true，不会重新触发加载
            if (player.playbackState == Player.STATE_IDLE) player.prepare()
            player.playWhenReady = wasPlaying
            publish(upgraded)
        }
    }

    /**
     * READY 后把「当前 + 后 5 首」里链接不新鲜（outer / 已过期）的在线曲批量升级。
     *
     * 只升级下一首不够：用户从队列里点任意歌、FM 切歌，命中 outer 时
     * 该曲会被服务器限流成 30s 试听（VIP 歌也一样）且 CDN 限速（卡顿）。
     */
    private fun upgradeUpcoming() {
        val currentId = queue.currentSong?.id
        val curIdx = idToIndex[currentId] ?: return
        val all = queue.songs()
        for (offset in 0 until 5) {
            val idx = curIdx + offset
            if (idx >= all.size) break
            val song = all[idx]
            if (song.id == currentId) continue
            if (!needsResolve(song)) continue
            scope.launch {
                val better = uriUpgrader?.invoke(song, false) ?: return@launch
                upgradeQueueItem(song.id, better)
            }
        }
    }

    /** 用直链替换队列中未在播放的那一首；正在播的 item 不换（替换会重头播） */
    fun upgradeQueueItem(songId: Int, url: String) {
        val currentIndex = idToIndex[queue.currentSong?.id] ?: -1
        val index = idToIndex[songId] ?: return
        if (index == currentIndex) return
        val song = queue.songs()[index].copy(filePath = url)
        queue.replaceSong(songId, song)
        player.replaceMediaItem(index, buildMediaItem(song))
        markResolved(songId)
    }

    /**
     * 更新某一首的**封面路径**，不动播放进度。
     *
     * 封面是异步补出来的（远程曲从标签抽图落盘后写回库）。当前正在播的那一首如果不更新
     * media item 的 metadata，通知栏 / 锁屏 / 蓝牙的 `artworkUri` 会一直是空的 ——
     * 但**不能**像 [upgradeQueueItem] 那样简单 `replaceMediaItem`：换 item 会重新 prepare
     * 并从头播。所以这里先把位置与播放意图记下来，换完再 seek 回去。
     *
     * @param keepPosition 是否保住播放位置。当前曲传 true；非当前曲没有"位置"可言，传 false。
     */
    fun updateCoverArt(songId: Int, coverArtPath: String?, keepPosition: Boolean = true) {
        val index = idToIndex[songId] ?: return
        val song = queue.songs().getOrNull(index) ?: return
        if (song.coverArtPath == coverArtPath) return

        val updated = song.copy(coverArtPath = coverArtPath)
        queue.replaceSong(songId, updated)

        val wasCurrent = player.currentMediaItemIndex == index
        if (wasCurrent) {
            // 当前曲：记下位置与播放意图，换 item 后复位，否则会从头播
            val position = player.currentPosition
            val wasPlaying = player.playWhenReady
            player.replaceMediaItem(index, buildMediaItem(updated))
            if (keepPosition && position > 0) player.seekTo(index, position)
            player.playWhenReady = wasPlaying
        } else {
            player.replaceMediaItem(index, buildMediaItem(updated))
        }

        // 队列流与状态里的 currentSong 都是 UI 的读取源，一起换掉
        publishQueue(queue.songs())
        if (queue.currentSong?.id == songId) publish(queue.currentSong)
        // 队列快照落盘，重启后不需要重新等一次封面才能恢复这张图
        save()
    }

    /**
     * 标签补全后刷新队列里的文本元数据，并同步到播放页的 [PlaybackUiState.currentSong]。
     *
     * 只更新队列与 UI 状态，不替换 MediaItem：音频源没变，替换 item 会重新 prepare，
     * 正在播的歌会卡一下甚至从头开始。通知栏的元数据等下一次换曲时自然会用新队列。
     */
    fun updateSongMetadata(songId: Int, fresh: Song): Boolean {
        val index = idToIndex[songId] ?: return false
        val song = queue.songs().getOrNull(index) ?: return false
        val merged = song.copy(
            title = fresh.title.ifBlank { song.title },
            artist = fresh.artist.ifBlank { song.artist },
            album = fresh.album.ifBlank { song.album },
            durationSeconds = if (fresh.durationSeconds > 0) fresh.durationSeconds else song.durationSeconds,
            bitrateKbps = if (fresh.bitrateKbps > 0) fresh.bitrateKbps else song.bitrateKbps,
            trackNumber = if (fresh.trackNumber > 0) fresh.trackNumber else song.trackNumber,
            year = if (fresh.year > 0) fresh.year else song.year,
            genre = fresh.genre ?: song.genre,
            // 空路径也是权威值：保存时选了「仅内嵌」会清空外挂路径，快照必须跟着清，
            // 否则播放页/歌词页还会继续读旧的外挂歌词与封面。
            coverArtPath = fresh.coverArtPath,
            lyricsPath = fresh.lyricsPath,
            remoteId = fresh.remoteId ?: song.remoteId,
            remoteCoverPath = fresh.remoteCoverPath,
        )
        if (merged == song) return false
        queue.replaceSong(songId, merged)
        publishQueue(queue.songs())
        if (queue.currentSong?.id == songId) publish(queue.currentSong)
        // 补全/改写后的标题、歌手、专辑与封面路径一并进入队列快照，
        // 避免进程重启后恢复到补全前的骨架行
        save()
        return true
    }

    var onListenStarted: ((Int) -> Unit)? = null
    private val listens = ListenCounter()

    /**
     * 播放中的采样，给统计侧累计"这一次听到了哪儿"。
     *
     * 传 `player.isPlaying`（真的在出声）而不是状态里的 isPlaying —— 后者是**用户意图**
     * `playWhenReady`，缓冲期间它为真但并没有在放，按意图累计会把等待时间算成收听时长。
     */
    var onListenSample: ((songId: Int, positionMs: Long, playing: Boolean) -> Unit)? = null

    private var listenWatcher: kotlinx.coroutines.Job? = null

    private fun emitListenSample() {
        val sink = onListenSample ?: return
        sink(queue.currentSong?.id ?: 0, player.currentPosition, player.isPlaying)
    }

    /**
     * 采样节奏 1 秒：它只决定"暂停/退出时最后停在哪"的误差 —— 1 秒足够，再快就是白烧 CPU。
     *
     * 自动切歌时 `isPlaying` 一直为真，所以 [publish] 那一次采样报的已经是**下一首**；
     * 上一首的尾巴由 :data 侧在下次 `record()` 时补交，不靠这里。
     */
    private fun startListenSampler() {
        if (listenWatcher?.isActive == true) return
        listenWatcher = scope.launch {
            while (true) {
                emitListenSample()
                delay(LISTEN_SAMPLE_MS)
            }
        }
    }

    private fun stopListenSampler() {
        listenWatcher?.cancel()
        listenWatcher = null
    }

    /**
     * 音频会话就绪时回调（STATE_READY）。:core 不认识 android.media.audiofx，音效层由 :data 接。
     *
     * 为什么不在播放器建好时就给会话 id：ExoPlayer 在 AudioTrack 创建前 `audioSessionId` 是 0，
     * 挂到 0 等于把均衡器绑到全局会话上，对歌曲不生效且之后不会再更新（C# 侧踩过，注释里写着）。
     */
    var onAudioSessionReady: ((Int) -> Unit)? = null

    private fun publish(current: Song? = queue.currentSong, error: String? = null) {
        _state.value = _state.value.copy(
            currentSong = current,
            mode = queue.playMode,
            isFmMode = queue.isFmMode,
            queueSize = _queueSongs.value.size,
            isPlaying = player.playWhenReady,
            isBuffering = player.playbackState == Player.STATE_BUFFERING,
            durationMs = if (player.duration > 0) player.duration else (current?.durationSeconds ?: 0) * 1000L,
            error = error,
        )
        val s = _state.value
        AppLog.i(TAG, "state song=${current?.id} mode=${s.mode} playing=${s.isPlaying} size=${s.queueSize} err=$error")
        // 暂停/停止也走这里：把最后的位置交出去，统计侧才知道这次听到了哪儿
        emitListenSample()
        // 没接监听器时**不许**推进计数器：否则 restore() 那一次 publish 就把当前歌"用掉"了，
        // 之后同一首再怎么播都不会再记 —— 真机上就是这么漏的（队列里恢复出的歌与用户点的正是同一首）
        val listener = onListenStarted
        if (listener != null) {
            if (s.queueSize == 0) listens.onQueueCleared()
            listens.onPublish(current?.id ?: 0, s.isPlaying)?.let { id -> listener(id) }
        }
    }

    fun save() {
        val snapshot = queue.snapshot()
        if (snapshot.songs.isEmpty()) return
        // 几百首的队列编码不该占主线程
        scope.launch(Dispatchers.IO) { store.put(KEY, QueueSnapshotCodec.encode(snapshot)) }
    }

    /** 冷启动恢复：读盘、解码、几百首的 MediaItem 构造全在 IO，只有落到播放器这一步占主线程 */
    private suspend fun restore() {
        val snapshot = withContext(Dispatchers.IO) {
            val text = store.get(KEY) ?: return@withContext null
            runCatching { QueueSnapshotCodec.decode(text) }.getOrNull()
        } ?: return
        if (snapshot.songs.isEmpty()) return
        queue.restorePersisted(snapshot.songs, snapshot.currentIndex, snapshot.mode)
        // **先给当前曲换上新鲜直链，再把队列灌进播放器**：
        // 恢复的队列里在线曲全是 outer 占位，若直接 prepare，播放器会立刻去加载 outer ——
        // VIP 歌被 302 到 404 页，加载阶段就卡在 HTML 上，之后即使 replaceMediaItem
        // 换成直链也可能停在 BUFFERING 不再就绪（用户看到的"重启后点播放一直不出声"）。
        // 这里同步取一条直链（~200ms，suspend 不占主线程），让 buildMediaItem 首次就装上可播地址。
        queue.currentSong?.let { cur ->
            if (needsResolve(cur) && uriUpgrader != null) {
                val better = runCatching { uriUpgrader?.invoke(cur, false) }.getOrNull()
                if (!better.isNullOrBlank()) {
                    queue.replaceSong(cur.id, cur.copy(filePath = better))
                    markResolved(cur.id)
                }
            }
        }
        val songs = queue.songs()
        publishQueue(songs)
        val items = withContext(Dispatchers.IO) { songs.map { buildMediaItem(it) } }
        // 恢复期间用户可能已经手动点播，别再拿恢复前的旧队列盖回去
        if (player.mediaItemCount != 0) return
        applyItems(items, resumeAtMs = 0, autoplay = false)
        player.playWhenReady = false
        publish()
        // 快照里的在线曲是 outer 占位（直链会过期，不落库），恢复后先把当前曲的直链补上：
        // 用户点播放时就不会卡在 302/HTML 上
        ensureCurrentDirect()
    }

    private val playerListener = object : Player.Listener {
        override fun onIsPlayingChanged(isPlaying: Boolean) {
            // 不要再往 isPlaying 里写这个值 —— 那个字段的含义是"用户意图"(playWhenReady)，
            // 由 publish() 单点推导。两处用不同定义写同一个字段，就会出现
            // "日志说 playing=true、按钮却画着 ▶" 这种自相矛盾的界面。
            publish()
            if (isPlaying) {
                queue.currentSong?.let { save() }
                startCrossfadeTicker()
                startListenSampler()
                if (prebufferWatcher?.isActive != true) {
                    prebufferWatcher = scope.launch {
                        while (true) {
                            delay(PREBUFFER_POLL_MS)
                        }
                    }
                }
            } else {
                prebufferWatcher?.cancel()
                prebufferWatcher = null
                stopCrossfadeTicker()
                stopListenSampler()
            }
        }

        override fun onPlaybackStateChanged(playbackState: Int) {
            when (playbackState) {
                Player.STATE_BUFFERING -> {
                    _state.value = _state.value.copy(isBuffering = true)
                    // 诊断线索：卡死场景下（重启恢复 / 直链过期）日志里只有它，没有 READY。
                    // kind 区分 outer 占位与直链 —— 一直是 outer 说明升级链路没跑起来
                    val cur = queue.currentSong
                    AppLog.d(
                        TAG,
                        "BUFFERING song=${cur?.id} kind=" +
                            (if (cur?.filePath?.contains("outer/url") == true) "outer" else "direct") +
                            " pos=${player.currentPosition}",
                    )
                    startStallWatch()
                }
                Player.STATE_READY -> {
                    AppLog.i(TAG, "READY song=${queue.currentSong?.title}")
                    stallWatcher?.cancel()
                    stallWatcher = null
                    upgradeUpcoming()
                    _state.value = _state.value.copy(
                        isBuffering = false,
                        durationMs = if (player.duration > 0) player.duration else _state.value.durationMs,
                    )
                    // 列表位置可能由系统控件改变，回来时把队列索引对齐并预缓冲下一首
                    syncQueueIndexToPlayer()
                    // 到这儿 AudioTrack 已经建好，会话 id 才是真值 —— 音效层挂在这里
                    onAudioSessionReady?.invoke(player.audioSessionId)
                }

                Player.STATE_ENDED -> {
                    if (player.repeatMode == Player.REPEAT_MODE_OFF) {
                        val refill = autoExtendQueue
                        if (refill == null) {
                            player.pause()
                        } else if (!emptyEndGuard) {
                            // 私人漫游：最后一批播完不是"结束"，先补货再继续。
                            // 补货为空才暂停；成功后从新追加的第一首起播。
                            emptyEndGuard = true
                            scope.launch {
                                val added = runCatching { refill.invoke() }.getOrDefault(0)
                                AppLog.i(TAG, "queue ended, auto-extend added=$added")
                                if (added > 0) {
                                    // ENDED 之后追加列表不会自己动起来：先定位到新曲再 prepare
                                    val firstNew = (player.mediaItemCount - added).coerceAtLeast(0)
                                    if (player.playbackState == Player.STATE_ENDED) {
                                        player.seekTo(firstNew, 0)
                                        player.prepare()
                                    }
                                    player.playWhenReady = true
                                } else {
                                    player.pause()
                                }
                                emptyEndGuard = false
                            }
                        }
                    }
                }

                // IDLE 不能自己写 isPlaying=false：意图(playWhenReady)可能仍是 true，
                // 那样按钮画着 ▶ 而 togglePlayPause() 会把 true 翻成 false —— 同一个值再发布一次，
                // StateFlow 去重、不重绘，按钮就"点了没反应"。字段只在 publish() 里定义。
                Player.STATE_IDLE -> {
                    stallWatcher?.cancel()
                    stallWatcher = null
                    publish()
                }
            }
        }

        override fun onEvents(player: Player, events: Player.Events) {
            if (events.containsAny(
                    Player.EVENT_TIMELINE_CHANGED,
                    Player.EVENT_MEDIA_ITEM_TRANSITION,
                )
            ) {
                syncQueueIndexToPlayer()
            }
            // 换曲（含单曲循环回到本曲）是"这一首唱完了"的唯一可靠信号：
            // 睡眠定时设了「播完当前歌曲后停止」时要在这里收尾
            if (events.contains(Player.EVENT_MEDIA_ITEM_TRANSITION)) {
                repairedSongId = -1
                // 真正换曲才重置看门狗重试计数：replaceMediaItem（同 index 替换当前曲）
                // 不触发这个事件，计数不会被打断 —— 这正是想要的语义
                stallRetryCount = 0
                // 自动切歌不走 moveToCurrent：若目标是 outer 外链，这里必须补一次直链解析
                ensureCurrentDirect()
                onTrackEnded()
            }
        }

        override fun onPlayerError(error: PlaybackException) {
            publish(error = error.errorCodeName + ": " + (error.message ?: ""))
            // 竞态/解码器故障会在切歌后立即再触发错误，无脑切歌会形成崩溃循环
            // （C# 侧实测：flac 解码丢帧 → BufferPool 耗尽 → 堆 7MB→99MB → GC 165ms → 被 LMK 杀）。
            val now = android.os.SystemClock.elapsedRealtime()
            val withinBackoff = now - lastPlayerErrorAtMs < ERROR_BACKOFF_MS
            lastPlayerErrorAtMs = now

            // 在线曲的"源错误"多半是直链过期或 outer 被服务器拒绝（302 到错误页）。
            // 这类错误优先强制重取一次直链；**不受 5 秒退避限制** —— 退避是为了防解码器
            // 连环崩溃，不该把链接修复也一起挡掉（旧逻辑在退避窗口内直接 pause，
            // 用户看到的就是「切歌不播」）。每首只修一次，防止和 next() 形成循环。
            val song = queue.currentSong
            val canRefresh = uriRefresher != null || uriUpgrader != null
            val isResolvable = song != null && isOnlineResolvable(song)
            if (song != null && isResolvable && canRefresh && repairedSongId != song.id && isSourceError(error)) {
                repairedSongId = song.id
                AppLog.w(TAG, "onPlayerError ${error.errorCodeName} → 强制刷新直链 song=${song.title}")
                scope.launch {
                    val better = runCatching {
                        uriRefresher?.invoke(song) ?: uriUpgrader?.invoke(song, true)
                    }.getOrNull()
                    val idx = idToIndex[song.id]
                    if (better.isNullOrBlank() || idx == null || queue.currentSong?.id != song.id) {
                        if (queue.upcomingSongs(1).isNotEmpty()) next() else player.pause()
                        return@launch
                    }
                    val upgraded = song.copy(filePath = better)
                    queue.replaceSong(song.id, upgraded)
                    markResolved(song.id)
                    player.replaceMediaItem(idx, buildMediaItem(upgraded))
                    player.seekTo(idx, 0)
                    // 报错后播放器处于 IDLE，换 item 不会自己 prepare，
                    // 而 playWhenReady 本来就是 true，再设一次也不会触发 → 会永远停在无声状态
                    player.prepare()
                    player.playWhenReady = true
                    publish(upgraded)
                }
                return
            }
            // 已修过仍报错 / 非直链问题：退避期内先暂停，避免连环切歌
            if (withinBackoff) { player.pause(); return }
            if (queue.upcomingSongs(1).isNotEmpty()) next() else player.pause()
        }
    }

    /** 流媒体源类错误（HTTP / 文件读取 / 容器解析）——直链失效的典型表现 */
    private fun isSourceError(error: PlaybackException): Boolean {
        val name = error.errorCodeName
        return name.contains("IO_") || name.contains("SOURCE") || name.contains("PARSING")
    }

    /** 系统控件（锁屏/车机/耳机）可能直接改播放器位置，这里把队列索引拉齐 */
    private fun syncQueueIndexToPlayer() {
        val index = player.currentMediaItemIndex
        val song = _queueSongs.value.getOrNull(index) ?: return
        if (queue.currentSong?.id != song.id) {
            queue.selectSong(song.id)
            preBufferedForId = -1
            // 卡缓冲重试次数是"每首"的预算，不随切歌归零的话前 3 次用完后
            // 后面所有歌都不再兜底
            stallRetryCount = 0
            publish(song)
            save()
        }
    }

    private companion object {
        const val TAG = "CatClawPlayback"
        const val KEY = "play_queue_snapshot"
        const val ACTION_AUDIO_BECOMING_NOISY = "android.media.AUDIO_BECOMING_NOISY"
        const val PREBUFFER_POLL_MS = 500L

        /** 淡入淡出的推进节奏：4 秒窗口按 500ms 走只有 8 级，听得出台阶 */
        const val CROSSFADE_TICK_MS = 100L

        /** 睡眠定时按秒走：规则本身就是"每秒一格"，快了没有意义 */
        const val SLEEP_TICK_MS = 1_000L

        /** 听歌时长的采样节奏，见 [onListenSample] */
        const val LISTEN_SAMPLE_MS = 1_000L
        const val ERROR_BACKOFF_MS = 5_000L

        /**
         * 直链安全时长（15 分钟）。网易云直链 `expi` 是 1200 秒（20 分钟），
         * 留 5 分钟余量，超时后起播前重新取链，避免 403 / 卡缓冲。
         */
        const val URL_TTL_MS = 15 * 60 * 1000L

        /** 卡缓冲判定：连续 8 秒没进 READY 就重取直链（正常取链/缓冲 < 2 秒） */
        const val STALL_TIMEOUT_MS = 8_000L
        const val STALL_POLL_MS = 500L

        /**
         * 看门狗同一首歌最多重试次数。**不能用"每首一次"记账**：replaceMediaItem 替换
         * 当前曲不触发 MEDIA_ITEM_TRANSITION，记账字段不会被重置，第二次卡住就永远
         * 无人处理（重启恢复后永久卡死的根因之一）。两次都修不好多半是网络真不通，
         * 继续重试只会与 next()/错误重试互相纠缠。
         */
        const val STALL_MAX_RETRY = 2
    }
}
