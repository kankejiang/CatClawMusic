package com.catclaw.music.kt.ui.remote

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.model.ProtocolType
import com.catclaw.music.kt.core.model.isMediaServer
import com.catclaw.music.kt.core.model.SongSource
import com.catclaw.music.kt.core.playback.PlayerController
import com.catclaw.music.kt.data.db.ConnectionDao
import com.catclaw.music.kt.data.download.MusicDownloader
import com.catclaw.music.kt.data.db.LibraryDao
import com.catclaw.music.kt.data.db.SongListItem
import com.catclaw.music.kt.data.db.toModel
import com.catclaw.music.kt.data.db.toSong
import com.catclaw.music.kt.data.remote.EmbyClient
import com.catclaw.music.kt.data.remote.EmbyImporter
import com.catclaw.music.kt.data.remote.PlexClient
import com.catclaw.music.kt.data.remote.PlexImporter
import com.catclaw.music.kt.data.remote.SubsonicClient
import com.catclaw.music.kt.data.remote.SyncProgress
import com.catclaw.music.kt.data.remote.WebDavClient
import com.catclaw.music.kt.data.remote.WebDavImporter
import com.catclaw.music.kt.data.remote.RemoteFile
import com.catclaw.music.kt.data.remote.StreamDirImporter
import com.catclaw.music.kt.data.dlna.DlnaClient
import com.catclaw.music.kt.data.dlna.DlnaImporter
import com.catclaw.music.kt.data.ftp.FtpProbe
import com.catclaw.music.kt.data.nfs.NfsProbe
import com.catclaw.music.kt.data.sftp.SftpProbe
import com.catclaw.music.kt.data.smb.SmbImporter
import com.catclaw.music.kt.data.smb.SmbProbe
import com.catclaw.music.kt.data.remote.SubsonicImporter
import com.catclaw.music.kt.data.remote.RemoteMetadataBackfiller
import com.catclaw.music.kt.data.media.RemoteCoverBackfiller
import com.catclaw.music.kt.lyrico.write.SongMetadataRefreshBus
import com.catclaw.music.kt.data.service.PlaybackSessionStarter
import dagger.hilt.android.lifecycle.HiltViewModel
import javax.inject.Inject
import kotlin.coroutines.cancellation.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import com.catclaw.music.kt.data.smb.SmbTarget
import com.catclaw.music.kt.data.smb.SmbBrowser
import com.catclaw.music.kt.core.smb.SmbPath

/**
 * 远程页要给用户看的一句话。
 *
 * 为什么是类型而不是现成的字符串：本端语言是应用内切换的（Activity 的 `attachBaseContext`
 * 里覆盖 configuration），ViewModel 拿到的 application context **不一定带这个覆盖**，
 * 在那边 `getString` 会拿到错语言。所以 VM 只报"发生了什么"，措辞交给页面组合期的 `stringResource`。
 */
sealed interface RemoteMessage {
    data object NeedHost : RemoteMessage
    data class TestResult(val ok: Boolean, val detail: String) : RemoteMessage
    data class SyncResult(val scanned: Int, val inserted: Int, val updated: Int, val elapsedMs: Long) : RemoteMessage

    /** 补全元数据的结果：四个数分开报，「跳过」和「失败」不是一回事 */
    data class BackfillResult(
        val total: Int,
        val updated: Int,
        val skipped: Int,
        val failed: Int,
        val elapsedMs: Long,
    ) : RemoteMessage

    data class Failed(val detail: String) : RemoteMessage
}

