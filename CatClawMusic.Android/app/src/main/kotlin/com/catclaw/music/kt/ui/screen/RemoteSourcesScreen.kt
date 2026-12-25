package com.catclaw.music.kt.ui.screen

import androidx.activity.compose.BackHandler
import androidx.annotation.DrawableRes
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextField
import androidx.compose.material3.TextFieldDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.scale
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.music.kt.R
import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.model.ProtocolType
import com.catclaw.music.kt.core.model.isMediaServer
import com.catclaw.music.kt.core.smb.SmbPath
import com.catclaw.music.kt.data.remote.SyncProgress
import com.catclaw.music.kt.ui.components.FileBrowserEntry
import com.catclaw.music.kt.ui.components.FileBrowserSheet
import com.catclaw.music.kt.ui.components.SecondaryLayer
import com.catclaw.music.kt.ui.components.SecondaryPageStack
import com.catclaw.music.kt.ui.components.rememberLastNonNull
import com.catclaw.music.kt.ui.permission.LocalNetworkPermissionBanner
import com.catclaw.music.kt.ui.permission.rememberLocalNetworkPermission
import com.catclaw.music.kt.ui.remote.RemoteMessage
import com.catclaw.music.kt.ui.remote.RemoteViewModel
import com.catclaw.music.kt.ui.theme.BackTile
import com.catclaw.music.kt.ui.theme.GlassSwitch
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.PillLabel
import com.catclaw.music.kt.ui.theme.badgeTintOn
import com.catclaw.music.kt.ui.theme.glassCard
import com.catclaw.music.kt.ui.theme.highlightOnGlassCard
import com.catclaw.music.kt.ui.theme.inkOn
import kotlinx.coroutines.delay

/** 向导步骤 key：选服务 → 连接信息 → 选目录（WebDAV/SMB）→ 确认保存 */
private const val STEP_TYPE = "type"
private const val STEP_CONNECT = "connect"
private const val STEP_DIRECTORY = "directory"
private const val STEP_REVIEW = "review"

/** 导入进度页要展示的一条连接快照（保存后立刻用，不等数据库回流） */
private data class DoneInfo(val name: String, val protocol: ProtocolType, val address: String)

/** 协议主色：一眼分清这台是哪一种协议（与旧版徽章色一致） */
private fun protocolTint(p: ProtocolType): Color = when (p) {
    ProtocolType.Navidrome -> Color(0xFFB79BFF)
    ProtocolType.Emby -> Color(0xFF8FD16A)
    ProtocolType.Jellyfin -> Color(0xFF6FC8FF)
    ProtocolType.Plex -> Color(0xFFFFD166)
    ProtocolType.WebDAV -> Color(0xFF7FE3D4)
    ProtocolType.SMB -> Color(0xFFFFB37F)
    ProtocolType.Dlna -> Color(0xFFFF8FA3)
    ProtocolType.Nfs -> Color(0xFF9BE15D)
    ProtocolType.Ftp -> Color(0xFF6FB1FF)
    ProtocolType.Sftp -> Color(0xFFC7A6FF)
}

@DrawableRes
private fun protocolIcon(p: ProtocolType): Int = when (p) {
    ProtocolType.Navidrome -> R.drawable.ic_album
    ProtocolType.Emby -> R.drawable.ic_proto_emby
    ProtocolType.Jellyfin -> R.drawable.ic_proto_jellyfin
    ProtocolType.Plex -> R.drawable.ic_proto_plex
    ProtocolType.WebDAV -> R.drawable.ic_cloud
    ProtocolType.SMB -> R.drawable.ic_nav_server
    ProtocolType.Dlna -> R.drawable.ic_proto_dlna
    ProtocolType.Nfs -> R.drawable.ic_proto_nfs
    ProtocolType.Ftp -> R.drawable.ic_proto_ftp
    ProtocolType.Sftp -> R.drawable.ic_proto_sftp
}

private fun protocolBadge(p: ProtocolType): String = when (p) {
    ProtocolType.Navidrome -> "NDR"
    ProtocolType.Emby -> "EMB"
    ProtocolType.Jellyfin -> "JEL"
    ProtocolType.Plex -> "PLX"
    ProtocolType.WebDAV -> "DAV"
    ProtocolType.SMB -> "SMB"
    ProtocolType.Dlna -> "DLN"
    ProtocolType.Nfs -> "NFS"
    ProtocolType.Ftp -> "FTP"
    ProtocolType.Sftp -> "SFT"
}

private fun protocolLabel(p: ProtocolType): String = when (p) {
    ProtocolType.Navidrome -> "Navidrome"
    ProtocolType.Emby -> "Emby"
    ProtocolType.Jellyfin -> "Jellyfin"
    ProtocolType.Plex -> "Plex"
    ProtocolType.WebDAV -> "WebDAV"
    ProtocolType.SMB -> "SMB"
    ProtocolType.Dlna -> "DLNA"
    ProtocolType.Nfs -> "NFS"
    ProtocolType.Ftp -> "FTP / FTPS"
    ProtocolType.Sftp -> "SFTP"
}

/** 协议的一句话定位（选服务卡片与确认页副标题共用） */
private fun protocolTaglineRes(p: ProtocolType): Int = when (p) {
    ProtocolType.Navidrome -> R.string.remote_proto_ndr_tagline
    ProtocolType.Emby -> R.string.remote_proto_emby_tagline
    ProtocolType.Jellyfin -> R.string.remote_proto_jellyfin_tagline
    ProtocolType.Plex -> R.string.remote_proto_plex_tagline
    ProtocolType.WebDAV -> R.string.remote_proto_dav_tagline
    ProtocolType.SMB -> R.string.remote_proto_smb_tagline
    ProtocolType.Dlna -> R.string.remote_proto_dlna_tagline
    ProtocolType.Nfs -> R.string.remote_proto_nfs_tagline
    ProtocolType.Ftp -> R.string.remote_proto_ftp_tagline
    ProtocolType.Sftp -> R.string.remote_proto_sftp_tagline
}

/** 表单默认端口：Navidrome 4535、Emby/Jellyfin 8096（HTTPS 8920）、Plex 32400、WebDAV 80/443、SMB 445、DLNA 1900、NFS 2049、FTP 21、SFTP 22 */
private fun defaultPortFor(p: ProtocolType, https: Boolean): String = when (p) {
    ProtocolType.Navidrome -> "4535"
    ProtocolType.Emby, ProtocolType.Jellyfin -> if (https) "8920" else "8096"
    ProtocolType.Plex -> "32400"
    ProtocolType.WebDAV -> if (https) "443" else "80"
    ProtocolType.SMB -> "445"
    ProtocolType.Dlna -> "1900"
    ProtocolType.Nfs -> "2049"
    ProtocolType.Ftp -> "21"
    ProtocolType.Sftp -> "22"
}

/** 需要走 http/https 开关的协议（SMB 没有；DLNA/NFS/SFTP 也没有） */
private fun supportsHttpsToggle(p: ProtocolType): Boolean = when (p) {
    ProtocolType.SMB, ProtocolType.Dlna, ProtocolType.Nfs, ProtocolType.Sftp -> false
    else -> true
}

/** 连接卡片上的地址行：SMB 用 smb://host/share；新协议用各自的 scheme */
private fun displayAddress(p: ConnectionProfile): String {
    return when (p.protocol) {
        ProtocolType.SMB -> {
            val path = SmbPath.normalize(p.basePath.ifBlank { p.shareName.orEmpty() })
            val share = path.trim('\\').substringBefore('\\')
            "smb://${p.host}${if (share.isNotEmpty()) "/$share" else ""}"
        }
        ProtocolType.Dlna -> "dlna://${p.host}"
        ProtocolType.Nfs -> "nfs://${p.host}${if (p.port > 0 && p.port != 2049) ":${p.port}" else ""}"
        ProtocolType.Ftp -> "${if (p.useHttps) "ftps" else "ftp"}://${p.host}:${p.port}"
        ProtocolType.Sftp -> "sftp://${p.host}:${p.port}"
        else -> p.origin
    }
}

/** 连接卡片上的目录标签 */
private fun dirDisplay(p: ConnectionProfile): String {
    if (p.protocol == ProtocolType.SMB) {
        val path = SmbPath.normalize(p.basePath.ifBlank { p.shareName.orEmpty() })
        return if (path == SmbPath.ROOT) "/" else path.replace('\\', '/')
    }
    return p.basePath.ifBlank { "/" }
}

/** 把 ViewModel 的提示类型翻成当前语言的一句话 */
@Composable
private fun remoteMessageText(it: RemoteMessage): String = when (it) {
    RemoteMessage.NeedHost -> stringResource(R.string.remote_need_host)
    is RemoteMessage.TestResult -> stringResource(
        if (it.ok) R.string.remote_test_ok else R.string.remote_test_fail,
        it.detail,
    )
    is RemoteMessage.SyncResult -> stringResource(
        R.string.remote_sync_result,
        it.scanned,
        it.inserted,
        it.updated,
        it.elapsedMs,
    )
    is RemoteMessage.Failed -> stringResource(R.string.remote_failed, it.detail)
    is RemoteMessage.BackfillResult -> stringResource(
        R.string.remote_backfill_result,
        it.total,
        it.updated,
        it.skipped,
        it.failed,
        it.elapsedMs,
    )
}

/**
 * 远程音乐服务页 —— 按 demo 改版：
 * - 服务总览：Hero 统计卡 + 连接卡片（协议色徽章 / 状态 / 标签 / 操作）+ 整理音乐库 + 离线缓存
 * - 引导式新建连接：选服务 → 连接信息 → 选目录 → 确认保存（编辑从「连接信息」开始）
 * - 导入进度页：读取曲库 → 导入歌曲 → 完成
 * - 空状态：还没有连接时的引导入口
 */
