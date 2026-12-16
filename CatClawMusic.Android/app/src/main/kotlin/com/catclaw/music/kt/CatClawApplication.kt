package com.catclaw.music.kt

import android.app.Application
import com.catclaw.music.kt.core.diagnostic.AppLog
import com.catclaw.music.kt.core.playback.RemoteAuthDataSources
import com.catclaw.music.kt.data.diagnostic.CrashReporter
import com.catclaw.music.kt.data.diagnostic.DiagnosticLogStore
import com.catclaw.music.kt.data.media.CoverVersion
import com.catclaw.music.kt.data.db.sync.NetworkSyncDao
import com.catclaw.music.kt.data.netease.NeteaseLoginClient
import com.catclaw.music.kt.data.remote.RemoteCoverPathRepair
import com.catclaw.music.kt.data.settings.CacheSettings
import com.catclaw.music.kt.lyrico.write.SongMetadataRefreshBus
import com.catclaw.music.kt.ui.screen.NetworkSyncScheduler
import com.catclaw.music.kt.ui.screen.LibraryNewSongWatcher
import dagger.hilt.android.HiltAndroidApp
import javax.inject.Inject
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

// Application 只挂 @HiltAndroidApp：它自己就会做成员注入，
// 再加 @AndroidEntryPoint 会被 Hilt 判成"两个入口注解同时存在"而拒绝编译
@HiltAndroidApp
class CatClawApplication : Application() {

    @Inject
    lateinit var diagnosticLog: DiagnosticLogStore

    @Inject
    lateinit var crashReporter: CrashReporter

    @Inject
    lateinit var neteaseLogin: NeteaseLoginClient

    @Inject
    lateinit var cacheSettings: CacheSettings

    @Inject
    lateinit var networkSyncDao: NetworkSyncDao

    @Inject
    lateinit var networkSyncScheduler: NetworkSyncScheduler

    @Inject
    lateinit var libraryNewSongWatcher: LibraryNewSongWatcher

    @Inject
    lateinit var remoteCoverPathRepair: RemoteCoverPathRepair

    @Inject
    lateinit var coverVersion: CoverVersion

    @Inject
    lateinit var metadataRefreshBus: SongMetadataRefreshBus

    /** 会话续期定时器：只在进程存活期间跑，App 被杀就停（下次启动 30 秒后自动续上） */
    private val sessionScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    override fun onCreate() {
        super.onCreate()
        // 门面在 :core，落盘实现在 :data —— 这里是一次性的接线，
        // 之后任何模块都能 AppLog.xxx 而不必依赖 :data
        AppLog.attach(diagnosticLog)
        // 未捕获异常落盘（见 CrashReporter）。挂在这里而不是各 Activity：
        // 崩溃可能发生在任何线程、任何界面之前
        crashReporter.install()
        // 播放缓存（media3 SimpleCache）也要守「缓存上限」：之前它固定 1GB，
        // 设置页却只统计音乐缓存，于是显示「已用 0.0 / 上限 500MB」而系统里躺着 1GB。
        // 必须在第一次播放（SimpleCache 创建）之前设置；顺带清掉超出新上限的旧数据。
        RemoteAuthDataSources.configureLimitMb(cacheSettings.sizeMbSnapshot())
        RemoteAuthDataSources.trimIfOverLimit(this)
        // 网易云会话续期：30 秒后首检，之后每 6 小时（与插件一致）。
        // 只在已登录时真正发请求；未登录 refreshSession 直接返回 false。
        // 自动同步任务在设备重启 / 应用升级后会丢，启动时按数据库里的同步对重新登记。
        sessionScope.launch {
            runCatching {
                networkSyncDao.pairs().forEach { pair ->
                    if (pair.autoEnabled) networkSyncScheduler.schedule(pair)
                    else networkSyncScheduler.cancel(pair.id)
                }
            }
        }
        // 旧 WebDAV/SMB 导入曾把逐曲同名封面错当目录封面，导致同目录所有歌指向同一张图。
        // 清理这些错配后重新读内嵌封面；正确同名侧车/cover/folder 通用图不受影响。
        sessionScope.launch {
            runCatching {
                if (remoteCoverPathRepair.repairLegacyMisassigned() > 0) {
                    coverVersion.bump()
                    metadataRefreshBus.notifyChanged(0)
                }
            }
        }
        // 「音乐库新增歌曲时同步」：应用存活期间新歌入库即触发对应同步对。
        libraryNewSongWatcher.start(sessionScope)
        sessionScope.launch {
            delay(30_000)
            while (true) {
                runCatching { neteaseLogin.refreshSession() }
                delay(6 * 60 * 60 * 1000L)
            }
        }
    }
}