/** 发现 tab 的远程音源：配置 → ping 测试 → 导库 → 直接播 */
@HiltViewModel
class RemoteViewModel @Inject constructor(
    private val connectionDao: ConnectionDao,
    libraryDao: LibraryDao,
    private val importer: SubsonicImporter,
    private val embyImporter: EmbyImporter,
    private val plexImporter: PlexImporter,
    private val webDavImporter: WebDavImporter,
    private val smbImporter: SmbImporter,
    private val streamDirImporter: StreamDirImporter,
    private val dlnaImporter: DlnaImporter,
    private val controller: PlayerController,
    private val session: PlaybackSessionStarter,
    private val downloader: MusicDownloader,
    private val backfiller: RemoteMetadataBackfiller,
    private val coverBackfiller: RemoteCoverBackfiller,
    private val metadataRefreshBus: SongMetadataRefreshBus,
) : ViewModel() {

    val downloadTasks = downloader.tasks
    val cachedSongIds = downloader.cachedSongIds
        .stateIn(viewModelScope, SharingStarted.WhileSubscribed(5_000), emptyList())

    /** 下载远程曲：断线后再次点击即从 .part 续传 */
    fun download(song: com.catclaw.music.kt.core.model.Song) = downloader.enqueue(song)

    fun cancelDownload(songId: Int) = downloader.cancel(songId)

    val profiles: StateFlow<List<ConnectionProfile>> = connectionDao.observeAll()
        .map { rows -> rows.map { it.toModel() } }
        .stateIn(viewModelScope, SharingStarted.WhileSubscribed(5_000), emptyList())

    val remoteSongs: StateFlow<List<SongListItem>> = libraryDao.observeRemoteSongs()
        .stateIn(viewModelScope, SharingStarted.WhileSubscribed(5_000), emptyList())

    /**
     * 播放到远程曲、且这首歌还缺东西（时长/歌手 或 封面）→ 自动补一轮。
     *
     * 用户不该需要知道「补全」是个手动按钮。一次会话只自动触发一次：
     * 补完库就干净了，后面播放到的歌如果还缺，说明上一轮没跑完或断网，手动按钮兜底。
     *
     * **封面与元数据是两轮**：判据不同（前者看 CoverArtPath 空，后者看 Duration/ArtistId），
     * 而且封面要落盘 —— 合成一轮会让「元数据早已齐全但没封面」的歌被整批漏掉。
     */
    /**
     * **不在导入后自动补元数据/封面。**
     *
     * 一次补全要逐首读远端文件（每首 256KB；FLAC/APE 还会再读 2MB；M4A 可能要读
     * 8MB 尾部），1226 首 × 4 并发是分钟级的事。用户只是点了「导入曲库」，
     * 却在前台等一轮后台网络任务跑完 —— 表现就是「导入特别慢」。
     *
     * MAUI 那边同样不自动做：`RemoteMusicSettingsViewModel.SyncProfileAsync` 只跑
     * `ScanAsync(quickScan: true)`，扫完即结束；元数据与封面都是**用户手动点按钮**
     * （页面上「补全元数据」/「补全封面」两颗）。
     *
     * 所以扫描只管把文件名、大小、路径入库 —— 这些在列目录时就拿到了，不需要额外请求。
     */
    private val _busy = MutableStateFlow(false)
    val busy: StateFlow<Boolean> = _busy

    /**
     * WebDAV 目录浏览的一层状态。表单里那格 BasePath 此前只能手打，
     * 打错一个字符就是"连得上却导不到歌"，所以给它一个逐层点选出来的入口。
     */
    data class RemoteBrowser(        val path: String,
        val dirs: List<RemoteFile>,
        val busy: Boolean,
        val error: String?,
        /**
         * SMB 专用：正在选**共享**（而不是共享内的目录）。
         *
         * 共享名不必先手填 —— 打开浏览器时若还没定共享，先列出来让用户点一个，
         * 点完自动填进表单再进目录树。这是 MAUI 的行为，也是所有 SMB 客户端的常规做法。
         */
        val pickingShare: Boolean = false,
        /**
         * 当前层有多少**文件**（不含目录）。
         *
         * 用来区分「空目录」和「只有文件、没有子目录」：NAS 上 `music` 这类共享
         * 常常根目录平铺上千首歌。只显示"没有子目录"会让人以为坏了，
         * 而这时用户要选的恰好是当前这层。
         */
        val fileCount: Int = 0,
    )

    /**
     * 一次浏览请求的结果（IO 线程产出、主线程消费）。
     *
     * 不用嵌套 `Pair`：那东西一旦扩到三个字段就没人读得懂谁是谁了。
     */
    private data class Loaded(
        val items: List<RemoteFile>,
        val picking: Boolean,
        val fileCount: Int = 0,
    )

    private val _browse = MutableStateFlow<RemoteBrowser?>(null)
    val browse: StateFlow<RemoteBrowser?> = _browse.asStateFlow()

    /**
     * 用**表单当前这份**去列目录：用户是边填边试的，读已保存的那条会浏览到另一台服务器。
     *
     * 子目录的 `path` 直接就能当新的 BasePath —— 它是含 `/dav` 前缀的服务器绝对路径，
     * 而 `buildUrl` 有"带前缀不重复拼"的守卫。第一条是 PROPFIND 返回目录自身，按路径剔掉。
     *
     * BasePath 还空着时先走一遍 `test()` 的那套探测（空前缀 → /dav → /webdav）：
     * 直接打服务器根多半是 404，真机就是这样第一次点「浏览目录」报"列目录失败"的。
     * 探到的那一层要回写进浏览状态，后面「用这个目录」才会填对路径。
     */
    fun browseWebDav(profile: ConnectionProfile, path: String) {
        _browse.value = RemoteBrowser(path, emptyList(), busy = true, error = null)
        viewModelScope.launch(Dispatchers.IO) {
            val outcome = runCatching {
                val client = WebDavClient(profile.copy(basePath = path))
                var at = path
                if (at.isBlank() || at == "/") {
                    val probed = client.test()
                    if (!probed.ok) error(probed.message)
                    at = probed.davPrefix.ifBlank { "/" }
                }
                val dirs = client.list(at)
                    .filter { it.isDirectory && it.path.trimEnd('/') != at.trimEnd('/') }
                    .sortedBy { it.name.lowercase() }
                at to dirs
            }
            withContext(Dispatchers.Main) {
                _browse.value = outcome.fold(
                    onSuccess = { (at, dirs) -> RemoteBrowser(at, dirs, busy = false, error = null) },
                    onFailure = { RemoteBrowser(path, emptyList(), busy = false, error = it.message ?: "PROPFIND") },
                )
            }
        }
    }

    fun closeWebDavBrowser() {
        // 关浏览器的同时把 SMB 会话也释放掉：它持有 TCP 连接与登录会话，
        // 留着会占 NAS 的并发配额（真机上表现为下一次浏览要等很久）
        runCatching { smbSession?.close() }
        smbSession = null
        _browse.value = null
    }

    /**
     * 浏览期间复用的 SMB 会话。
     *
     * 逐层浏览是连续多次列目录，每次重建连接要付 connect + auth + tree（真机约 177ms）。
     * 复用后只在**第一次**付这笔钱。换连接/换共享时置空重建。
     */
    private var smbSession: SmbBrowser.BrowseSession? = null
    private var smbSessionKey: String? = null

    /** 共享列表短时缓存：枚举一次 ~590ms，用户来回进出时不必每次重查 */
    private data class ShareCache(val key: String, val shares: List<String>, val at: Long)

    private var shareCache: ShareCache? = null

    private companion object {
        /** 共享列表缓存有效期。共享增删是低频操作，1 分钟足够 */
        const val SHARE_CACHE_MS = 60_000L
    }

    /**
     * SMB 浏览。**共享名不是必填项**：
     *
     * - 表单里已填共享名 → 直接进共享根目录，逐级选文件夹。
     * - 没填 → 先列出服务器上的共享（[SmbBrowser.listShares]），点一个自动填进表单，
     *   再进该共享内部选目录。这正是 MAUI 的行为（`IsShare` 那一档），
     *   也是所有 SMB 客户端的常规做法 —— 用户不该被迫先知道共享叫什么。
     *
     * 路径是**共享内相对路径**（`\` 分隔），与 WebDAV 的服务器绝对 URL 是两套语义。
     */
    fun browseSmb(profile: ConnectionProfile, path: String) {
        val target = SmbTarget(
            host = profile.host.trim(),
            port = profile.port,
            user = profile.userName,
            password = profile.password,
            domain = profile.domainName.orEmpty(),
            share = profile.shareName.orEmpty().trim(),
        )
        val at = SmbPath.normalize(path)
        _browse.value = RemoteBrowser(at, emptyList(), busy = true, error = null)
        viewModelScope.launch(Dispatchers.IO) {
            val outcome = runCatching {
                if (target.share.isBlank()) {
                    // 还没定共享：真正枚举服务器上的共享（NetShareEnum）。
                    // 不再用候选名探测 —— 那只认写死的名字，真机上大半共享都探不到。
                    //
                    // 同一台主机的列表在 [SHARE_CACHE_MS] 内复用：枚举一次要 ~590ms，
                    // 而用户在"选共享 → 退出来改端口 → 再进去"这类来回里会重复触发。
                    // 共享列表几乎不变，短时缓存既省时间又不会显示过期内容。
                    val cacheKey = "${target.host}|${target.port}|${target.user}"
                    val now = System.currentTimeMillis()
                    val cached = shareCache
                    val shares = if (cached != null && cached.key == cacheKey && now - cached.at < SHARE_CACHE_MS) {
                        cached.shares
                    } else {
                        SmbBrowser.listShares(target).also {
                            shareCache = ShareCache(cacheKey, it, now)
                        }
                    }
                    Loaded(
                        items = shares.map { name ->
                            RemoteFile(
                                name = name,
                                // 共享用 `\\name` 表示，和共享内目录（`\dir`）区分开，
                                // 点进去时据此判断该填共享名还是该进目录。
                                path = "\\\\$name",
                                isDirectory = true,
                            )
                        },
                        picking = true,
                    )
                } else {
                    // 会话级复用：同一 (主机|端口|共享|用户) 只认证一次，
                    // 逐层浏览时省掉每次 177ms 的连接开销
                    val key = target.serviceKey
                    val existing = smbSession
                    val session = if (existing != null && smbSessionKey == key) {
                        existing
                    } else {
                        runCatching { existing?.close() }
                        SmbBrowser.BrowseSession(target).also {
                            smbSession = it
                            smbSessionKey = key
                        }
                    }
                    val entries = session.list(at)
                    Loaded(
                        items = entries.filter { it.isDirectory }.sortedBy { it.name.lowercase() },
                        picking = false,
                        fileCount = entries.count { !it.isDirectory },
                    )
                }
            }
            withContext(Dispatchers.Main) {
                _browse.value = outcome.fold(
                    onSuccess = { loaded ->
                        if (loaded.picking && loaded.items.isEmpty()) {
                            RemoteBrowser(
                                at, emptyList(), busy = false,
                                error = "没能列出共享名，请在表单里手填（如 music）",
                                pickingShare = true,
                            )
                        } else {
                            RemoteBrowser(
                                at, loaded.items, busy = false, error = null,
                                pickingShare = loaded.picking,
                                fileCount = loaded.fileCount,
                            )
                        }
                    },
                    onFailure = {
                        RemoteBrowser(
                            at, emptyList(), busy = false,
                            error = it.message ?: "无法访问 SMB 服务器",
                            pickingShare = target.share.isBlank(),
                        )
                    },
                )
            }
        }
    }

    /**
     * 在「选择共享」列表里点了一个共享名：写回表单字段并进入该共享根目录。
     *
     * 共享名必须落到表单里（而不是只存在浏览状态里）—— 用户确认后点保存时，
     * `buildDraft()` 读的是表单字段，否则会存下一条没有共享名的连接。
     */
    fun pickSmbShare(profile: ConnectionProfile, shareName: String) {
        browseSmb(profile.copy(shareName = shareName), SmbPath.ROOT)
    }


    private val _message = MutableStateFlow<RemoteMessage?>(null)
    val message: StateFlow<RemoteMessage?> = _message

    /** 清掉上一条提示：向导里做表单级测试前先清一次，避免显示上一次的结果 */
    fun clearMessage() {
        _message.value = null
    }

    private val _progress = MutableStateFlow<SyncProgress?>(null)
    /**
     * 导入进度，null = 没在导。总数未知时是 `SyncProgress(0, 0)`，
     * 页面据此显示"正在列出远端目录…"——MAUI 那条 `total == 0` 走不定进度的规则。
     */
    val progress: StateFlow<SyncProgress?> = _progress

    fun save(profile: ConnectionProfile) {
        if (profile.host.isBlank()) {
            _message.value = RemoteMessage.NeedHost
            return
        }
        viewModelScope.launch {
            val id = connectionDao.upsert(
                com.catclaw.music.kt.data.db.entity.ConnectionProfileEntity(
                    id = profile.id,
                    name = profile.name,
                    protocol = profile.protocol.ordinal,
                    host = profile.host,
                    port = profile.port,
                    userName = profile.userName,
                    password = profile.password,
                    basePath = profile.basePath,
                    isEnabled = profile.isEnabled,
                    apiVersion = profile.apiVersion,
                    clientName = profile.clientName,
                    useHttps = profile.useHttps,
                    domainName = profile.domainName,
                    shareName = profile.shareName,
                    serverType = profile.serverType,
                ),
            )
            // 启用状态下保存 = 立刻导入。没有独立的「导入曲库」按钮了，
            // 用户配好一条连接就该看到歌进来，而不是再去找另一颗按钮。
            if (profile.isEnabled) {
                import(profile.copy(id = if (profile.id != 0) profile.id else id.toInt()))
            }
        }
    }

    fun delete(id: Int) {
        viewModelScope.launch { connectionDao.delete(id) }
    }

    /**
     * 启用 / 停用一条连接。
     *
     * 只改 `IsEnabled` 这一列，**不动库里的歌** —— 停用后这些歌不再出现在音乐库里
     * （过滤规则在 `ConnectionFilter`，按协议判断），但收藏、歌单、播放统计全都保留，
     * 重新启用立刻恢复。删除连接才是真的把这些歌一起丢掉。
     *
     * 语义对齐 MAUI `MusicDatabase.FilterByEnabledProtocols`：那个方法一直存在，
     * 只是 MAUI 的界面从没做过开关、保存时永远写 `IsEnabled = true`，所以从未生效过。
     */
    fun setEnabled(profile: ConnectionProfile, enabled: Boolean) {
        viewModelScope.launch {
            runCatching { connectionDao.setEnabled(profile.id, enabled) }
                .onFailure {
                    _message.value = RemoteMessage.Failed(it.message ?: it.javaClass.simpleName)
                    return@launch
                }
            // 打开开关即导入：这是"让这台服务器的歌进音乐库"的唯一动作，
            // 再单独摆一颗「导入曲库」按钮就是让用户做两件本该是一件事的事。
            // 关掉开关不删歌（收藏/歌单/统计保留），只是不再显示。
            if (enabled) import(profile.copy(isEnabled = true))
        }
    }

    /** 清掉网络歌曲的离线缓存（.part 与已完成件一起删，条目清单同步清空） */
    fun clearCache() {
        viewModelScope.launch { runCatching { downloader.clearCache() } }
    }

    fun test(profile: ConnectionProfile) {
        viewModelScope.launch {
            _busy.value = true
            _message.value = withContext(Dispatchers.IO) {
                runCatching {
                    when (profile.protocol) {
                        ProtocolType.Navidrome -> SubsonicClient(profile).ping().let {
                            RemoteMessage.TestResult(it.ok, if (it.ok) it.version.orEmpty() else it.message.orEmpty())
                        }
                        // Emby 与 Jellyfin 共用 MediaBrowser API，只按 profile.protocol 决定路径前缀
                        ProtocolType.Emby, ProtocolType.Jellyfin -> EmbyClient(profile).ping().let {
                            RemoteMessage.TestResult(it.ok, if (it.ok) it.version.orEmpty() else it.message.orEmpty())
                        }
                        ProtocolType.Plex -> PlexClient(profile).ping().let {
                            RemoteMessage.TestResult(it.ok, if (it.ok) it.version.orEmpty() else it.message.orEmpty())
                        }
                        ProtocolType.WebDAV -> WebDavClient(profile).test().let {
                            RemoteMessage.TestResult(
                                it.ok,
                                if (it.ok) "${it.serverType.name} ${it.davPrefix}" else it.message.orEmpty(),
                            )
                        }
                        ProtocolType.SMB -> smbProbeText(profile)
                        ProtocolType.Ftp -> probeText(FtpProbe.test(profile))
                        ProtocolType.Sftp -> probeText(SftpProbe.test(profile))
                        ProtocolType.Nfs -> probeText(NfsProbe.test(profile))
                        ProtocolType.Dlna -> DlnaClient(profile).ping().let {
                            RemoteMessage.TestResult(it.ok, if (it.ok) it.version.orEmpty() else it.message.orEmpty())
                        }
                    }
                }.getOrElse { RemoteMessage.TestResult(false, it.message ?: it.javaClass.simpleName) }
            }
            _busy.value = false
        }
    }

    /** `SmbProbe.test` 的形状是 "ok …" / "fail …"（:data 那层的约定），这里只翻一次成成/败 */
    private fun smbProbeText(profile: ConnectionProfile): RemoteMessage.TestResult =
        probeText(SmbProbe.test(profile))

    private fun probeText(text: String): RemoteMessage.TestResult = RemoteMessage.TestResult(
        ok = text.startsWith("ok"),
        detail = text.removePrefix("ok ").removePrefix("fail "),
    )

    fun import(profile: ConnectionProfile) {
        if (_busy.value) return
        viewModelScope.launch {
            _busy.value = true
            try {
                _message.value = runCatching {
                    withContext(Dispatchers.IO) {
                        val report: (SyncProgress) -> Unit = { _progress.value = it }
                        // scanned 一律报"这首歌源里有多少**首**"：Navidrome 的 albums、
                        // WebDAV/SMB 的 listed(文件数) 都不是首数，混进去就是页面上一个对不上的数
                        when (profile.protocol) {
                            ProtocolType.Navidrome -> importer.importAll(profile, onProgress = report).let {
                                RemoteMessage.SyncResult(it.tracks, it.inserted, it.updated, it.elapsedMs)
                            }
                            ProtocolType.Emby, ProtocolType.Jellyfin -> embyImporter.importAll(profile, onProgress = report).let {
                                RemoteMessage.SyncResult(it.tracks, it.inserted, it.updated, it.elapsedMs)
                            }
                            ProtocolType.Plex -> plexImporter.importAll(profile, onProgress = report).let {
                                RemoteMessage.SyncResult(it.tracks, it.inserted, it.updated, it.elapsedMs)
                            }
                            ProtocolType.WebDAV -> webDavImporter.importAll(profile, onProgress = report).let {
                                RemoteMessage.SyncResult(it.audio, it.inserted, it.updated, it.elapsedMs)
                            }
                            ProtocolType.SMB -> smbImporter.importAll(profile, onProgress = report).let {
                                RemoteMessage.SyncResult(it.audio, it.inserted, it.updated, it.elapsedMs)
                            }
                            ProtocolType.Ftp, ProtocolType.Sftp, ProtocolType.Nfs ->
                                streamDirImporter.importAll(profile, onProgress = report).let {
                                    RemoteMessage.SyncResult(it.audio, it.inserted, it.updated, it.elapsedMs)
                                }
                            ProtocolType.Dlna -> dlnaImporter.importAll(profile, onProgress = report).let {
                                RemoteMessage.SyncResult(it.tracks, it.inserted, it.updated, it.elapsedMs)
                            }
                        }
                    }
                }.getOrElse { RemoteMessage.Failed(it.message ?: it.javaClass.simpleName) }
            } finally {
                // 失败也要把进度条收掉：留在页面上就是一条永远走不完的进度
                _progress.value = null
                _busy.value = false
            }
        }
    }

    /**
     * 补全这条源里骨架行的元数据（时长、歌手、专辑、码率、年份、曲目号、类型）。
     *
     * 只对 WebDAV/SMB 提供：Subsonic 的曲清单本来就带着这些列，给它做这个按钮就是放假控件。
     */
    fun backfillMetadata(profile: ConnectionProfile) {
        if (_busy.value) return
        viewModelScope.launch {
            _busy.value = true
            try {
                _message.value = runCatching {
                    backfiller.run(profile, onProgress = { done, total ->
                        _progress.value = SyncProgress(done, total)
                    })
                        .also { if (it.updated > 0) metadataRefreshBus.notifyChanged(0) }
                        .let { RemoteMessage.BackfillResult(it.total, it.updated, it.skipped, it.failed, it.elapsedMs) }
                }.getOrElse { RemoteMessage.Failed(it.message ?: it.javaClass.simpleName) }
            } finally {
                _progress.value = null
                _busy.value = false
            }
        }
    }

    /**
     * 一次把所有 WebDAV/SMB 连接补完，对位 C# `BackfillAllMetadataAsync`。
     *
     * 逐条按钮解决不了"换过一次 NAS、旧库里几千首全是 0:00"这种场景 ——
     * 那要连着点十几条连接，而用户不知道哪几条有欠账。
     * 进度沿用「每条连接各自从 0 走到满」的形状（C# 也是复用同一个状态栏），
     * 结果把四条连接的数字合并成一句。
     *
     * @param thenCovers 元数据补完后接着补封面。封面是独立一轮（判据不同），
     *   自动触发时希望一次做完，手动按钮也走同一条链。
     */
    fun backfillAll(thenCovers: Boolean = false) {
        if (_busy.value) return
        val targets = profiles.value.filter { !it.protocol.isMediaServer }
        if (targets.isEmpty()) return
        viewModelScope.launch {
            _busy.value = true
            var total = 0
            var updated = 0
            var skipped = 0
            var failed = 0
            var elapsed = 0L
            try {
                targets.forEach { profile ->
                    val one = backfiller.run(profile, onProgress = { done, count ->
                        _progress.value = SyncProgress(done, count)
                    })
                    total += one.total
                    updated += one.updated
                    skipped += one.skipped
                    failed += one.failed
                    elapsed += one.elapsedMs
                }
                if (updated > 0) metadataRefreshBus.notifyChanged(0)
                if (thenCovers) {
                    val cover = runCovers(targets)
                    total += cover.total
                    updated += cover.updated
                    skipped += cover.skipped
                    failed += cover.failed
                    elapsed += cover.elapsedMs
                    if (cover.updated > 0) metadataRefreshBus.notifyChanged(0)
                }
                _message.value = RemoteMessage.BackfillResult(total, updated, skipped, failed, elapsed)
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                // 中途断线：前面几条已经落库了，把已经攒到的数照实报出来
                _message.value = RemoteMessage.Failed(e.message ?: e.javaClass.simpleName)
            } finally {
                _progress.value = null
                _busy.value = false
            }
        }
    }

    /**
     * 只补封面（手动入口）。与 [backfillAll] 分开，因为封面这轮可能几百首、
     * 而元数据那轮通常一次就完；两者进度条含义不一样。
     */
    fun backfillCovers() {
        if (_busy.value) return
        val targets = profiles.value.filter { !it.protocol.isMediaServer }
        if (targets.isEmpty()) return
        viewModelScope.launch {
            _busy.value = true
            try {
                val one = runCovers(targets)
                if (one.updated > 0) metadataRefreshBus.notifyChanged(0)
                _message.value = RemoteMessage.BackfillResult(one.total, one.updated, one.skipped, one.failed, one.elapsedMs)
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                _message.value = RemoteMessage.Failed(e.message ?: e.javaClass.simpleName)
            } finally {
                _progress.value = null
                _busy.value = false
            }
        }
    }

    /** 按连接逐条补封面；进度沿用同一个状态栏（每条连接从 0 走到满） */
    private suspend fun runCovers(targets: List<ConnectionProfile>): RemoteCoverBackfiller.Result {
        var total = 0
        var updated = 0
        var skipped = 0
        var failed = 0
        var elapsed = 0L
        for (profile in targets) {
            val source = when (profile.protocol) {
                ProtocolType.SMB -> SongSource.SMB.ordinal
                // 媒体服务器（Subsonic/Navidrome、Emby、Jellyfin、Plex）的曲目自带封面 URL，没有可抽的内嵌图
                ProtocolType.Navidrome, ProtocolType.Emby, ProtocolType.Jellyfin, ProtocolType.Plex, ProtocolType.Dlna -> continue
                ProtocolType.WebDAV, ProtocolType.Ftp, ProtocolType.Sftp, ProtocolType.Nfs -> SongSource.WebDAV.ordinal
            }
            val one = coverBackfiller.run(source) { done, count -> _progress.value = SyncProgress(done, count) }
            total += one.total
            updated += one.updated
            skipped += one.skipped
            failed += one.failed
            elapsed += one.elapsedMs
        }
        return RemoteCoverBackfiller.Result(total, updated, skipped, failed, elapsed)
    }

    fun playAt(index: Int) {
        val songs = remoteSongs.value.map { it.toSong() }
        if (songs.isEmpty()) return
        session.ensure()
        controller.playSongs(songs, startIndex = index)
    }
}