@Composable
fun RemoteSourcesScreen(onBack: () -> Unit, viewModel: RemoteViewModel = hiltViewModel()) {
    val palette = LocalCatClawPalette.current
    val profiles by viewModel.profiles.collectAsStateWithLifecycle()
    val songs by viewModel.remoteSongs.collectAsStateWithLifecycle()
    val busy by viewModel.busy.collectAsStateWithLifecycle()
    val message by viewModel.message.collectAsStateWithLifecycle()
    val cachedIds by viewModel.cachedSongIds.collectAsStateWithLifecycle()
    val progress by viewModel.progress.collectAsStateWithLifecycle()
    val browse by viewModel.browse.collectAsStateWithLifecycle()
    // Android 17 起访问局域网（WebDAV / Navidrome / Subsonic / SMB）要单独授权：「本地网络」
    val localNetwork = rememberLocalNetworkPermission()

    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)

    // ── 向导表单状态 ──
    var editorOpen by remember { mutableStateOf(false) }
    var wizardStep by rememberSaveable { mutableStateOf(STEP_TYPE) }
    // 正在改哪一条（null = 新增）。只活在内存里：ConnectionProfile 不是 Saveable
    var editing by remember { mutableStateOf<ConnectionProfile?>(null) }
    var name by rememberSaveable { mutableStateOf("") }
    var host by rememberSaveable { mutableStateOf("") }
    var port by rememberSaveable { mutableStateOf("4535") }
    var user by rememberSaveable { mutableStateOf("") }
    var pass by rememberSaveable { mutableStateOf("") }
    var protocol by rememberSaveable { mutableStateOf("") }
    var share by rememberSaveable { mutableStateOf("") }
    var domain by rememberSaveable { mutableStateOf("") }
    var basePath by rememberSaveable { mutableStateOf("") }
    var useHttps by rememberSaveable { mutableStateOf(false) }
    var apiVersion by rememberSaveable { mutableStateOf("") }
    var enabled by rememberSaveable { mutableStateOf(true) }
    var advancedOpen by rememberSaveable { mutableStateOf(false) }
    var showPass by remember { mutableStateOf(false) }
    var hostError by remember { mutableStateOf<String?>(null) }
    var portError by remember { mutableStateOf<String?>(null) }

    // ── 对话框 / 导入进度页 / toast ──
    var deleteTarget by remember { mutableStateOf<ConnectionProfile?>(null) }
    var confirmClearCache by remember { mutableStateOf(false) }
    var backfillTarget by remember { mutableStateOf<ConnectionProfile?>(null) }
    var confirmBackfillAll by remember { mutableStateOf(false) }
    var confirmCovers by remember { mutableStateOf(false) }
    var doneInfo by remember { mutableStateOf<DoneInfo?>(null) }
    var toast by remember { mutableStateOf<Pair<String, Int>?>(null) }
    var toastSeq by remember { mutableIntStateOf(0) }

    fun showToast(text: String) {
        toastSeq++
        toast = text to toastSeq
    }
    LaunchedEffect(toast) {
        val current = toast ?: return@LaunchedEffect
        delay(2800)
        if (toast == current) toast = null
    }

    // 文案在组合期取好，回调里直接用（回调不是 Composable，不能调 stringResource）
    val hostRequiredMsg = stringResource(R.string.remote_host_required)
    val hostSpacesMsg = stringResource(R.string.remote_host_spaces)
    val portInvalidMsg = stringResource(R.string.remote_port_invalid)
    val navidromeDefaultName = stringResource(R.string.remote_default_name_navidrome)
    val embyDefaultName = stringResource(R.string.remote_default_name_emby)
    val jellyfinDefaultName = stringResource(R.string.remote_default_name_jellyfin)
    val plexDefaultName = stringResource(R.string.remote_default_name_plex)
    val webdavDefaultName = stringResource(R.string.remote_default_name_webdav)
    val smbDefaultName = stringResource(R.string.remote_default_name_smb)
    val dlnaDefaultName = stringResource(R.string.remote_default_name_dlna)
    val nfsDefaultName = stringResource(R.string.remote_default_name_nfs)
    val ftpDefaultName = stringResource(R.string.remote_default_name_ftp)
    val sftpDefaultName = stringResource(R.string.remote_default_name_sftp)
    val savedDisabledFmt = stringResource(R.string.remote_toast_saved_disabled)
    val savedConnFmt = stringResource(R.string.remote_toast_saved_conn)
    val deletedFmt = stringResource(R.string.remote_toast_deleted)
    val enabledFmt = stringResource(R.string.remote_toast_enabled)
    val disabledFmt = stringResource(R.string.remote_toast_disabled)
    val cacheClearedMsg = stringResource(R.string.remote_toast_cache_cleared)

    fun defaultNameFor(p: ProtocolType): String = when (p) {
        ProtocolType.Navidrome -> navidromeDefaultName
        ProtocolType.Emby -> embyDefaultName
        ProtocolType.Jellyfin -> jellyfinDefaultName
        ProtocolType.Plex -> plexDefaultName
        ProtocolType.WebDAV -> webdavDefaultName
        ProtocolType.SMB -> smbDefaultName
        ProtocolType.Dlna -> dlnaDefaultName
        ProtocolType.Nfs -> nfsDefaultName
        ProtocolType.Ftp -> ftpDefaultName
        ProtocolType.Sftp -> sftpDefaultName
    }

    fun currentProtocolOrNull(): ProtocolType? =
        ProtocolType.entries.firstOrNull { it.name == protocol }

    fun currentProtocol(): ProtocolType = currentProtocolOrNull() ?: ProtocolType.Navidrome

    /** 表单当前这份 → 连接配置。「保存」「浏览目录」「测试」共用同一个构造口 */
    fun buildDraft(): ConnectionProfile {
        val chosen = currentProtocol()
        val base = editing ?: ConnectionProfile(name = "")
        return base.copy(
            name = name.trim().ifBlank { host.trim() },
            host = host.trim(),
            port = port.trim().toIntOrNull() ?: defaultPortFor(chosen, useHttps).toInt(),
            userName = user.trim(),
            password = pass,
            protocol = chosen,
            shareName = share.trim().ifEmpty { null },
            domainName = domain.trim().ifEmpty { null },
            basePath = basePath.trim(),
            // 没有 http/https 这一说的协议：给它写 useHttps 只是存一格永远没人读的值
            useHttps = useHttps && supportsHttpsToggle(chosen),
            apiVersion = apiVersion.trim().ifEmpty { "1.16.1" },
            isEnabled = enabled,
        )
    }

    fun resetWizardFields() {
        editing = null
        name = ""
        host = ""
        port = "4535"
        user = ""
        pass = ""
        protocol = ""
        share = ""
        domain = ""
        basePath = ""
        useHttps = false
        apiVersion = ""
        enabled = true
        advancedOpen = false
        showPass = false
        hostError = null
        portError = null
    }

    fun openNewWizard() {
        resetWizardFields()
        wizardStep = STEP_TYPE
        viewModel.clearMessage()
        editorOpen = true
    }

    fun openEditWizard(profile: ConnectionProfile) {
        editing = profile
        name = profile.name
        host = profile.host
        port = profile.port.takeIf { it > 0 }?.toString()
            ?: defaultPortFor(profile.protocol, profile.useHttps)
        user = profile.userName
        pass = profile.password
        protocol = profile.protocol.name
        share = profile.shareName.orEmpty()
        domain = profile.domainName.orEmpty()
        basePath = profile.basePath
        useHttps = profile.useHttps
        apiVersion = profile.apiVersion
        enabled = profile.isEnabled
        advancedOpen = false
        showPass = false
        hostError = null
        portError = null
        wizardStep = STEP_CONNECT
        viewModel.clearMessage()
        editorOpen = true
    }

    fun closeWizard() {
        editorOpen = false
        editing = null
        viewModel.clearMessage()
    }

    // 当前协议 → 向导步骤列表（编辑跳过「选服务」；WebDAV/SMB 才有「选目录」）
    val layerEditing = rememberLastNonNull(editing)
    val isEdit = layerEditing != null
    val proto = currentProtocol()
    val steps = buildList {
        if (!isEdit) add(STEP_TYPE)
        add(STEP_CONNECT)
        if (proto == ProtocolType.WebDAV || proto == ProtocolType.SMB) add(STEP_DIRECTORY)
        add(STEP_REVIEW)
    }
    val stepIdx = steps.indexOf(wizardStep).coerceAtLeast(0)

    fun wizBack() {
        val idx = steps.indexOf(wizardStep)
        if (idx <= 0) {
            closeWizard()
            return
        }
        wizardStep = steps[idx - 1]
        hostError = null
        portError = null
        viewModel.clearMessage()
    }

    fun validateConnect(): Boolean {
        val h = host.trim()
        val hErr = when {
            h.isEmpty() -> hostRequiredMsg
            h.any { it.isWhitespace() } -> hostSpacesMsg
            else -> null
        }
        val portNum = port.trim().toIntOrNull()
        val pErr = if (portNum == null || portNum !in 1..65535) portInvalidMsg else null
        hostError = hErr
        portError = pErr
        return hErr == null && pErr == null
    }

    fun saveFromWizard() {
        val draft = buildDraft()
        val isNew = editing == null
        val draftName = draft.name
        val draftAddress = displayAddress(draft)
        // 有任务在跑时 VM 的 import 会直接跳过：这时不进进度页，只保存并提示
        val canImportNow = !busy
        // 先清掉旧提示，再保存：导入进度页只认这次保存/导入产生的新消息
        viewModel.clearMessage()
        viewModel.save(draft)
        editorOpen = false
        editing = null
        if (isNew && draft.isEnabled && canImportNow) {
            doneInfo = DoneInfo(draftName, draft.protocol, draftAddress)
        } else if (isNew && draft.isEnabled) {
            showToast(savedConnFmt.format(draftName))
        } else if (isNew) {
            showToast(savedDisabledFmt.format(draftName))
        } else {
            showToast(savedConnFmt.format(draftName))
        }
    }

    fun wizNext() {
        when (wizardStep) {
            STEP_TYPE -> {
                if (currentProtocolOrNull() == null) return
                wizardStep = STEP_CONNECT
                viewModel.clearMessage()
            }
            STEP_CONNECT -> {
                if (!validateConnect()) return
                val p = currentProtocol()
                wizardStep = if (p == ProtocolType.WebDAV || p == ProtocolType.SMB) STEP_DIRECTORY else STEP_REVIEW
                if (wizardStep == STEP_REVIEW && name.isBlank()) name = defaultNameFor(p)
                viewModel.clearMessage()
            }
            STEP_DIRECTORY -> {
                wizardStep = STEP_REVIEW
                if (name.isBlank()) name = defaultNameFor(currentProtocol())
                viewModel.clearMessage()
            }
            else -> saveFromWizard()
        }
    }

    // 整页推入层共用的底：挡一层命中测试，避免子页空白处点击落到下层按钮上
    val layerBackdrop: @Composable () -> Unit = {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .pointerInput(Unit) {
                    awaitPointerEventScope {
                        // 只参与命中测试、不消费事件
                        while (true) awaitPointerEvent()
                    }
                },
        )
    }

    val permissionBanner: @Composable () -> Unit = {
        if (localNetwork.needsPermission) {
            LocalNetworkPermissionBanner(state = localNetwork)
            Spacer(Modifier.height(10.dp))
        }
    }

    // 远端目录走全局文件管理器弹层；这里只提供数据
    browse?.let { panel ->
        val isSmb = protocol == ProtocolType.SMB.name
        fun go(path: String) {
            if (isSmb) viewModel.browseSmb(buildDraft(), path) else viewModel.browseWebDav(buildDraft(), path)
        }
        val here = if (isSmb) SmbPath.normalize(panel.path) else panel.path.trimEnd('/')
        FileBrowserSheet(
            title = stringResource(
                if (panel.pickingShare) R.string.remote_pick_share else R.string.remote_browse_title,
            ),
            path = panel.path,
            entries = panel.dirs.map { FileBrowserEntry(name = it.name, path = it.path, isDirectory = it.isDirectory) },
            loading = panel.busy,
            error = panel.error,
            canGoUp = !panel.pickingShare && (isSmb || !(here.isEmpty() || here == "/")),
            pickEnabled = !panel.pickingShare,
            onUp = {
                if (isSmb) {
                    if (SmbPath.isRoot(panel.path)) {
                        share = ""
                        viewModel.browseSmb(buildDraft().copy(shareName = null), SmbPath.ROOT)
                    } else {
                        go(SmbPath.parent(panel.path))
                    }
                } else {
                    go(panel.path.trimEnd('/').substringBeforeLast('/', ""))
                }
            },
            onEnter = { entry ->
                if (isSmb && panel.pickingShare) {
                    val shareName = entry.path.trimStart('\\')
                    share = shareName
                    viewModel.pickSmbShare(buildDraft().copy(shareName = shareName), shareName)
                } else {
                    go(entry.path)
                }
            },
            onPick = {
                basePath = if (isSmb) SmbPath.normalize(panel.path) else panel.path.trimEnd('/').ifEmpty { "/" }
                viewModel.closeWebDavBrowser()
            },
            onDismiss = { viewModel.closeWebDavBrowser() },
        )
    }

    // ── 系统返回：先退向导 / 进度页，再退整页 ──
    BackHandler(enabled = editorOpen) { wizBack() }
    BackHandler(enabled = !editorOpen && doneInfo != null) { doneInfo = null }

    // ── 对话框 ──
    deleteTarget?.let { target ->
        val title = stringResource(R.string.remote_delete_title, target.name)
        val desc = stringResource(R.string.remote_delete_desc)
        val confirm = stringResource(R.string.remote_delete_confirm)
        val cancel = stringResource(R.string.Cancel)
        val deletedMsg = deletedFmt.format(target.name)
        AlertDialog(
            onDismissRequest = { deleteTarget = null },
            containerColor = Color(palette.backgroundStops.last().argb),
            title = { Text(title, color = primary) },
            text = { Text(desc, color = primary) },
            confirmButton = {
                PillLabel(text = confirm, onClick = {
                    deleteTarget = null
                    viewModel.delete(target.id)
                    showToast(deletedMsg)
                })
            },
            dismissButton = {
                PillLabel(text = cancel, onClick = { deleteTarget = null }, filled = false)
            },
        )
    }

    if (confirmClearCache) {
        val title = stringResource(R.string.remote_clear_cache_title)
        val desc = stringResource(R.string.remote_clear_cache_desc, cachedIds.size)
        val confirm = stringResource(R.string.remote_clear_cache_confirm)
        val cancel = stringResource(R.string.Cancel)
        AlertDialog(
            onDismissRequest = { confirmClearCache = false },
            containerColor = Color(palette.backgroundStops.last().argb),
            title = { Text(title, color = primary) },
            text = { Text(desc, color = primary) },
            confirmButton = {
                PillLabel(text = confirm, onClick = {
                    confirmClearCache = false
                    viewModel.clearCache()
                    showToast(cacheClearedMsg)
                })
            },
            dismissButton = {
                PillLabel(text = cancel, onClick = { confirmClearCache = false }, filled = false)
            },
        )
    }

    // 补全是一次「逐首下载远程文件头」的长任务，先问一句再动手
    backfillTarget?.let { target ->
        val title = stringResource(R.string.remote_backfill)
        val desc = stringResource(R.string.remote_backfill_one_desc, target.name)
        val confirm = stringResource(R.string.remote_backfill_start)
        val cancel = stringResource(R.string.Cancel)
        AlertDialog(
            onDismissRequest = { backfillTarget = null },
            containerColor = Color(palette.backgroundStops.last().argb),
            title = { Text(title, color = primary) },
            text = { Text(desc, color = primary) },
            confirmButton = {
                PillLabel(text = confirm, onClick = {
                    backfillTarget = null
                    viewModel.backfillMetadata(target)
                })
            },
            dismissButton = {
                PillLabel(text = cancel, onClick = { backfillTarget = null }, filled = false)
            },
        )
    }

    if (confirmBackfillAll) {
        val title = stringResource(R.string.remote_backfill)
        val desc = stringResource(R.string.remote_backfill_all_desc2)
        val confirm = stringResource(R.string.remote_backfill_start)
        val cancel = stringResource(R.string.Cancel)
        AlertDialog(
            onDismissRequest = { confirmBackfillAll = false },
            containerColor = Color(palette.backgroundStops.last().argb),
            title = { Text(title, color = primary) },
            text = { Text(desc, color = primary) },
            confirmButton = {
                PillLabel(text = confirm, onClick = {
                    confirmBackfillAll = false
                    viewModel.backfillAll()
                })
            },
            dismissButton = {
                PillLabel(text = cancel, onClick = { confirmBackfillAll = false }, filled = false)
            },
        )
    }

    if (confirmCovers) {
        val title = stringResource(R.string.remote_cover_fill)
        val desc = stringResource(R.string.remote_covers_desc)
        val confirm = stringResource(R.string.remote_backfill_start)
        val cancel = stringResource(R.string.Cancel)
        AlertDialog(
            onDismissRequest = { confirmCovers = false },
            containerColor = Color(palette.backgroundStops.last().argb),
            title = { Text(title, color = primary) },
            text = { Text(desc, color = primary) },
            confirmButton = {
                PillLabel(text = confirm, onClick = {
                    confirmCovers = false
                    viewModel.backfillCovers()
                })
            },
            dismissButton = {
                PillLabel(text = cancel, onClick = { confirmCovers = false }, filled = false)
            },
        )
    }

    val shownDone = rememberLastNonNull(doneInfo)

    Box(Modifier.fillMaxSize()) {
        SecondaryPageStack(
            // 全面屏：背景铺满整屏，内容让出状态栏
            contentInsetTop = true,
            layers = listOf(
                // ── 新建 / 编辑连接：引导式向导 ──
                SecondaryLayer("remote-wizard", visible = editorOpen) {
                    Box(Modifier.fillMaxSize()) {
                        layerBackdrop()
                        Column(Modifier.fillMaxSize()) {
                            // 顶栏：返回（上一步/关闭）+ 标题 + 副标题 + 取消
                            Row(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .padding(horizontal = 20.dp)
                                    .padding(top = 14.dp),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(12.dp),
                            ) {
                                BackTile(onBack = { wizBack() }, description = stringResource(R.string.GoBack))
                                Column(
                                    modifier = Modifier.weight(1f),
                                    verticalArrangement = Arrangement.spacedBy(2.dp),
                                ) {
                                    Text(
                                        text = stringResource(
                                            if (isEdit) R.string.remote_wiz_edit_title else R.string.remote_new_conn,
                                        ),
                                        fontSize = 22.sp,
                                        fontWeight = FontWeight.Bold,
                                        color = primary,
                                    )
                                    Text(
                                        text = if (protocol.isBlank()) {
                                            stringResource(R.string.remote_wiz_sub_empty)
                                        } else {
                                            protocolLabel(proto)
                                        },
                                        fontSize = 12.sp,
                                        color = secondary,
                                        maxLines = 1,
                                        overflow = TextOverflow.Ellipsis,
                                    )
                                }
                                Text(
                                    text = stringResource(R.string.Cancel),
                                    fontSize = 12.sp,
                                    fontWeight = FontWeight.Medium,
                                    color = secondary,
                                    modifier = Modifier
                                        .clip(RoundedCornerShape(9.dp))
                                        .clickable { closeWizard() }
                                        .padding(horizontal = 8.dp, vertical = 8.dp),
                                )
                            }
                            Spacer(Modifier.height(10.dp))
                            WizardStepper(steps = steps, currentIndex = stepIdx)
                            Spacer(Modifier.height(8.dp))

                            // 当前步骤内容
                            Column(
                                modifier = Modifier
                                    .weight(1f)
                                    .verticalScroll(rememberScrollState())
                                    .padding(horizontal = 20.dp),
                            ) {
                                permissionBanner()
                                when (wizardStep) {
                                    STEP_TYPE -> WizardTypeStep(
                                        selected = currentProtocolOrNull(),
                                        onPick = { p ->
                                            if (protocol != p.name) {
                                                val prev = currentProtocolOrNull()
                                                // 还没选过协议时，表单里的 4535 就是「上一个默认值」
                                                val prevDefault = if (prev != null) defaultPortFor(prev, useHttps) else "4535"
                                                val nextDefault = defaultPortFor(p, useHttps)
                                                if (port.isBlank() || port.trim() == prevDefault) port = nextDefault
                                                protocol = p.name
                                                if (!supportsHttpsToggle(p)) useHttps = false
                                                viewModel.clearMessage()
                                            }
                                        },
                                    )
                                    STEP_CONNECT -> WizardConnectStep(
                                        proto = proto,
                                        host = host,
                                        onHost = { host = it; hostError = null; viewModel.clearMessage() },
                                        port = port,
                                        onPort = { port = it.filter { ch -> ch.isDigit() }.take(5); portError = null; viewModel.clearMessage() },
                                        user = user,
                                        onUser = { user = it; viewModel.clearMessage() },
                                        pass = pass,
                                        onPass = { pass = it; viewModel.clearMessage() },
                                        showPass = showPass,
                                        onToggleShowPass = { showPass = !showPass },
                                        useHttps = useHttps,
                                        onHttps = { on ->
                                            val oldDefault = defaultPortFor(proto, useHttps)
                                            val newDefault = defaultPortFor(proto, on)
                                            if (port.trim() == oldDefault) port = newDefault
                                            useHttps = on
                                            viewModel.clearMessage()
                                        },
                                        basePath = basePath,
                                        onBasePath = { basePath = it; viewModel.clearMessage() },
                                        apiVersion = apiVersion,
                                        onApiVersion = { apiVersion = it; viewModel.clearMessage() },
                                        domain = domain,
                                        onDomain = { domain = it; viewModel.clearMessage() },
                                        advancedOpen = advancedOpen,
                                        onToggleAdvanced = { advancedOpen = !advancedOpen },
                                        hostError = hostError,
                                        portError = portError,
                                        busy = busy,
                                        testResult = message as? RemoteMessage.TestResult,
                                        onTest = { viewModel.test(buildDraft()) },
                                    )
                                    STEP_DIRECTORY -> WizardDirectoryStep(
                                        proto = proto,
                                        share = share,
                                        basePath = basePath,
                                        host = host,
                                        onBrowse = {
                                            if (proto == ProtocolType.SMB) {
                                                viewModel.browseSmb(buildDraft(), basePath)
                                            } else {
                                                viewModel.browseWebDav(buildDraft(), basePath.ifBlank { "/" })
                                            }
                                        },
                                    )
                                    else -> WizardReviewStep(
                                        proto = proto,
                                        isEdit = isEdit,
                                        name = name,
                                        onName = { name = it },
                                        serverAddress = displayAddress(buildDraft()),
                                        account = user.trim(),
                                        extraLabel = when {
                                            proto == ProtocolType.Navidrome -> stringResource(R.string.remote_api_version)
                                            proto.isMediaServer -> stringResource(R.string.remote_review_scope)
                                            else -> stringResource(R.string.remote_dir_folder)
                                        },
                                        extraValue = when {
                                            proto == ProtocolType.Navidrome -> apiVersion.trim().ifEmpty { "1.16.1" }
                                            proto.isMediaServer -> stringResource(R.string.remote_review_scope_all)
                                            proto == ProtocolType.SMB -> {
                                                val p = SmbPath.normalize(basePath.ifBlank { share })
                                                if (p == SmbPath.ROOT) "/" else p.replace('\\', '/')
                                            }
                                            else -> basePath.trim().ifBlank { "/" }
                                        },
                                        enabled = enabled,
                                        onEnabled = { enabled = it },
                                    )
                                }
                                Spacer(Modifier.height(20.dp))
                            }

                            // 底栏：上一步 + 主按钮
                            val smbDirReady = share.isNotBlank() || basePath.isNotBlank()
                            val nextDisabled = when (wizardStep) {
                                STEP_TYPE -> currentProtocolOrNull() == null
                                STEP_DIRECTORY -> proto == ProtocolType.SMB && !smbDirReady
                                else -> false
                            }
                            val nextLabel = when (wizardStep) {
                                STEP_TYPE -> if (currentProtocolOrNull() == null) {
                                    stringResource(R.string.remote_pick_service_first)
                                } else {
                                    stringResource(R.string.remote_next)
                                }
                                STEP_DIRECTORY -> if (proto == ProtocolType.SMB && !smbDirReady) {
                                    stringResource(R.string.remote_pick_share_first)
                                } else {
                                    stringResource(R.string.remote_next)
                                }
                                STEP_REVIEW -> when {
                                    isEdit -> stringResource(R.string.remote_save_edit)
                                    enabled -> stringResource(R.string.remote_save_import)
                                    else -> stringResource(R.string.remote_save_conn)
                                }
                                else -> stringResource(R.string.remote_next)
                            }
                            Row(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .padding(horizontal = 20.dp)
                                    .padding(top = 10.dp, bottom = 27.dp),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(10.dp),
                            ) {
                                if (stepIdx > 0) {
                                    PillLabel(
                                        text = stringResource(R.string.remote_prev),
                                        onClick = { wizBack() },
                                        filled = false,
                                    )
                                }
                                PillLabel(
                                    text = nextLabel,
                                    onClick = { wizNext() },
                                    filled = true,
                                    enabled = !nextDisabled && !busy,
                                    modifier = Modifier.weight(1f),
                                )
                            }
                        }
                    }
                },
                // ── 导入进度页（新建并启用后展示）──
                SecondaryLayer("remote-done", visible = doneInfo != null) {
                    shownDone?.let { info ->
                        RemoteDoneLayer(
                            info = info,
                            busy = busy,
                            progress = progress,
                            message = message,
                            onBackHome = { doneInfo = null },
                            onAddMore = {
                                doneInfo = null
                                openNewWizard()
                            },
                        )
                    }
                },
            ),
            base = {
                RemoteHomeContent(
                    profiles = profiles,
                    songCount = songs.size,
                    cachedCount = cachedIds.size,
                    busy = busy,
                    message = message,
                    progress = progress,
                    onBack = onBack,
                    onNew = { openNewWizard() },
                    onEdit = { openEditWizard(it) },
                    onTest = { viewModel.test(it) },
                    onBackfill = { backfillTarget = it },
                    onDelete = { deleteTarget = it },
                    onToggle = { profile, on ->
                        viewModel.setEnabled(profile, on)
                        showToast(
                            if (on) enabledFmt.format(profile.name) else disabledFmt.format(profile.name),
                        )
                    },
                    onBackfillAll = { confirmBackfillAll = true },
                    onBackfillCovers = { confirmCovers = true },
                    onClearCache = { confirmClearCache = true },
                    permissionBanner = permissionBanner,
                )
            },
        )

        // 轻提示（底部居中，2.8 秒自动消失）
        val shownToast = rememberLastNonNull(toast)
        AnimatedVisibility(
            visible = toast != null,
            enter = fadeIn(),
            exit = fadeOut(),
            modifier = Modifier.align(Alignment.BottomCenter),
        ) {
            Row(
                modifier = Modifier
                    .padding(horizontal = 18.dp)
                    .padding(bottom = 30.dp)
                    .clip(RoundedCornerShape(15.dp))
                    .background(Color(palette.backgroundStops.last().argb).copy(alpha = 0.94f))
                    .border(1.dp, primary.copy(alpha = 0.16f), RoundedCornerShape(15.dp))
                    .padding(horizontal = 14.dp, vertical = 10.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(7.dp),
            ) {
                // accent 直接当字色在浅色主题只有 1.29:1，先过可读性判据（VisualLanguageTest）
                Text(
                    "✓",
                    fontSize = 12.sp,
                    fontWeight = FontWeight.Bold,
                    color = Color(badgeTintOn(palette, palette.accent)),
                )
                Text(
                    text = shownToast?.first.orEmpty(),
                    fontSize = 11.5.sp,
                    fontWeight = FontWeight.Medium,
                    color = primary,
                )
            }
        }
    }
}

// ───────────────────────── 首页（总览） ─────────────────────────

@Composable
private fun RemoteHomeContent(
    profiles: List<ConnectionProfile>,
    songCount: Int,
    cachedCount: Int,
    busy: Boolean,
    message: RemoteMessage?,
    progress: SyncProgress?,
    onBack: () -> Unit,
    onNew: () -> Unit,
    onEdit: (ConnectionProfile) -> Unit,
    onTest: (ConnectionProfile) -> Unit,
    onBackfill: (ConnectionProfile) -> Unit,
    onDelete: (ConnectionProfile) -> Unit,
    onToggle: (ConnectionProfile, Boolean) -> Unit,
    onBackfillAll: () -> Unit,
    onBackfillCovers: () -> Unit,
    onClearCache: () -> Unit,
    permissionBanner: @Composable () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 20.dp),
    ) {
        Spacer(Modifier.height(14.dp))
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            BackTile(onBack = onBack, description = stringResource(R.string.GoBack))
            Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                Text(
                    text = stringResource(R.string.RemoteMusic),
                    fontSize = 22.sp,
                    fontWeight = FontWeight.Bold,
                    color = primary,
                )
                Text(
                    text = stringResource(R.string.RemoteMusicSubtitle),
                    fontSize = 12.sp,
                    color = secondary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
        Spacer(Modifier.height(14.dp))

        permissionBanner()

        message?.let { msg ->
            Text(
                text = remoteMessageText(msg),
                fontSize = 12.sp,
                color = primary,
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(14.dp))
                    .background(Color(palette.primary).copy(alpha = 0.14f))
                    .padding(horizontal = 12.dp, vertical = 8.dp),
            )
            Spacer(Modifier.height(10.dp))
        }

        progress?.let { p ->
            RemoteProgressPanel(p)
            Spacer(Modifier.height(10.dp))
        }

        if (profiles.isEmpty()) {
            RemoteEmptyState(onNew = onNew)
        } else {
            // Hero：先看状态（网络歌曲总数 + 连接启用情况），再管理
            RemoteHeroCard(
                songCount = songCount,
                total = profiles.size,
                enabled = profiles.count { it.isEnabled },
            )
            Spacer(Modifier.height(18.dp))

            // 分区头：我的连接 + 数量 + 新建连接
            Row(
                modifier = Modifier.fillMaxWidth().padding(horizontal = 2.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    text = stringResource(R.string.remote_my_connections),
                    fontSize = 14.5.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = primary,
                )
                Spacer(Modifier.width(8.dp))
        CountBadge(profiles.size)
                Spacer(Modifier.weight(1f))
                SmallPillButton(
                    text = stringResource(R.string.remote_new_conn),
                    filled = true,
                    enabled = !busy,
                    onClick = onNew,
                )
            }
            Spacer(Modifier.height(11.dp))

            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                profiles.forEach { profile ->
                    RemoteConnCard(
                        profile = profile,
                        busy = busy,
                        onEdit = { onEdit(profile) },
                        onTest = { onTest(profile) },
                        onBackfill = { onBackfill(profile) },
                        onDelete = { onDelete(profile) },
                        onToggle = { on -> onToggle(profile, on) },
                    )
                }
            }

            // 整理音乐库：补全元数据 + 补全封面收进同一张卡
            val backfillable = profiles.count { !it.protocol.isMediaServer }
            if (backfillable > 0) {
                Spacer(Modifier.height(16.dp))
                RemoteMaintCard(
                    backfillable = backfillable,
                    busy = busy,
                    onBackfillAll = onBackfillAll,
                    onCovers = onBackfillCovers,
                )
            }

            // 离线缓存独立成卡
            Spacer(Modifier.height(12.dp))
            RemoteCacheCard(cachedCount = cachedCount, busy = busy, onClear = onClearCache)

            Spacer(Modifier.height(15.dp))
            Text(
                text = stringResource(R.string.remote_foot_note),
                fontSize = 9.5.sp,
                color = secondary.copy(alpha = 0.6f),
                textAlign = TextAlign.Center,
                modifier = Modifier.fillMaxWidth(),
            )
        }
        Spacer(Modifier.height(24.dp))
    }
}

/** Hero 统计卡：网络歌曲总数 + 连接概况 + 装饰性唱片/卫星 */
@Composable
private fun RemoteHeroCard(songCount: Int, total: Int, enabled: Int) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val accent = Color(palette.accent)
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .glassCard(palette = palette, corner = 24)
            .padding(start = 20.dp, end = 12.dp, top = 18.dp, bottom = 16.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(7.dp)) {
                Box(Modifier.size(6.dp).clip(CircleShape).background(accent))
                Text(
                    text = stringResource(R.string.remote_hero_overline),
                    fontSize = 10.5.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = secondary,
                    letterSpacing = 0.5.sp,
                )
            }
            Row(verticalAlignment = Alignment.Bottom) {
                Text(
                    text = songCount.toString(),
                    fontSize = 38.sp,
                    lineHeight = 38.sp,
                    fontWeight = FontWeight.Bold,
                    color = ink,
                    letterSpacing = (-1).sp,
                )
                Spacer(Modifier.width(5.dp))
                Text(
                    text = stringResource(R.string.remote_hero_unit),
                    fontSize = 12.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = secondary,
                    modifier = Modifier.padding(bottom = 4.dp),
                )
            }
            Text(
                text = stringResource(R.string.remote_hero_meta, total, enabled),
                fontSize = 11.sp,
                color = secondary,
            )
        }
        RemoteHeroArt()
    }
}

/** Hero 右侧的唱片 + 三颗协议卫星（纯装饰，不参与语义） */
@Composable
private fun RemoteHeroArt() {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    Box(modifier = Modifier.width(126.dp).height(118.dp)) {
        Box(Modifier.size(118.dp).align(Alignment.TopCenter).border(1.dp, ink.copy(alpha = 0.10f), CircleShape))
        Box(Modifier.size(90.dp).align(Alignment.Center).border(1.dp, ink.copy(alpha = 0.14f), CircleShape))
        Box(
            modifier = Modifier
                .size(52.dp)
                .align(Alignment.Center)
                .clip(CircleShape)
                .background(ink.copy(alpha = 0.10f))
                .border(1.dp, ink.copy(alpha = 0.20f), CircleShape),
            contentAlignment = Alignment.Center,
        ) {
            Icon(
                painter = painterResource(R.drawable.ic_album),
                contentDescription = null,
                tint = ink.copy(alpha = 0.85f),
                modifier = Modifier.size(22.dp),
            )
        }
        HeroSat("ND", Color(0xFFB79BFF), Modifier.align(Alignment.TopEnd).padding(top = 6.dp))
        HeroSat("DAV", Color(0xFF7FE3D4), Modifier.align(Alignment.BottomStart).padding(bottom = 8.dp))
        HeroSat("SMB", Color(0xFFFFB37F), Modifier.align(Alignment.BottomEnd).padding(end = 14.dp))
    }
}

@Composable
private fun HeroSat(text: String, tint: Color, modifier: Modifier = Modifier) {
    Box(
        modifier = modifier
            .size(28.dp)
            .clip(RoundedCornerShape(10.dp))
            .background(tint.copy(alpha = 0.22f))
            .border(1.dp, tint.copy(alpha = 0.40f), RoundedCornerShape(10.dp)),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text = text,
            fontSize = 7.5.sp,
            fontWeight = FontWeight.Bold,
            color = tint,
            letterSpacing = 0.2.sp,
            maxLines = 1,
        )
    }
}

/** 连接数徽标：纯展示、不可点，和可选择项用的 GlassChip 不是一类控件 */
@Composable
private fun CountBadge(count: Int) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    Text(
        text = count.toString(),
        fontSize = 10.sp,
        fontWeight = FontWeight.SemiBold,
        color = Color(palette.textSecondary),
        modifier = Modifier
            .clip(RoundedCornerShape(999.dp))
            .background(ink.copy(alpha = 0.07f))
            .border(1.dp, ink.copy(alpha = 0.10f), RoundedCornerShape(999.dp))
            .padding(horizontal = 7.dp, vertical = 2.dp),
    )
}

/** 一张连接卡：协议色徽章 / 名称 + 运行状态 / 地址 / 开关 / 标签 / 操作行 */
@Composable
private fun RemoteConnCard(
    profile: ConnectionProfile,
    busy: Boolean,
    onEdit: () -> Unit,
    onTest: () -> Unit,
    onBackfill: () -> Unit,
    onDelete: () -> Unit,
    onToggle: (Boolean) -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val tint = protocolTint(profile.protocol)
    val isOff = !profile.isEnabled

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .glassCard(palette = palette, corner = 24)
            .padding(start = 14.dp, end = 14.dp, top = 14.dp, bottom = 6.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            // 徽章按协议着色：一眼分清这台是 Navidrome 还是 WebDAV/SMB
            Box(
                modifier = Modifier
                    .size(44.dp)
                    .clip(RoundedCornerShape(14.dp))
                    .background(tint.copy(alpha = if (isOff) 0.10f else 0.20f))
                    .border(1.dp, tint.copy(alpha = if (isOff) 0.18f else 0.32f), RoundedCornerShape(14.dp)),
                contentAlignment = Alignment.Center,
            ) {
                Icon(
                    painter = painterResource(protocolIcon(profile.protocol)),
                    contentDescription = null,
                    tint = tint.copy(alpha = if (isOff) 0.55f else 0.95f),
                    modifier = Modifier.size(21.dp),
                )
            }
            Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    Text(
                        text = profile.name,
                        fontSize = 15.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = if (isOff) ink.copy(alpha = 0.72f) else ink,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f, fill = false),
                    )
                    RunStateBadge(enabled = profile.isEnabled)
                }
                Text(
                    text = displayAddress(profile),
                    fontSize = 10.5.sp,
                    color = secondary.copy(alpha = if (isOff) 0.6f else 1f),
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            // 启用开关：停用后这条连接的歌不再进音乐库（收藏/歌单/统计保留）
            Switch(
                checked = profile.isEnabled,
                onCheckedChange = { if (!busy) onToggle(it) },
                enabled = !busy,
                colors = SwitchDefaults.colors(
                    checkedThumbColor = Color.White,
                    checkedTrackColor = Color(palette.primary),
                    uncheckedThumbColor = Color.White.copy(alpha = 0.75f),
                    uncheckedTrackColor = Color.White.copy(alpha = 0.12f),
                ),
                modifier = Modifier.scale(0.8f),
            )
        }
        Spacer(Modifier.height(10.dp))
        // 标签行：协议名 + API 版本（Navidrome）、服务名（Emby/Jellyfin/Plex）或目录（WebDAV/SMB）
        Row(
            modifier = Modifier.padding(start = 56.dp),
            horizontalArrangement = Arrangement.spacedBy(6.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            ProtoTag(protocolBadge(profile.protocol), tint)
            ProtoTag(
                text = when {
                    profile.protocol == ProtocolType.Navidrome -> "API ${profile.apiVersion.ifBlank { "1.16.1" }}"
                    profile.protocol.isMediaServer -> protocolLabel(profile.protocol)
                    else -> stringResource(R.string.remote_tag_dir, dirDisplay(profile))
                },
                tint = ink.copy(alpha = 0.7f),
            )
        }
        Spacer(Modifier.height(11.dp))
        Box(Modifier.fillMaxWidth().height(1.dp).background(ink.copy(alpha = 0.07f)))
        // 操作行：测试连接 / 补全元数据在左，编辑 / 删除在右
        Row(
            modifier = Modifier.fillMaxWidth().padding(vertical = 2.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            LinkAction(
                text = stringResource(R.string.remote_test_connection),
                enabled = !busy,
                onClick = onTest,
            )
            // 只有 WebDAV/SMB 需要补：媒体服务器（Subsonic/Navidrome、Emby、Jellyfin、Plex）的清单本来就带这些列，摆出来就是假控件
            if (!profile.protocol.isMediaServer) {
                LinkAction(
                    text = stringResource(R.string.remote_backfill),
                    enabled = !busy,
                    onClick = onBackfill,
                )
            }
            Spacer(Modifier.weight(1f))
            IconAction(R.drawable.ic_edit, enabled = !busy, onClick = onEdit)
            IconAction(R.drawable.ic_close, danger = true, enabled = !busy, onClick = onDelete)
        }
    }
}

@Composable
private fun RunStateBadge(enabled: Boolean) {
    val color = if (enabled) Color(0xFF76E0AE) else Color(0xFF93A3B8)
    Row(
        modifier = Modifier
            .clip(RoundedCornerShape(999.dp))
            .background(color.copy(alpha = 0.10f))
            .border(1.dp, color.copy(alpha = 0.18f), RoundedCornerShape(999.dp))
            .padding(horizontal = 6.dp, vertical = 2.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(4.dp),
    ) {
        Box(Modifier.size(4.dp).clip(CircleShape).background(color))
        Text(
            text = stringResource(if (enabled) R.string.remote_enabled else R.string.remote_disabled),
            fontSize = 9.sp,
            fontWeight = FontWeight.SemiBold,
            color = color,
            maxLines = 1,
        )
    }
}

@Composable
private fun ProtoTag(text: String, tint: Color) {
    Text(
        text = text,
        fontSize = 9.5.sp,
        fontWeight = FontWeight.Medium,
        color = tint,
        maxLines = 1,
        overflow = TextOverflow.Ellipsis,
        modifier = Modifier
            .clip(RoundedCornerShape(999.dp))
            .background(tint.copy(alpha = 0.09f))
            .border(1.dp, tint.copy(alpha = 0.16f), RoundedCornerShape(999.dp))
            .padding(horizontal = 8.dp, vertical = 3.dp),
    )
}

@Composable
private fun LinkAction(text: String, enabled: Boolean, onClick: () -> Unit) {
    val palette = LocalCatClawPalette.current
    Text(
        text = text,
        fontSize = 11.sp,
        fontWeight = FontWeight.Medium,
        color = Color(palette.textSecondary).copy(alpha = if (enabled) 1f else 0.38f),
        maxLines = 1,
        modifier = Modifier
            .clip(RoundedCornerShape(9.dp))
            .clickable(enabled = enabled, onClick = onClick)
            .padding(horizontal = 8.dp, vertical = 8.dp),
    )
}

@Composable
private fun IconAction(
    @DrawableRes iconRes: Int,
    danger: Boolean = false,
    enabled: Boolean = true,
    onClick: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val tint = if (danger) Color(0xFFFF6B6B) else Color(palette.textSecondary)
    Box(
        modifier = Modifier
            .padding(start = 2.dp)
            .size(34.dp)
            .clip(RoundedCornerShape(9.dp))
            .clickable(enabled = enabled, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Icon(
            painter = painterResource(iconRes),
            contentDescription = null,
            tint = tint.copy(alpha = if (enabled) 1f else 0.35f),
            modifier = Modifier.size(15.dp),
        )
    }
}

/** 小号胶囊按钮（卡片内的「全部补全 / 补全封面 / 新建连接」） */
@Composable
private fun SmallPillButton(
    text: String,
    enabled: Boolean = true,
    filled: Boolean = false,
    onClick: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val shape = RoundedCornerShape(999.dp)
    Text(
        text = text,
        fontSize = 11.sp,
        fontWeight = FontWeight.SemiBold,
        color = ink.copy(alpha = if (enabled) 0.9f else 0.4f),
        maxLines = 1,
        modifier = Modifier
            .clip(shape)
            .background(if (filled) ink.copy(alpha = 0.16f) else Color.Transparent)
            .border(1.dp, ink.copy(alpha = if (filled) 0.30f else 0.16f), shape)
            .clickable(enabled = enabled, onClick = onClick)
            .padding(horizontal = 12.dp, vertical = 7.dp),
    )
}

/** 整理音乐库卡：补全元数据 + 补全封面统一收进来，按钮不再四散 */
@Composable
private fun RemoteMaintCard(
    backfillable: Int,
    busy: Boolean,
    onBackfillAll: () -> Unit,
    onCovers: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val accent = Color(palette.accent)
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .glassCard(palette = palette, corner = 24)
            .padding(15.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(11.dp)) {
            Box(
                modifier = Modifier
                    .size(36.dp)
                    .clip(RoundedCornerShape(12.dp))
                    .background(accent.copy(alpha = 0.14f))
                    .border(1.dp, accent.copy(alpha = 0.22f), RoundedCornerShape(12.dp)),
                contentAlignment = Alignment.Center,
            ) {
                Icon(
                    painter = painterResource(R.drawable.ic_spark),
                    contentDescription = null,
                    tint = accent,
                    modifier = Modifier.size(17.dp),
                )
            }
            Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                Text(
                    text = stringResource(R.string.remote_organize_library),
                    fontSize = 13.5.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = ink,
                )
                Text(
                    text = stringResource(R.string.remote_organize_sub, backfillable),
                    fontSize = 10.sp,
                    color = secondary,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
        Spacer(Modifier.height(12.dp))
        Box(Modifier.fillMaxWidth().height(1.dp).background(ink.copy(alpha = 0.07f)))
        MaintRow(
            title = stringResource(R.string.remote_backfill),
            sub = stringResource(R.string.remote_backfill_meta_sub),
            buttonText = stringResource(R.string.remote_backfill_all),
            enabled = !busy,
            onClick = onBackfillAll,
        )
        Box(Modifier.fillMaxWidth().height(1.dp).background(ink.copy(alpha = 0.07f)))
        MaintRow(
            title = stringResource(R.string.remote_cover_fill),
            sub = stringResource(R.string.remote_backfill_cover_sub),
            buttonText = stringResource(R.string.remote_cover_fill),
            enabled = !busy,
            onClick = onCovers,
        )
        Box(Modifier.fillMaxWidth().height(1.dp).background(ink.copy(alpha = 0.07f)))
        Spacer(Modifier.height(10.dp))
        Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            Icon(
                painter = painterResource(R.drawable.ic_info),
                contentDescription = null,
                tint = accent.copy(alpha = 0.8f),
                modifier = Modifier.size(12.dp),
            )
            Text(
                text = stringResource(R.string.remote_backfill_wifi_tip),
                fontSize = 9.5.sp,
                color = secondary,
                modifier = Modifier.weight(1f),
            )
        }
    }
}

@Composable
private fun MaintRow(
    title: String,
    sub: String,
    buttonText: String,
    enabled: Boolean,
    onClick: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    Row(
        modifier = Modifier.fillMaxWidth().padding(vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
            Text(
                text = title,
                fontSize = 12.sp,
                fontWeight = FontWeight.SemiBold,
                color = Color(palette.textPrimary),
            )
            Text(
                text = sub,
                fontSize = 10.sp,
                color = Color(palette.textSecondary),
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
            )
        }
        SmallPillButton(text = buttonText, enabled = enabled, onClick = onClick)
    }
}

/** 离线缓存卡：已缓存数量 + 清理 */
@Composable
private fun RemoteCacheCard(cachedCount: Int, busy: Boolean, onClear: () -> Unit) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .glassCard(palette = palette, corner = 22)
            .padding(horizontal = 14.dp, vertical = 13.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(11.dp),
    ) {
        Box(
            modifier = Modifier
                .size(38.dp)
                .clip(RoundedCornerShape(12.dp))
                .background(ink.copy(alpha = 0.08f))
                .border(1.dp, ink.copy(alpha = 0.14f), RoundedCornerShape(12.dp)),
            contentAlignment = Alignment.Center,
        ) {
            Icon(
                painter = painterResource(R.drawable.ic_download),
                contentDescription = null,
                tint = ink.copy(alpha = 0.85f),
                modifier = Modifier.size(18.dp),
            )
        }
        Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(3.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(7.dp)) {
                Text(
                    text = stringResource(R.string.remote_cache_title),
                    fontSize = 12.5.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = ink,
                )
                Text(
                    text = stringResource(R.string.remote_cache_pill, cachedCount),
                    fontSize = 9.5.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = secondary,
                    modifier = Modifier
                        .clip(RoundedCornerShape(999.dp))
                        .background(ink.copy(alpha = 0.08f))
                        .padding(horizontal = 7.dp, vertical = 2.dp),
                )
            }
            Text(
                text = stringResource(R.string.remote_cache_desc_short),
                fontSize = 10.sp,
                color = secondary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        Text(
            text = stringResource(R.string.remote_cache_clear),
            fontSize = 11.sp,
            fontWeight = FontWeight.SemiBold,
            color = Color(0xFFFF8B8B).copy(alpha = if (cachedCount > 0 && !busy) 1f else 0.35f),
            modifier = Modifier
                .clip(RoundedCornerShape(9.dp))
                .clickable(enabled = cachedCount > 0 && !busy, onClick = onClear)
                .padding(horizontal = 8.dp, vertical = 8.dp),
        )
    }
}

/** 空状态：没有连接时也是入口 —— 三种协议一句话讲清，直接开始第一个连接 */
@Composable
private fun RemoteEmptyState(onNew: () -> Unit) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    Column(
        modifier = Modifier.fillMaxWidth().padding(top = 26.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Box(Modifier.size(172.dp), contentAlignment = Alignment.Center) {
            Box(Modifier.size(168.dp).border(1.dp, ink.copy(alpha = 0.08f), CircleShape))
            Box(Modifier.size(124.dp).border(1.dp, ink.copy(alpha = 0.11f), CircleShape))
            Box(Modifier.size(76.dp).border(1.dp, ink.copy(alpha = 0.15f), CircleShape))
            Box(
                modifier = Modifier
                    .size(70.dp)
                    .clip(RoundedCornerShape(22.dp))
                    .background(ink.copy(alpha = 0.10f))
                    .border(1.dp, ink.copy(alpha = 0.18f), RoundedCornerShape(22.dp)),
                contentAlignment = Alignment.Center,
            ) {
                Icon(
                    painter = painterResource(R.drawable.ic_album),
                    contentDescription = null,
                    tint = ink.copy(alpha = 0.9f),
                    modifier = Modifier.size(29.dp),
                )
            }
            EmptySat(R.drawable.ic_album, Color(0xFFB79BFF), Modifier.align(Alignment.TopStart).padding(start = 11.dp, top = 10.dp))
            EmptySat(R.drawable.ic_cloud, Color(0xFF7FE3D4), Modifier.align(Alignment.TopEnd).padding(end = 4.dp, top = 46.dp))
            EmptySat(R.drawable.ic_nav_server, Color(0xFFFFB37F), Modifier.align(Alignment.BottomStart).padding(start = 36.dp, bottom = 10.dp))
        }
        Spacer(Modifier.height(13.dp))
        Text(
            text = stringResource(R.string.remote_empty_title),
            fontSize = 21.sp,
            fontWeight = FontWeight.Bold,
            color = ink,
            textAlign = TextAlign.Center,
        )
        Spacer(Modifier.height(9.dp))
        Text(
            text = stringResource(R.string.remote_empty_copy),
            fontSize = 12.sp,
            color = secondary,
            textAlign = TextAlign.Center,
            modifier = Modifier.padding(horizontal = 10.dp),
        )
        Spacer(Modifier.height(22.dp))
        PillLabel(
            text = stringResource(R.string.remote_empty_cta),
            onClick = onNew,
            filled = true,
        )
        Spacer(Modifier.height(25.dp))
        FlowRow(
            modifier = Modifier.padding(horizontal = 18.dp),
            horizontalArrangement = Arrangement.spacedBy(7.dp, Alignment.CenterHorizontally),
            verticalArrangement = Arrangement.spacedBy(6.dp),
        ) {
            Text(
                text = stringResource(R.string.remote_support),
                fontSize = 10.sp,
                color = secondary.copy(alpha = 0.7f),
                modifier = Modifier.align(Alignment.CenterVertically),
            )
    SupportTag("Navidrome", Color(0xFFB79BFF))
    SupportTag("Emby", Color(0xFF8FD16A))
    SupportTag("Jellyfin", Color(0xFF6FC8FF))
    SupportTag("Plex", Color(0xFFFFD166))
    SupportTag("WebDAV", Color(0xFF7FE3D4))
    SupportTag("SMB", Color(0xFFFFB37F))
        }
    }
}

@Composable
private fun EmptySat(@DrawableRes iconRes: Int, tint: Color, modifier: Modifier = Modifier) {
    Box(
        modifier = modifier
            .size(34.dp)
            .clip(RoundedCornerShape(12.dp))
            .background(tint.copy(alpha = 0.22f))
            .border(1.dp, tint.copy(alpha = 0.36f), RoundedCornerShape(12.dp)),
        contentAlignment = Alignment.Center,
    ) {
        Icon(
            painter = painterResource(iconRes),
            contentDescription = null,
            tint = tint,
            modifier = Modifier.size(16.dp),
        )
    }
}

/** 协议支持标签：带一颗协议色圆点的静态标签，不参与选择，故不套 GlassChip */
@Composable
private fun SupportTag(label: String, tint: Color) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    Row(
        modifier = Modifier
            .clip(RoundedCornerShape(999.dp))
            .background(ink.copy(alpha = 0.05f))
            .border(1.dp, ink.copy(alpha = 0.10f), RoundedCornerShape(999.dp))
            .padding(horizontal = 9.dp, vertical = 5.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(5.dp),
    ) {
        Box(Modifier.size(5.dp).clip(CircleShape).background(tint))
        Text(
            text = label,
            fontSize = 10.sp,
            fontWeight = FontWeight.Medium,
            color = Color(palette.textSecondary),
            maxLines = 1,
        )
    }
}

/** 导入进度面板（首页：开关启用等后台任务时展示） */
@Composable
private fun RemoteProgressPanel(p: SyncProgress) {
    val palette = LocalCatClawPalette.current
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(14.dp))
            .background(Color.White.copy(alpha = 0.06f))
            .padding(horizontal = 14.dp, vertical = 12.dp),
        verticalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            CircularProgressIndicator(
                modifier = Modifier.size(16.dp),
                strokeWidth = 2.dp,
                color = Color(highlightOnGlassCard(palette)),
            )
            Text(
                text = if (p.unknownTotal) {
                    stringResource(R.string.remote_sync_listing)
                } else {
                    stringResource(R.string.remote_sync_progress, p.done, p.total)
                },
                fontSize = 12.sp,
                color = Color(palette.textPrimary),
                modifier = Modifier.weight(1f),
            )
            if (!p.unknownTotal && p.total > 0) {
                Text(
                    text = "${p.done * 100 / p.total}%",
                    fontSize = 11.sp,
                    color = Color(palette.textSecondary),
                )
            }
        }
        if (!p.unknownTotal && p.total > 0) {
            LinearProgressIndicator(
                progress = { p.done.toFloat() / p.total },
                modifier = Modifier.fillMaxWidth().height(3.dp).clip(RoundedCornerShape(2.dp)),
                color = Color(highlightOnGlassCard(palette)),
                trackColor = Color.White.copy(alpha = 0.12f),
            )
        }
    }
}

// ───────────────────────── 向导 ─────────────────────────

/** 步骤条：已完成打勾，当前步高亮 */
@Composable
private fun WizardStepper(steps: List<String>, currentIndex: Int) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val accent = Color(palette.accent)
    Row(modifier = Modifier.fillMaxWidth().padding(horizontal = 20.dp)) {
        steps.forEachIndexed { index, key ->
            val done = index < currentIndex
            val active = index == currentIndex
            Column(modifier = Modifier.weight(1f)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Box(
                        modifier = Modifier
                            .size(22.dp)
                            .clip(CircleShape)
                            .background(
                                when {
                                    active -> ink.copy(alpha = 0.90f)
                                    done -> accent.copy(alpha = 0.14f)
                                    else -> ink.copy(alpha = 0.06f)
                                },
                            )
                            .border(
                                width = 1.dp,
                                color = when {
                                    active -> Color.Transparent
                                    done -> accent.copy(alpha = 0.35f)
                                    else -> ink.copy(alpha = 0.14f)
                                },
                                shape = CircleShape,
                            ),
                        contentAlignment = Alignment.Center,
                    ) {
                        Text(
                            text = if (done) "✓" else (index + 1).toString().padStart(2, '0'),
                            fontSize = if (done) 10.sp else 8.sp,
                            fontWeight = FontWeight.Bold,
                            color = when {
                                active -> Color(inkOn(palette.textPrimary))
                                done -> accent
                                else -> secondary.copy(alpha = 0.7f)
                            },
                        )
                    }
                    if (index < steps.lastIndex) {
                        Box(
                            modifier = Modifier
                                .weight(1f)
                                .padding(horizontal = 4.dp)
                                .height(1.dp)
                                .background(if (done) accent.copy(alpha = 0.4f) else ink.copy(alpha = 0.12f)),
                        )
                    }
                }
                Spacer(Modifier.height(5.dp))
                Text(
                    text = stringResource(
                        when (key) {
                            STEP_TYPE -> R.string.remote_step_type
                            STEP_CONNECT -> R.string.remote_step_connect
                            STEP_DIRECTORY -> R.string.remote_step_directory
                            else -> R.string.remote_step_review
                        },
                    ),
                    fontSize = 10.5.sp,
                    fontWeight = if (active) FontWeight.SemiBold else FontWeight.Normal,
                    color = when {
                        active -> ink
                        done -> secondary
                        else -> secondary.copy(alpha = 0.6f)
                    },
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
    }
}

/** 步骤 1：选服务 —— 每种协议各一张可选卡片 */
@Composable
private fun WizardTypeStep(selected: ProtocolType?, onPick: (ProtocolType) -> Unit) {
    val palette = LocalCatClawPalette.current
    val secondary = Color(palette.textSecondary)
    val accent = Color(palette.accent)
    val ink = Color(palette.textPrimary)
    Column {
        StepHead(
            kicker = stringResource(R.string.remote_step_type),
            title = stringResource(R.string.remote_type_title),
            desc = stringResource(R.string.remote_type_desc),
        )
        Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
            ServiceOptionCard(
                proto = ProtocolType.Navidrome,
                selected = selected == ProtocolType.Navidrome,
                recommended = true,
                onClick = { onPick(ProtocolType.Navidrome) },
            )
            ServiceOptionCard(
                proto = ProtocolType.Emby,
                selected = selected == ProtocolType.Emby,
                recommended = false,
                onClick = { onPick(ProtocolType.Emby) },
            )
            ServiceOptionCard(
                proto = ProtocolType.Jellyfin,
                selected = selected == ProtocolType.Jellyfin,
                recommended = false,
                onClick = { onPick(ProtocolType.Jellyfin) },
            )
            ServiceOptionCard(
                proto = ProtocolType.Plex,
                selected = selected == ProtocolType.Plex,
                recommended = false,
                onClick = { onPick(ProtocolType.Plex) },
            )
            ServiceOptionCard(
                proto = ProtocolType.WebDAV,
                selected = selected == ProtocolType.WebDAV,
                recommended = false,
                onClick = { onPick(ProtocolType.WebDAV) },
            )
            ServiceOptionCard(
                proto = ProtocolType.SMB,
                selected = selected == ProtocolType.SMB,
                recommended = false,
                onClick = { onPick(ProtocolType.SMB) },
            )
            ServiceOptionCard(
                proto = ProtocolType.Dlna,
                selected = selected == ProtocolType.Dlna,
                recommended = false,
                onClick = { onPick(ProtocolType.Dlna) },
            )
            ServiceOptionCard(
                proto = ProtocolType.Nfs,
                selected = selected == ProtocolType.Nfs,
                recommended = false,
                onClick = { onPick(ProtocolType.Nfs) },
            )
            ServiceOptionCard(
                proto = ProtocolType.Ftp,
                selected = selected == ProtocolType.Ftp,
                recommended = false,
                onClick = { onPick(ProtocolType.Ftp) },
            )
            ServiceOptionCard(
                proto = ProtocolType.Sftp,
                selected = selected == ProtocolType.Sftp,
                recommended = false,
                onClick = { onPick(ProtocolType.Sftp) },
            )
        }
        Spacer(Modifier.height(14.dp))
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .clip(RoundedCornerShape(16.dp))
                .background(ink.copy(alpha = 0.04f))
                .border(1.dp, ink.copy(alpha = 0.08f), RoundedCornerShape(16.dp))
                .padding(horizontal = 12.dp, vertical = 11.dp),
            horizontalArrangement = Arrangement.spacedBy(9.dp),
        ) {
            Icon(
                painter = painterResource(R.drawable.ic_info),
                contentDescription = null,
                tint = accent,
                modifier = Modifier.size(15.dp),
            )
            Text(
                text = stringResource(R.string.remote_type_tip),
                fontSize = 10.sp,
                color = secondary,
                modifier = Modifier.weight(1f),
            )
        }
    }
}

@Composable
private fun ServiceOptionCard(
    proto: ProtocolType,
    selected: Boolean,
    recommended: Boolean,
    onClick: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val tint = protocolTint(proto)
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .glassCard(palette = palette, corner = 22, selected = selected)
            .clickable(onClick = onClick)
            .padding(horizontal = 13.dp, vertical = 13.dp),
        verticalAlignment = Alignment.Top,
        horizontalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Box(
            modifier = Modifier
                .size(46.dp)
                .clip(RoundedCornerShape(15.dp))
                .background(tint.copy(alpha = 0.20f))
                .border(1.dp, tint.copy(alpha = 0.30f), RoundedCornerShape(15.dp)),
            contentAlignment = Alignment.Center,
        ) {
            Icon(
                painter = painterResource(protocolIcon(proto)),
                contentDescription = null,
                tint = tint,
                modifier = Modifier.size(22.dp),
            )
        }
        Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(5.dp)) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                Text(
                    text = protocolLabel(proto),
                    fontSize = 14.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = ink,
                    maxLines = 1,
                )
                if (recommended) {
                    Text(
                        text = stringResource(R.string.remote_type_recommended),
                        fontSize = 8.5.sp,
                        fontWeight = FontWeight.Bold,
                        color = Color(inkOn(palette.accent)),
                        maxLines = 1,
                        modifier = Modifier
                            .clip(RoundedCornerShape(6.dp))
                            .background(Color(palette.accent))
                            .padding(horizontal = 6.dp, vertical = 2.dp),
                    )
                }
                Text(
                    text = stringResource(protocolTaglineRes(proto)),
                    fontSize = 9.sp,
                    color = secondary,
                    maxLines = 1,
                    modifier = Modifier
                        .clip(RoundedCornerShape(6.dp))
                        .border(1.dp, ink.copy(alpha = 0.11f), RoundedCornerShape(6.dp))
                        .padding(horizontal = 5.dp, vertical = 2.dp),
                )
            }
            Text(
                text = stringResource(
                    when (proto) {
                        ProtocolType.Navidrome -> R.string.remote_proto_ndr_desc
                        ProtocolType.Emby -> R.string.remote_proto_emby_desc
                        ProtocolType.Jellyfin -> R.string.remote_proto_jellyfin_desc
                        ProtocolType.Plex -> R.string.remote_proto_plex_desc
                        ProtocolType.WebDAV -> R.string.remote_proto_dav_desc
                        ProtocolType.SMB -> R.string.remote_proto_smb_desc
                        ProtocolType.Dlna -> R.string.remote_proto_dlna_desc
                        ProtocolType.Nfs -> R.string.remote_proto_nfs_desc
                        ProtocolType.Ftp -> R.string.remote_proto_ftp_desc
                        ProtocolType.Sftp -> R.string.remote_proto_sftp_desc
                    },
                ),
                fontSize = 10.5.sp,
                color = secondary,
            )
        }
        // 单选圈：选中后实底 + 勾
        Box(
            modifier = Modifier
                .padding(top = 2.dp)
                .size(20.dp)
                .clip(CircleShape)
                .background(if (selected) ink.copy(alpha = 0.90f) else Color.Transparent)
                .border(
                    width = 1.5.dp,
                    color = if (selected) Color.Transparent else ink.copy(alpha = 0.27f),
                    shape = CircleShape,
                ),
            contentAlignment = Alignment.Center,
        ) {
            if (selected) {
                Text(
                    text = "✓",
                    fontSize = 11.sp,
                    fontWeight = FontWeight.Bold,
                    color = Color(inkOn(palette.textPrimary)),
                )
            }
        }
    }
}

/** 步骤 2：连接信息 —— 只显示当前协议需要的字段 + 高级选项 + 测试连接 */
@Composable
private fun WizardConnectStep(
    proto: ProtocolType,
    host: String,
    onHost: (String) -> Unit,
    port: String,
    onPort: (String) -> Unit,
    user: String,
    onUser: (String) -> Unit,
    pass: String,
    onPass: (String) -> Unit,
    showPass: Boolean,
    onToggleShowPass: () -> Unit,
    useHttps: Boolean,
    onHttps: (Boolean) -> Unit,
    basePath: String,
    onBasePath: (String) -> Unit,
    apiVersion: String,
    onApiVersion: (String) -> Unit,
    domain: String,
    onDomain: (String) -> Unit,
    advancedOpen: Boolean,
    onToggleAdvanced: () -> Unit,
    hostError: String?,
    portError: String?,
    busy: Boolean,
    testResult: RemoteMessage.TestResult?,
    onTest: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val accent = Color(palette.accent)
    Column {
        StepHead(
            kicker = stringResource(R.string.remote_step_connect),
            title = stringResource(R.string.remote_connect_title, protocolLabel(proto)),
            desc = stringResource(R.string.remote_connect_desc),
        )
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .glassCard(palette = palette, corner = 24)
                .padding(14.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Column(modifier = Modifier.weight(1.6f)) {
                    GlassField(
                        value = host,
                        onValue = onHost,
                        label = stringResource(R.string.remote_server_addr),
                    )
                }
                Column(modifier = Modifier.weight(1f)) {
                    GlassField(
                        value = port,
                        onValue = onPort,
                        label = stringResource(R.string.Port),
                    )
                }
            }
            hostError?.let { FieldErrorText(it) }
            portError?.let { FieldErrorText(it) }

            // DLNA 与 NFS 没有账号体系，不显示账号密码输入框（NFS 靠主机白名单授权）
            if (proto != ProtocolType.Dlna && proto != ProtocolType.Nfs) {
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    GlassField(
                        value = user,
                        onValue = onUser,
                        label = stringResource(R.string.Username),
                        modifier = Modifier.weight(1f),
                    )
                    GlassSecretField(
                        value = pass,
                        onValue = onPass,
                        label = stringResource(R.string.Password),
                        visible = showPass,
                        onToggleVisible = onToggleShowPass,
                        modifier = Modifier.weight(1f),
                    )
                }
            }
            if (proto == ProtocolType.Dlna) {
                Text(
                    text = stringResource(R.string.remote_dlna_hint),
                    fontSize = 9.5.sp,
                    color = secondary.copy(alpha = 0.8f),
                    modifier = Modifier.padding(horizontal = 2.dp),
                )
            }
            // 文件夹型流协议（FTP/SFTP/NFS）：可选起始目录；不填则 FTP/SFTP 从登录目录、NFS 从全部导出目录开始
            if (proto == ProtocolType.Ftp || proto == ProtocolType.Sftp || proto == ProtocolType.Nfs) {
                GlassField(
                    value = basePath,
                    onValue = onBasePath,
                    label = stringResource(R.string.remote_dir_optional),
                )
                Text(
                    text = stringResource(
                        if (proto == ProtocolType.Nfs) R.string.remote_dir_optional_nfs_hint else R.string.remote_dir_optional_hint,
                    ),
                    fontSize = 9.5.sp,
                    color = secondary.copy(alpha = 0.8f),
                    modifier = Modifier.padding(horizontal = 2.dp),
                )
            }
            // Plex 第三方登录（Google/Apple）账号没有密码，只能填 X-Plex-Token
            if (proto == ProtocolType.Plex) {
                Text(
                    text = stringResource(R.string.remote_plex_token_hint),
                    fontSize = 9.5.sp,
                    color = secondary.copy(alpha = 0.8f),
                    modifier = Modifier.padding(horizontal = 2.dp),
                )
            }

            // 协议决定 origin 的 scheme；SMB / DLNA / NFS / SFTP 没有 http/https 这一说；FTP 的开关就是 FTPS
            if (supportsHttpsToggle(proto)) {
                val isFtp = proto == ProtocolType.Ftp
                GlassSwitch(
                    label = stringResource(if (isFtp) R.string.remote_use_ftps else R.string.remote_use_https),
                    subtitle = stringResource(if (isFtp) R.string.remote_use_ftps_sub else R.string.remote_use_https_sub),
                    checked = useHttps,
                    onChange = onHttps,
                )
            }

            // 高级选项：只显示当前协议真正需要的那一格
            if (proto == ProtocolType.Navidrome || proto == ProtocolType.SMB) {
                Box(Modifier.fillMaxWidth().height(1.dp).background(ink.copy(alpha = 0.07f)))
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(10.dp))
                        .clickable { onToggleAdvanced() }
                        .padding(horizontal = 2.dp, vertical = 6.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(
                        text = stringResource(
                            if (proto == ProtocolType.Navidrome) R.string.remote_advanced_api else R.string.remote_advanced_domain,
                        ),
                        fontSize = 10.5.sp,
                        fontWeight = FontWeight.Medium,
                        color = secondary,
                        modifier = Modifier.weight(1f),
                    )
                    Text(
                        text = if (advancedOpen) "▴" else "▾",
                        fontSize = 11.sp,
                        color = secondary,
                    )
                }
                if (advancedOpen) {
                    if (proto == ProtocolType.Navidrome) {
                        GlassField(
                            value = apiVersion,
                            onValue = onApiVersion,
                            label = stringResource(R.string.remote_api_version),
                        )
                        Text(
                            text = stringResource(R.string.remote_advanced_api_note),
                            fontSize = 9.5.sp,
                            color = secondary.copy(alpha = 0.8f),
                            modifier = Modifier.padding(horizontal = 2.dp),
                        )
                    } else {
                        GlassField(
                            value = domain,
                            onValue = onDomain,
                            label = stringResource(R.string.DomainOptional),
                        )
                        Text(
                            text = stringResource(R.string.remote_advanced_domain_note),
                            fontSize = 9.5.sp,
                            color = secondary.copy(alpha = 0.8f),
                            modifier = Modifier.padding(horizontal = 2.dp),
                        )
                    }
                }
            }
        }
        Spacer(Modifier.height(11.dp))
        // 测试连接：结果直接显示在按钮下方
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .clip(RoundedCornerShape(14.dp))
                .background(ink.copy(alpha = 0.05f))
                .border(1.dp, ink.copy(alpha = 0.14f), RoundedCornerShape(14.dp))
                .clickable(enabled = !busy, onClick = onTest)
                .padding(vertical = 13.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.Center,
        ) {
            if (busy) {
                CircularProgressIndicator(
                    modifier = Modifier.size(14.dp),
                    strokeWidth = 2.dp,
                    color = Color(highlightOnGlassCard(palette)),
                )
                Spacer(Modifier.width(8.dp))
                Text(
                    text = stringResource(R.string.remote_test_connection) + "…",
                    fontSize = 12.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = secondary,
                )
            } else {
                Text(
                    text = stringResource(R.string.remote_test_connection),
                    fontSize = 12.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = ink.copy(alpha = 0.9f),
                )
            }
        }
        testResult?.let { result ->
            Spacer(Modifier.height(9.dp))
            val color = if (result.ok) Color(0xFF76E0AE) else Color(0xFFFF8B8B)
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(13.dp))
                    .background(color.copy(alpha = 0.09f))
                    .border(1.dp, color.copy(alpha = 0.20f), RoundedCornerShape(13.dp))
                    .padding(horizontal = 12.dp, vertical = 10.dp),
                horizontalArrangement = Arrangement.spacedBy(7.dp),
            ) {
                Text(
                    text = if (result.ok) "✓" else "!",
                    fontSize = 12.sp,
                    fontWeight = FontWeight.Bold,
                    color = color,
                )
                Text(
                    text = stringResource(
                        if (result.ok) R.string.remote_test_ok else R.string.remote_test_fail,
                        result.detail,
                    ),
                    fontSize = 10.5.sp,
                    color = color,
                    modifier = Modifier.weight(1f),
                )
            }
        }
    }
}

/** 步骤 3：选目录（WebDAV/SMB）—— 走全局文件浏览器弹层，这里只展示当前选择 */
@Composable
private fun WizardDirectoryStep(
    proto: ProtocolType,
    share: String,
    basePath: String,
    host: String,
    onBrowse: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val accent = Color(palette.accent)
    val isSmb = proto == ProtocolType.SMB
    // SMB: 共享内的相对路径（不含共享名）；WebDAV: 服务器绝对路径
    val picked = if (isSmb) {
        val p = SmbPath.normalize(basePath)
        if (p == SmbPath.ROOT) "" else p.replace('\\', '/')
    } else {
        basePath.trim()
    }
    val ready = if (isSmb) share.isNotBlank() || basePath.isNotBlank() else true
    val folderText = when {
        picked.isNotBlank() -> picked
        isSmb && share.isNotBlank() -> "/"
        else -> ""
    }

    Column {
        StepHead(
            kicker = stringResource(R.string.remote_step_directory),
            title = stringResource(R.string.remote_dir_title),
            desc = stringResource(if (isSmb) R.string.remote_dir_desc_smb else R.string.remote_dir_desc_dav),
        )
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .glassCard(palette = palette, corner = 22)
                .padding(14.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            if (isSmb) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        text = stringResource(R.string.remote_dir_share),
                        fontSize = 11.sp,
                        color = secondary,
                        modifier = Modifier.width(72.dp),
                    )
                    Text(
                        text = share.ifBlank { stringResource(R.string.remote_dir_not_picked) },
                        fontSize = 13.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = if (share.isBlank()) secondary.copy(alpha = 0.6f) else ink,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f),
                    )
                }
            }
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    text = stringResource(R.string.remote_dir_folder),
                    fontSize = 11.sp,
                    color = secondary,
                    modifier = Modifier.width(72.dp),
                )
                Text(
                    text = folderText.ifBlank { stringResource(R.string.remote_dir_not_picked) },
                    fontSize = 13.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = if (folderText.isBlank()) secondary.copy(alpha = 0.6f) else ink,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f),
                )
            }
            PillLabel(
                text = stringResource(R.string.remote_browse),
                onClick = onBrowse,
                filled = false,
            )
        }
        Spacer(Modifier.height(11.dp))
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(7.dp),
            modifier = Modifier.padding(horizontal = 3.dp),
        ) {
            Text(
                text = if (ready) "✓" else "i",
                fontSize = 11.sp,
                fontWeight = FontWeight.Bold,
                color = accent,
            )
            if (ready) {
                Text(
                    text = stringResource(R.string.remote_dir_will_use),
                    fontSize = 10.sp,
                    color = secondary,
                )
                Text(
                    text = buildString {
                        if (isSmb) {
                            append("smb://")
                            append(host.ifBlank { "host" })
                            if (share.isNotBlank()) append("/").append(share)
                            if (picked.isNotBlank()) append(picked)
                        } else {
                            append(picked.ifBlank { "/" })
                        }
                    },
                    fontSize = 10.5.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = ink,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier
                        .clip(RoundedCornerShape(7.dp))
                        .background(ink.copy(alpha = 0.08f))
                        .border(1.dp, ink.copy(alpha = 0.12f), RoundedCornerShape(7.dp))
                        .padding(horizontal = 7.dp, vertical = 3.dp),
                )
                Text(
                    text = stringResource(R.string.remote_dir_as_root),
                    fontSize = 10.sp,
                    color = secondary,
                )
            } else {
                Text(
                    text = stringResource(R.string.remote_dir_pick_first),
                    fontSize = 10.sp,
                    color = secondary,
                )
            }
        }
    }
}

/** 步骤 4：确认保存 —— 名称 + 配置预览 + 是否立即导入 + 只读保证 */
@Composable
private fun WizardReviewStep(
    proto: ProtocolType,
    isEdit: Boolean,
    name: String,
    onName: (String) -> Unit,
    serverAddress: String,
    account: String,
    extraLabel: String,
    extraValue: String,
    enabled: Boolean,
    onEnabled: (Boolean) -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val accent = Color(palette.accent)
    val tint = protocolTint(proto)
    Column {
        StepHead(
            kicker = stringResource(R.string.remote_step_review),
            title = stringResource(
                if (isEdit) R.string.remote_review_title_edit else R.string.remote_review_title,
            ),
            desc = stringResource(
                if (isEdit) R.string.remote_review_desc_edit else R.string.remote_review_desc,
            ),
        )
        GlassField(
            value = name,
            onValue = onName,
            label = stringResource(R.string.remote_conn_name),
        )
        Spacer(Modifier.height(12.dp))
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .glassCard(palette = palette, corner = 22)
                .padding(14.dp),
        ) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(11.dp)) {
                Box(
                    modifier = Modifier
                        .size(40.dp)
                        .clip(RoundedCornerShape(13.dp))
                        .background(tint.copy(alpha = 0.20f))
                        .border(1.dp, tint.copy(alpha = 0.30f), RoundedCornerShape(13.dp)),
                    contentAlignment = Alignment.Center,
                ) {
                    Icon(
                        painter = painterResource(protocolIcon(proto)),
                        contentDescription = null,
                        tint = tint,
                        modifier = Modifier.size(19.dp),
                    )
                }
                Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                    Text(
                        text = protocolLabel(proto),
                        fontSize = 13.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = ink,
                    )
                    Text(
                        // 媒体服务器（Navidrome / Emby / Jellyfin / Plex）没有「选目录」这一步，副标题用协议定位而不是「远端目录」
                        text = stringResource(R.string.remote_review_server) + " · " + stringResource(
                            if (proto.isMediaServer) protocolTaglineRes(proto) else R.string.remote_browse_title,
                        ),
                        fontSize = 10.sp,
                        color = secondary,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
            }
            Spacer(Modifier.height(10.dp))
            ReviewRow(stringResource(R.string.remote_review_server), serverAddress)
            ReviewRow(
                stringResource(R.string.remote_review_account),
                account.ifBlank { stringResource(R.string.remote_review_not_filled) },
            )
            ReviewRow(extraLabel, extraValue)
        }
        Spacer(Modifier.height(11.dp))
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .glassCard(palette = palette, corner = 18)
                .padding(horizontal = 14.dp, vertical = 10.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                Text(
                    text = stringResource(R.string.remote_review_enable),
                    fontSize = 11.5.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = ink,
                )
                Text(
                    text = stringResource(
                        if (enabled) R.string.remote_review_enable_on else R.string.remote_review_enable_off,
                    ),
                    fontSize = 9.5.sp,
                    color = secondary,
                )
            }
            Switch(
                checked = enabled,
                onCheckedChange = onEnabled,
                colors = SwitchDefaults.colors(
                    checkedThumbColor = Color.White,
                    checkedTrackColor = Color(palette.primary),
                    uncheckedThumbColor = Color.White.copy(alpha = 0.75f),
                    uncheckedTrackColor = Color.White.copy(alpha = 0.12f),
                ),
                modifier = Modifier.scale(0.8f),
            )
        }
        Spacer(Modifier.height(12.dp))
        Row(
            modifier = Modifier.padding(horizontal = 3.dp),
            horizontalArrangement = Arrangement.spacedBy(7.dp),
        ) {
            Icon(
                painter = painterResource(R.drawable.ic_info),
                contentDescription = null,
                tint = accent,
                modifier = Modifier.size(14.dp),
            )
            Text(
                text = stringResource(R.string.remote_review_assurance),
                fontSize = 9.8.sp,
                color = secondary,
                modifier = Modifier.weight(1f),
            )
        }
    }
}

@Composable
private fun ReviewRow(label: String, value: String) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .padding(top = 9.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.Top,
    ) {
        Text(text = label, fontSize = 10.5.sp, color = secondary)
        Text(
            text = value,
            fontSize = 10.5.sp,
            fontWeight = FontWeight.Medium,
            color = ink.copy(alpha = 0.85f),
            textAlign = TextAlign.End,
            modifier = Modifier.weight(1f).padding(start = 16.dp),
        )
    }
}

@Composable
private fun StepHead(kicker: String, title: String, desc: String) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val accent = Color(palette.accent)
    Column(modifier = Modifier.padding(start = 2.dp, end = 2.dp, top = 4.dp, bottom = 16.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Box(Modifier.width(16.dp).height(1.dp).background(accent.copy(alpha = 0.8f)))
            Text(
                text = kicker,
                fontSize = 9.5.sp,
                fontWeight = FontWeight.Bold,
                color = accent,
                letterSpacing = 1.2.sp,
            )
        }
        Spacer(Modifier.height(8.dp))
        Text(
            text = title,
            fontSize = 24.sp,
            lineHeight = 30.sp,
            fontWeight = FontWeight.Bold,
            color = ink,
        )
        Spacer(Modifier.height(8.dp))
        Text(
            text = desc,
            fontSize = 11.5.sp,
            lineHeight = 18.sp,
            color = secondary,
        )
    }
}

@Composable
private fun FieldErrorText(text: String) {
    Text(
        text = text,
        fontSize = 10.sp,
        color = Color(0xFFFF9C9C),
        modifier = Modifier.padding(start = 2.dp),
    )
}

// ───────────────────────── 导入进度页 ─────────────────────────

/** 保存并启用新连接后的进度页：读取曲库 → 导入歌曲 → 完成（或失败） */
@Composable
private fun RemoteDoneLayer(
    info: DoneInfo,
    busy: Boolean,
    progress: SyncProgress?,
    message: RemoteMessage?,
    onBackHome: () -> Unit,
    onAddMore: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val accent = Color(palette.accent)
    val tint = protocolTint(info.protocol)

    // 导入是保存后异步启动的：先记住「见过 busy」，避免开始前的一拍被当成已完成
    var started by remember { mutableStateOf(false) }
    LaunchedEffect(busy) { if (busy) started = true }
    var seenDone by remember { mutableIntStateOf(0) }
    var seenTotal by remember { mutableIntStateOf(0) }
    LaunchedEffect(progress) {
        progress?.let { if (!it.unknownTotal) { seenDone = it.done; seenTotal = it.total } }
    }
    val failed = message as? RemoteMessage.Failed
    val syncResult = message as? RemoteMessage.SyncResult
    val finished = syncResult != null || failed != null
    val phase = when {
        finished && !busy -> "done"
        !started -> "listing"
        busy && (progress == null || progress.unknownTotal) -> "listing"
        else -> "importing"
    }
    val working = phase != "done"

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 22.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Spacer(Modifier.height(24.dp))
        // 中心圆环：进行中转动，完成后打勾
        Box(modifier = Modifier.size(138.dp), contentAlignment = Alignment.Center) {
            Box(Modifier.size(138.dp).border(1.dp, accent.copy(alpha = 0.22f), CircleShape))
            Box(Modifier.size(114.dp).border(1.dp, accent.copy(alpha = 0.16f), CircleShape))
            Box(
                modifier = Modifier
                    .size(70.dp)
                    .clip(CircleShape)
                    .background(if (working) ink.copy(alpha = 0.10f) else accent.copy(alpha = 0.90f))
                    .border(
                        width = 1.dp,
                        color = if (working) ink.copy(alpha = 0.16f) else Color.Transparent,
                        shape = CircleShape,
                    ),
                contentAlignment = Alignment.Center,
            ) {
                if (working) {
                    CircularProgressIndicator(
                        modifier = Modifier.size(26.dp),
                        strokeWidth = 2.6.dp,
                        color = Color(highlightOnGlassCard(palette)),
                    )
                } else {
                    Text(
                        text = if (failed != null) "!" else "✓",
                        fontSize = 28.sp,
                        fontWeight = FontWeight.Bold,
                        color = Color(inkOn(palette.accent)),
                    )
                }
            }
        }
        Spacer(Modifier.height(11.dp))
        Text(
            text = when {
                phase == "listing" -> stringResource(R.string.remote_done_listing_title)
                phase == "importing" -> stringResource(R.string.remote_done_importing_title)
                failed != null -> stringResource(R.string.remote_done_failed_title)
                else -> stringResource(R.string.remote_done_success_title)
            },
            fontSize = 24.sp,
            fontWeight = FontWeight.Bold,
            color = ink,
            textAlign = TextAlign.Center,
        )
        Spacer(Modifier.height(8.dp))
        Text(
            text = when {
                phase == "listing" -> stringResource(R.string.remote_done_listing_sub, info.name)
                phase == "importing" -> stringResource(R.string.remote_done_importing_sub)
                failed != null -> failed.detail
                else -> stringResource(R.string.remote_done_success_sub, info.name)
            },
            fontSize = 12.sp,
            color = secondary,
            textAlign = TextAlign.Center,
            modifier = Modifier.padding(horizontal = 8.dp),
        )
        Spacer(Modifier.height(24.dp))

        // 连接信息 + 进度
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .glassCard(palette = palette, corner = 22)
                .padding(14.dp),
        ) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(11.dp)) {
                Box(
                    modifier = Modifier
                        .size(40.dp)
                        .clip(RoundedCornerShape(13.dp))
                        .background(tint.copy(alpha = 0.20f))
                        .border(1.dp, tint.copy(alpha = 0.30f), RoundedCornerShape(13.dp)),
                    contentAlignment = Alignment.Center,
                ) {
                    Icon(
                        painter = painterResource(protocolIcon(info.protocol)),
                        contentDescription = null,
                        tint = tint,
                        modifier = Modifier.size(19.dp),
                    )
                }
                Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                    Text(
                        text = info.name,
                        fontSize = 13.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = ink,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                    Text(
                        text = info.address,
                        fontSize = 10.sp,
                        color = secondary,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
            }
            Spacer(Modifier.height(13.dp))
            Box(Modifier.fillMaxWidth().height(1.dp).background(ink.copy(alpha = 0.07f)))
            Spacer(Modifier.height(12.dp))
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.SpaceBetween,
            ) {
                Text(
                    text = when (phase) {
                        "listing" -> stringResource(R.string.remote_sync_listing)
                        "importing" -> stringResource(R.string.remote_done_found)
                        else -> stringResource(R.string.remote_done_imported)
                    },
                    fontSize = 11.sp,
                    color = secondary,
                )
                Text(
                    text = when {
                        phase == "listing" -> "…"
                        phase == "importing" -> "$seenDone / $seenTotal"
                        else -> stringResource(R.string.remote_done_songs, syncResult?.scanned ?: seenTotal)
                    },
                    fontSize = 15.sp,
                    fontWeight = FontWeight.Bold,
                    color = ink,
                )
            }
            if (working) {
                Spacer(Modifier.height(10.dp))
                if (phase == "importing" && seenTotal > 0) {
                    LinearProgressIndicator(
                        progress = { seenDone.toFloat() / seenTotal },
                        modifier = Modifier.fillMaxWidth().height(4.dp).clip(RoundedCornerShape(99.dp)),
                        color = accent,
                        trackColor = ink.copy(alpha = 0.10f),
                    )
                } else {
                    LinearProgressIndicator(
                        modifier = Modifier.fillMaxWidth().height(4.dp).clip(RoundedCornerShape(99.dp)),
                        color = accent,
                        trackColor = ink.copy(alpha = 0.10f),
                    )
                }
            }
        }
        Spacer(Modifier.height(22.dp))

        if (!working) {
            Column(
                modifier = Modifier.fillMaxWidth(),
                verticalArrangement = Arrangement.spacedBy(6.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                PillLabel(
                    text = stringResource(R.string.remote_done_back),
                    onClick = onBackHome,
                    filled = true,
                    modifier = Modifier.fillMaxWidth(),
                )
                Text(
                    text = stringResource(R.string.remote_done_add_more),
                    fontSize = 12.sp,
                    fontWeight = FontWeight.Medium,
                    color = secondary,
                    modifier = Modifier
                        .clip(RoundedCornerShape(10.dp))
                        .clickable { onAddMore() }
                        .padding(horizontal = 14.dp, vertical = 10.dp),
                )
            }
        } else {
            Text(
                text = stringResource(R.string.remote_done_wait),
                fontSize = 10.sp,
                color = secondary.copy(alpha = 0.75f),
                textAlign = TextAlign.Center,
            )
        }
        Spacer(Modifier.height(30.dp))
    }
}

// ───────────────────────── 表单零件（向导共用） ─────────────────────────

/** 分区玻璃卡：与设置页 Section 同一套面（圆角 26 / textPrimary α.10 / 描边 α.16） */
@Composable
internal fun SectionCard(title: String, content: @Composable () -> Unit) {
    val palette = LocalCatClawPalette.current
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(bottom = 14.dp)
            .glassCard(palette = palette, corner = 26)
            .padding(16.dp),
    ) {
        Text(
            text = title,
            fontSize = 12.sp,
            fontWeight = FontWeight.Bold,
            letterSpacing = 2.sp,
            color = Color(palette.textSecondary),
        )
        Spacer(Modifier.height(10.dp))
        content()
    }
}

/** 胶囊按钮：filled = 主色实底（深字），否则描边玻璃底 */
@Composable
internal fun PillButton(label: String, filled: Boolean, enabled: Boolean = true, onClick: () -> Unit) {
    val palette = LocalCatClawPalette.current
    val alpha = if (enabled) 1f else 0.4f
    Text(
        text = label,
        fontSize = 13.sp,
        fontWeight = FontWeight.SemiBold,
        color = (if (filled) Color(inkOn(palette.primary)) else Color(palette.textSecondary)).copy(alpha = alpha),
        modifier = Modifier
            .clip(RoundedCornerShape(14.dp))
            .background(if (filled) Color(palette.primary).copy(alpha = alpha) else Color.Transparent)
            .then(
                if (filled) Modifier else Modifier.border(1.dp, Color(palette.textPrimary).copy(alpha = 0.16f * alpha), RoundedCornerShape(14.dp)),
            )
            .clickable(enabled = enabled, onClick = onClick)
            .padding(horizontal = 12.dp, vertical = 8.dp),
    )
}

/**
 * 玻璃输入框：与旧编辑器同一套配方（textPrimary α.06/.08 面、圆角 16、无下划线）。
 */
@Composable
internal fun GlassField(value: String, onValue: (String) -> Unit, label: String, modifier: Modifier = Modifier) {
    val palette = LocalCatClawPalette.current
    TextField(
        value = value,
        onValueChange = onValue,
        label = { Text(label, color = Color(palette.textSecondary), fontSize = 13.sp) },
        singleLine = true,
        colors = TextFieldDefaults.colors(
            focusedContainerColor = Color(palette.textPrimary).copy(alpha = 0.08f),
            unfocusedContainerColor = Color(palette.textPrimary).copy(alpha = 0.06f),
            focusedIndicatorColor = Color.Transparent,
            unfocusedIndicatorColor = Color.Transparent,
            focusedTextColor = Color(palette.textPrimary),
            unfocusedTextColor = Color(palette.textPrimary),
            cursorColor = Color(palette.primary),
        ),
        shape = RoundedCornerShape(16.dp),
        modifier = modifier.fillMaxWidth(),
    )
}

/** 密码输入框：带「显示 / 隐藏」小开关（表单里默认遮住） */
@Composable
private fun GlassSecretField(
    value: String,
    onValue: (String) -> Unit,
    label: String,
    visible: Boolean,
    onToggleVisible: () -> Unit,
    modifier: Modifier = Modifier,
) {
    val palette = LocalCatClawPalette.current
    TextField(
        value = value,
        onValueChange = onValue,
        label = { Text(label, color = Color(palette.textSecondary), fontSize = 13.sp) },
        singleLine = true,
        visualTransformation = if (visible) VisualTransformation.None else PasswordVisualTransformation(),
        trailingIcon = {
            Text(
                text = stringResource(if (visible) R.string.remote_pass_hide else R.string.remote_pass_show),
                fontSize = 11.sp,
                fontWeight = FontWeight.Medium,
                color = Color(palette.textSecondary),
                modifier = Modifier
                    .clip(RoundedCornerShape(8.dp))
                    .clickable { onToggleVisible() }
                    .padding(horizontal = 6.dp, vertical = 6.dp),
            )
        },
        colors = TextFieldDefaults.colors(
            focusedContainerColor = Color(palette.textPrimary).copy(alpha = 0.08f),
            unfocusedContainerColor = Color(palette.textPrimary).copy(alpha = 0.06f),
            focusedIndicatorColor = Color.Transparent,
            unfocusedIndicatorColor = Color.Transparent,
            focusedTextColor = Color(palette.textPrimary),
            unfocusedTextColor = Color(palette.textPrimary),
            cursorColor = Color(palette.primary),
        ),
        shape = RoundedCornerShape(16.dp),
        modifier = modifier.fillMaxWidth(),
    )
}
