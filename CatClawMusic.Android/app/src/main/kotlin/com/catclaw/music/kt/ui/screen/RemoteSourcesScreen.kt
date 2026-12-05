package com.catclaw.music.kt.ui.screen

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.material3.TextField
import androidx.compose.material3.TextFieldDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.music.kt.R
import com.catclaw.music.kt.ui.components.SecondaryLayer
import com.catclaw.music.kt.ui.components.SecondaryPageStack
import com.catclaw.music.kt.ui.components.rememberLastNonNull
import com.catclaw.music.kt.ui.player.CoverTile
import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.core.model.ProtocolType
import com.catclaw.music.kt.core.model.SongDetailFormat
import com.catclaw.music.kt.data.db.toSong
import com.catclaw.music.kt.data.download.DownloadState
import com.catclaw.music.kt.ui.remote.RemoteMessage
import com.catclaw.music.kt.ui.remote.RemoteViewModel
import androidx.activity.compose.BackHandler
import com.catclaw.music.kt.data.remote.RemoteFile
import com.catclaw.music.kt.ui.theme.PillLabel
import com.catclaw.music.kt.ui.theme.GlassSwitch
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.BackTile
import com.catclaw.music.kt.ui.theme.GlassChip
import com.catclaw.music.kt.ui.theme.catClawBackground
import com.catclaw.music.kt.ui.theme.inkOn
import com.catclaw.music.kt.ui.theme.EmptyState
import com.catclaw.music.kt.ui.theme.glassCard
import com.catclaw.music.kt.ui.theme.highlightOnGlassCard
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.ui.draw.scale
import com.catclaw.music.kt.core.smb.SmbPath

/** 远程音源页 —— 内容不变，外观对齐本 App 的玻璃卡语言（Hero 头 + 分区玻璃卡 + 胶囊按钮） */
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun RemoteSourcesScreen(onBack: () -> Unit, viewModel: RemoteViewModel = hiltViewModel()) {
    val palette = LocalCatClawPalette.current
    val profiles by viewModel.profiles.collectAsStateWithLifecycle()
    val songs by viewModel.remoteSongs.collectAsStateWithLifecycle()
    val busy by viewModel.busy.collectAsStateWithLifecycle()
    val message by viewModel.message.collectAsStateWithLifecycle()
    val downloadTasks by viewModel.downloadTasks.collectAsStateWithLifecycle()
    val cachedIds by viewModel.cachedSongIds.collectAsStateWithLifecycle()
    val progress by viewModel.progress.collectAsStateWithLifecycle()

    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)

    /** 等确认的补全目标：只在对话框期间有值，按完就清空 */
    var backfillTarget by remember { mutableStateOf<ConnectionProfile?>(null) }
    var confirmBackfillAll by remember { mutableStateOf(false) }

    var name by rememberSaveable { mutableStateOf("") }
    var host by rememberSaveable { mutableStateOf("") }
    var port by rememberSaveable { mutableStateOf("4535") }
    var user by rememberSaveable { mutableStateOf("") }
    var pass by rememberSaveable { mutableStateOf("") }
    var protocol by rememberSaveable { mutableStateOf(ProtocolType.Navidrome.name) }
    var share by rememberSaveable { mutableStateOf("") }
    var domain by rememberSaveable { mutableStateOf("") }
    var basePath by rememberSaveable { mutableStateOf("") }
    var useHttps by rememberSaveable { mutableStateOf(false) }
    var apiVersion by rememberSaveable { mutableStateOf("") }
    // 正在改哪一条（null = 新增）。只活在内存里：ConnectionProfile 不是 Saveable，
    // 进程被杀后表单字段还在但会退回"新增"档——那正是安全的方向（不会把 id 弄丢去覆盖另一条）
    var editing by remember { mutableStateOf<ConnectionProfile?>(null) }
    // 新增/编辑走独立页面（不再把表单堆在列表页底部）
    var editorOpen by remember { mutableStateOf(false) }

    /**
     * 表单当前这份 → 连接配置。「保存」与「浏览目录」共用同一个构造口：
     * 抄两份的话早晚会一份带 basePath、另一份不带，而 basePath 正是浏览要写进去的那格。
     */
    fun buildDraft(): ConnectionProfile {
        val chosen = ProtocolType.valueOf(protocol)
        return (editing ?: ConnectionProfile(name = "")).copy(
            name = name.ifBlank { host },
            host = host.trim(),
            port = port.trim().toIntOrNull() ?: if (chosen == ProtocolType.SMB) 445 else 4535,
            userName = user.trim(),
            password = pass,
            protocol = chosen,
            shareName = share.trim().ifEmpty { null },
            domainName = domain.trim().ifEmpty { null },
            basePath = basePath.trim(),
            // SMB 没有 http/https 这一说：给它写 useHttps 只是存一格永远没人读的值
            useHttps = useHttps && chosen != ProtocolType.SMB,
            // 留空交给 DAO 的默认值，别在这里重复写死同一个字面量
            apiVersion = apiVersion.trim().ifEmpty { "1.16.1" },
        )
    }

    val browse by viewModel.browse.collectAsStateWithLifecycle()
    // 目录浏览器是整屏层：它画了自己的返回块，系统返回键要退这一层，不是弹掉整页
    BackHandler(enabled = browse != null) { viewModel.closeWebDavBrowser() }

    // 整页二级页统一用推入（方案 A）：
    //   ① 新增 / 编辑连接（本地 editorOpen）
    //   ② 目录浏览器（VM 的 browse；从①里的「浏览」按钮打开，所以要压在①之上）
    // 退场动画期间 visible 已为 false、状态也可能已被清空，层内容用 rememberLastNonNull 留住最后一次非空值。
    val shownBrowse = rememberLastNonNull(browse)
    val shownEditing = rememberLastNonNull(editing)
    // 推入层共用的整页底：不铺同款背景会透出下面被压暗的连接 / 编辑页；
    // 同时挡一层命中测试 —— 子页没铺满的空白处点击不该落到下层按钮上。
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
    val browserLayer: @Composable () -> Unit = {
        shownBrowse?.let { panel ->
            Box(Modifier.fillMaxSize()) {
                layerBackdrop()
                // 按协议分派：WebDAV 走 URL 前缀探测那套，SMB 走共享内相对路径。
                // 两者路径语义不同（"/Music" vs "\专辑"），不能合成一个函数。
                val isSmb = protocol == ProtocolType.SMB.name
                fun go(path: String) {
                    if (isSmb) viewModel.browseSmb(buildDraft(), path) else viewModel.browseWebDav(buildDraft(), path)
                }
                RemoteBrowserPanel(
                    panel = panel,
                    onEnter = { file ->
                        if (isSmb && panel.pickingShare) {
                            // 点的是共享名（`\\name`）：填回表单并进入该共享根目录
                            val shareName = file.path.trimStart('\\')
                            share = shareName
                            viewModel.pickSmbShare(buildDraft().copy(shareName = shareName), shareName)
                        } else {
                            go(file.path)
                        }
                    },
                    // 上一级：SMB 用反斜杠层级，WebDAV 用 URL 层级 —— 两套分隔符不能混用
                    // SMB 在共享根目录（`\`）时"上一层"就是**共享列表**（清空共享名重新枚举），
                    // 而不是原地不动：用户进去发现不是这个共享时，必须能退回去换一个。
                    onUp = {
                        if (isSmb) {
                            if (SmbPath.isRoot(panel.path)) {
                                // 回共享列表：显式清空共享名再传下去。
                                // 不能只改 state 再调 buildDraft() —— 那依赖 Compose 状态更新的时序，
                                // 真机上就出现过"点了没反应"（拿到的还是旧共享名，于是又进同一个共享）。
                                share = ""
                                val draft = buildDraft().copy(shareName = null)
                                viewModel.browseSmb(draft, SmbPath.ROOT)
                            } else {
                                go(SmbPath.parent(panel.path))
                            }
                        } else {
                            go(panel.path.trimEnd('/').substringBeforeLast('/', ""))
                        }
                    },
                    onPick = {
                        // 选的是**人现在站的这一层**，不是某个子目录：走进去看到里面全是歌，
                        // 再说"就要这个"，确认的语义才跟着动作。
                        // SMB 写进 BasePath 的是共享内相对路径（\专辑），导入时直接吃。
                        basePath = if (isSmb) {
                            SmbPath.normalize(panel.path)
                        } else {
                            panel.path.trimEnd('/').ifEmpty { "/" }
                        }
                        viewModel.closeWebDavBrowser()
                    },
                    onClose = { viewModel.closeWebDavBrowser() },
                    smb = isSmb,
                )
            }
        }
    }

    SecondaryPageStack(
            // 全面屏：背景铺满整屏，内容让出状态栏
            contentInsetTop = true,
        layers = listOf(
            // ── 新增 / 编辑：独立整页（表单不再堆在列表页底部）
            SecondaryLayer("remote-editor", visible = editorOpen) {
                Box(Modifier.fillMaxSize()) {
                    layerBackdrop()
                    val editingProfile = shownEditing
                    Column(
                        modifier = Modifier
                            .fillMaxSize()
                            .statusBarsPadding()
                            .verticalScroll(rememberScrollState())
                            .padding(horizontal = 20.dp),
                    ) {
                        Spacer(Modifier.height(14.dp))
                        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                            BackTile(onBack = { editorOpen = false }, description = stringResource(R.string.GoBack))
                            Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                                Text(
                                    text = if (editingProfile == null) {
                                        stringResource(R.string.remote_add_server)
                                    } else {
                                        stringResource(R.string.remote_edit_server, editingProfile.name)
                                    },
                                    fontSize = 22.sp,
                                    fontWeight = FontWeight.Bold,
                                    color = primary,
                                )
                                Text(
                                    text = stringResource(R.string.remote_editor_sub),
                                    fontSize = 12.sp,
                                    color = secondary,
                                )
                            }
                        }
                        Spacer(Modifier.height(14.dp))

                        SectionCard(title = stringResource(R.string.remote_editor_section)) {
                            GlassField(value = name, onValue = { name = it }, label = stringResource(R.string.Name))
                            Spacer(Modifier.height(8.dp))
                            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                GlassField(value = host, onValue = { host = it }, label = stringResource(R.string.HostAddress), modifier = Modifier.weight(1.6f))
                                GlassField(value = port, onValue = { port = it }, label = stringResource(R.string.Port), modifier = Modifier.weight(1f))
                            }
                            Spacer(Modifier.height(8.dp))
                            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                GlassField(value = user, onValue = { user = it }, label = stringResource(R.string.Username), modifier = Modifier.weight(1f))
                                GlassField(value = pass, onValue = { pass = it }, label = stringResource(R.string.Password), modifier = Modifier.weight(1f))
                            }
                            Spacer(Modifier.height(10.dp))
                            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                ProtocolType.entries.forEach { option ->
                                    GlassChip(label = option.name, selected = option.name == protocol, onClick = { protocol = option.name })
                                }
                            }
                            // 协议这一格决定 origin 的 scheme，而 origin 是每条请求的前缀——没有这开关时
                            // 用户只能存进一条 http 的连接，对端只上 TLS 就连不上（字段一直在，只是没人能填）
                            if (protocol != ProtocolType.SMB.name) {
                                Spacer(Modifier.height(6.dp))
                                GlassSwitch(
                                    label = stringResource(R.string.remote_use_https),
                                    subtitle = stringResource(R.string.remote_use_https_sub),
                                    checked = useHttps,
                                    onChange = { useHttps = it },
                                )
                            }
                            if (protocol == ProtocolType.Navidrome.name) {
                                Spacer(Modifier.height(8.dp))
                                GlassField(
                                    value = apiVersion,
                                    onValue = { apiVersion = it },
                                    label = stringResource(R.string.remote_api_version),
                                )
                            }
                            if (protocol == ProtocolType.SMB.name) {
                                Spacer(Modifier.height(8.dp))
                                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                    GlassField(value = share, onValue = { share = it }, label = stringResource(R.string.SmbShareName), modifier = Modifier.weight(1f))
                                    GlassField(value = domain, onValue = { domain = it }, label = stringResource(R.string.SmbDomain), modifier = Modifier.weight(1f))
                                }
                            }
                            // WebDAV 与 SMB 都有"目录"这个概念，都该能点选。
                            // （Navidrome 不给 —— Subsonic 给的是曲库不是路径树，摆出来就是填了没用的格子。
                            //   MAUI 那边这一行是 `IsNavidromeForm` 取反，同样是这两档。）
                            if (protocol == ProtocolType.WebDAV.name || protocol == ProtocolType.SMB.name) {
                                Spacer(Modifier.height(8.dp))
                                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                                    GlassField(
                                        value = basePath,
                                        onValue = { basePath = it },
                                        label = stringResource(R.string.remote_base_path),
                                        modifier = Modifier.weight(1f),
                                    )
                                    PillLabel(
                                        text = stringResource(R.string.remote_browse),
                                        onClick = {
                                            if (protocol == ProtocolType.SMB.name) {
                                                viewModel.browseSmb(buildDraft(), basePath)
                                            } else {
                                                viewModel.browseWebDav(buildDraft(), basePath.ifBlank { "/" })
                                            }
                                        },
                                        filled = false,
                                    )
                                }
                            }
                            Spacer(Modifier.height(12.dp))
                            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                PillButton(label = stringResource(R.string.Save), filled = true) {
                                    // 从正在改的那条出发 copy：id / apiVersion / serverType / useHttps 都不在这个表单里，
                                    // 重新 new 一个会把它们悄悄抹回默认值
                                    viewModel.save(buildDraft())
                                    editing = null
                                    editorOpen = false
                                    name = ""
                                    host = ""
                                    user = ""
                                    pass = ""
                                    share = ""
                                    domain = ""
                                    basePath = ""
                                    useHttps = false
                                    apiVersion = ""
                                    port = "4535"
                                }
                                PillButton(label = stringResource(R.string.remote_cancel_edit), filled = false) {
                                    editorOpen = false
                                    editing = null
                                    name = ""
                                    host = ""
                                    user = ""
                                    pass = ""
                                    share = ""
                                    domain = ""
                                    basePath = ""
                                    useHttps = false
                                    apiVersion = ""
                                    port = "4535"
                                }
                            }
                        }

                        Spacer(Modifier.height(30.dp))
                    }
                }
            },
            SecondaryLayer("remote-browser", visible = browse != null, content = browserLayer),
        ),
        base = {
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
                        Text(text = stringResource(R.string.RemoteMusic), fontSize = 22.sp, fontWeight = FontWeight.Bold, color = primary)
                        Text(text = stringResource(R.string.RemoteMusicSubtitle), fontSize = 12.sp, color = secondary)
                    }
                }
                Spacer(Modifier.height(14.dp))

                message?.let {
                    Text(
                        text = when (it) {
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
                        },
                        fontSize = 12.sp,
                        color = Color(palette.textPrimary),
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(14.dp))
                            .background(Color(palette.primary).copy(alpha = 0.14f))
                            .padding(horizontal = 12.dp, vertical = 8.dp),
                    )
                    Spacer(Modifier.height(10.dp))
                }

                progress?.let { p ->
                    // 导入进度面板。total 为 0 是"目录还没列完"，不是"一共 0 首"。
                    //
                    // 现在导入由开关触发、且没有独立的导入按钮了，所以必须让"正在导入"这件事
                    // 有明确的视觉反馈 —— 否则用户拨了开关看到界面没变化，会以为没生效。
                    Column(
                        modifier = Modifier
                            .fillMaxWidth()
                            .padding(bottom = 10.dp)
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
                                // 目录还没列完时是不定长转圈；列完之后它继续转，只是旁边多了分母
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

                // 补全是一次「逐首下载远程文件头」的长任务，MAUI 那边也是先问一句再动手
                backfillTarget?.let { target ->
                    AlertDialog(
                        onDismissRequest = { backfillTarget = null },
                        containerColor = Color(palette.backgroundStops.last().argb),
                        title = { Text(stringResource(R.string.remote_backfill)) },
                        text = {
                            Text(
                                "${target.name} · ${stringResource(R.string.remote_backfill_desc)}",
                                color = Color(palette.textPrimary),
                            )
                        },
                        confirmButton = {
                            PillLabel(
                                text = stringResource(R.string.remote_backfill_start),
                                onClick = {
                                    backfillTarget = null
                                    viewModel.backfillMetadata(target)
                                },
                            )
                        },
                        dismissButton = {
                            PillLabel(text = stringResource(R.string.Cancel), onClick = { backfillTarget = null }, filled = false)
                        },
                    )
                }

                // 离线缓存：MAUI 有「已缓存 N 首 + 清理」，原生此前漏掉
                SectionCard(title = stringResource(R.string.remote_cache_title)) {
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        Box(
                            modifier = Modifier
                                .size(40.dp)
                                .clip(RoundedCornerShape(12.dp))
                                .background(Color(palette.primary).copy(alpha = 0.18f)),
                            contentAlignment = Alignment.Center,
                        ) {
                            Text(
                                text = cachedIds.size.toString(),
                                fontSize = 13.sp,
                                fontWeight = FontWeight.Bold,
                                color = Color(highlightOnGlassCard(palette)),
                            )
                        }
                        Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                            Text(
                                text = stringResource(R.string.remote_cache_count, cachedIds.size),
                                fontSize = 13.5.sp,
                                fontWeight = FontWeight.SemiBold,
                                color = primary,
                            )
                            Text(
                                text = stringResource(R.string.remote_cache_desc),
                                fontSize = 11.sp,
                                color = secondary,
                            )
                        }
                        PillButton(
                            label = stringResource(R.string.remote_cache_clear),
                            filled = false,
                            enabled = cachedIds.isNotEmpty() && !busy,
                        ) { viewModel.clearCache() }
                    }
                }
                Spacer(Modifier.height(12.dp))

                SectionCard(title = stringResource(R.string.ConfiguredConnections)) {
                    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {
                        PillButton(
                            label = stringResource(R.string.remote_new_connection),
                            filled = true,
                        ) {
                            editing = null
                            name = ""
                            host = ""
                            port = "4535"
                            user = ""
                            pass = ""
                            protocol = ProtocolType.Navidrome.name
                            share = ""
                            domain = ""
                            basePath = ""
                            useHttps = false
                            apiVersion = ""
                            editorOpen = true
                        }
                    }
                    Spacer(Modifier.height(6.dp))
                    if (profiles.isEmpty()) {
                        EmptyState(hint = stringResource(R.string.NoConnectionsHint), iconRes = R.drawable.ic_library)
                    }
                    profiles.forEachIndexed { index, profile ->
                        if (index > 0) {
                            Box(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .padding(vertical = 12.dp)
                                    .height(1.dp)
                                    .background(Color.White.copy(alpha = 0.06f)),
                            )
                        }
                        Column(modifier = Modifier.fillMaxWidth().padding(vertical = 4.dp)) {
                            Row(
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(12.dp),
                            ) {
                                // 徽章按协议着色：一眼分清这台是 Navidrome 还是 WebDAV/SMB
                                val (badgeText, badgeTint) = when (profile.protocol) {
                                    ProtocolType.Navidrome -> "NDR" to Color(0xFFB79BFF)
                                    ProtocolType.WebDAV -> "DAV" to Color(0xFF7FE3D4)
                                    else -> "SMB" to Color(0xFFFFB37F)
                                }
                                Box(
                                    modifier = Modifier
                                        .size(44.dp)
                                        .clip(RoundedCornerShape(14.dp))
                                        .background(badgeTint.copy(alpha = 0.20f)),
                                    contentAlignment = Alignment.Center,
                                ) {
                                    Text(
                                        text = badgeText,
                                        fontSize = 10.sp,
                                        fontWeight = FontWeight.Bold,
                                        letterSpacing = 0.6.sp,
                                        color = badgeTint.copy(alpha = 0.95f),
                                    )
                                }
                                Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                                    Text(
                                        text = profile.name,
                                        fontSize = 14.5.sp,
                                        fontWeight = FontWeight.SemiBold,
                                        color = primary,
                                        maxLines = 1,
                                        overflow = TextOverflow.Ellipsis,
                                    )
                                    Text(
                                        text = profile.origin,
                                        fontSize = 10.5.sp,
                                        color = secondary,
                                        maxLines = 1,
                                        overflow = TextOverflow.Ellipsis,
                                    )
                                }
                                // 启用开关：停用后这条连接的歌不再进音乐库（收藏/歌单/统计保留）。
                                // 放在编辑/删除左边 —— 它是最常拨的一个，又不该挤压右侧图标。
                                Switch(
                                    checked = profile.isEnabled,
                                    onCheckedChange = { viewModel.setEnabled(profile, it) },
                                    colors = SwitchDefaults.colors(
                                        checkedThumbColor = Color.White,
                                        checkedTrackColor = Color(palette.primary),
                                        uncheckedThumbColor = Color.White.copy(alpha = 0.75f),
                                        uncheckedTrackColor = Color.White.copy(alpha = 0.12f),
                                    ),
                                    modifier = Modifier.scale(0.8f),
                                )
                                // 编辑 / 删除收成图标：一行五个文字按钮会把「删除」挤成竖排
                                IconAction(iconRes = R.drawable.ic_edit) {
                                    editing = profile
                                    editorOpen = true
                                    name = profile.name
                                    host = profile.host
                                    port = profile.port.toString()
                                    user = profile.userName
                                    pass = profile.password
                                    protocol = profile.protocol.name
                                    share = profile.shareName.orEmpty()
                                    domain = profile.domainName.orEmpty()
                                    basePath = profile.basePath
                                    useHttps = profile.useHttps
                                    apiVersion = profile.apiVersion
                                }
                                IconAction(iconRes = R.drawable.ic_close, danger = true) {
                                    viewModel.delete(profile.id)
                                }
                            }
                            Spacer(Modifier.height(10.dp))
                            FlowRow(
                                modifier = Modifier.fillMaxWidth(),
                                horizontalArrangement = Arrangement.spacedBy(8.dp),
                                verticalArrangement = Arrangement.spacedBy(8.dp),
                            ) {
                                PillButton(label = stringResource(R.string.Test), filled = false) { viewModel.test(profile) }
                                // 没有「导入曲库」按钮：打开开关即导入。配好一条连接就该看到歌进来，
                                // 再要用户去找第二颗按钮，是把一件事拆成了两件。
                                // 只有 WebDAV/SMB 需要补：Subsonic 的清单本来就带这些列，摆出来就是假控件
                                if (profile.protocol != ProtocolType.Navidrome) {
                                    PillButton(
                                        label = stringResource(R.string.remote_backfill),
                                        filled = false,
                                        enabled = !busy,
                                    ) { backfillTarget = profile }
                                }
                            }
                        }
                    }
                }

                // MAUI 的「补全元数据」是一次把 WebDAV/SMB 连接全跑一遍；逐条按钮解决不了
                // "换过一次 NAS、旧库里几千首全是 0:00"，因为用户不知道哪几条有欠账
                val backfillable = profiles.filter { it.protocol != ProtocolType.Navidrome }
                if (backfillable.isNotEmpty()) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(10.dp),
                    ) {
                        Text(
                            text = stringResource(R.string.remote_backfill_all_hint, backfillable.size),
                            fontSize = 12.sp,
                            color = secondary,
                            modifier = Modifier.weight(1f),
                        )
                        PillButton(
                            label = stringResource(R.string.remote_backfill_all),
                            filled = false,
                            enabled = !busy,
                        ) { confirmBackfillAll = true }
                    }
                    Spacer(Modifier.height(12.dp))

                    // 封面单独一颗：判据与元数据不同（看 CoverArtPath 空），跑的也是另一轮。
                    // 自动触发已经覆盖"播到哪首补到哪首"，这颗是"我现在就想让整个库都有封面"。
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(10.dp),
                    ) {
                        Text(
                            text = stringResource(R.string.remote_cover_hint),
                            fontSize = 12.sp,
                            color = secondary,
                            modifier = Modifier.weight(1f),
                        )
                        PillButton(
                            label = stringResource(R.string.remote_cover_fill),
                            filled = false,
                            enabled = !busy,
                        ) { viewModel.backfillCovers() }
                    }
                    Spacer(Modifier.height(12.dp))
                }

                if (confirmBackfillAll) {
                    AlertDialog(
                        onDismissRequest = { confirmBackfillAll = false },
                        containerColor = Color(palette.backgroundStops.last().argb),
                        title = { Text(stringResource(R.string.remote_backfill)) },
                        text = { Text(stringResource(R.string.remote_backfill_desc), color = Color(palette.textPrimary)) },
                        confirmButton = {
                            PillLabel(
                                text = stringResource(R.string.remote_backfill_start),
                                onClick = {
                                    confirmBackfillAll = false
                                    viewModel.backfillAll()
                                },
                            )
                        },
                        dismissButton = {
                            PillLabel(text = stringResource(R.string.Cancel), onClick = { confirmBackfillAll = false }, filled = false)
                        },
                    )
                }



                Spacer(Modifier.height(24.dp))
            }
        },
    )
}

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
private fun IconAction(
    @androidx.annotation.DrawableRes iconRes: Int,
    danger: Boolean = false,
    onClick: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val tint = if (danger) Color(0xFFFF6B6B) else Color(palette.textSecondary)
    Box(
        modifier = Modifier
            .size(34.dp)
            .clip(RoundedCornerShape(11.dp))
            .background(
                if (danger) Color(0xFFFF6B6B).copy(alpha = 0.10f)
                else Color(palette.textPrimary).copy(alpha = 0.06f),
            )
            .clickable(onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        androidx.compose.material3.Icon(
            painter = painterResource(iconRes),
            contentDescription = null,
            tint = tint,
            modifier = Modifier.size(15.dp),
        )
    }
}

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
 * WebDAV 目录浏览器 —— 整屏层：自己的返回块 + 当前路径 + 子目录 + 「用这个目录」。
 *
 * 存在的理由：BasePath 打错一个字符，连接测试照样能过（它会自动试空前缀与 /dav），
 * 导库却是 0 首 —— 一个"看起来连上了"的空结果最难查。
 */
@Composable
internal fun RemoteBrowserPanel(
    panel: RemoteViewModel.RemoteBrowser,
    onEnter: (RemoteFile) -> Unit,
    onUp: () -> Unit,
    onPick: () -> Unit,
    onClose: () -> Unit,
    /**
     * 是不是 SMB。只影响两处：根目录的判据与分隔符。
     * 两种协议的路径语义不同，合成一套判断会在边界上错（`\` 不是 `/` 的子串）。
     */
    smb: Boolean = false,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val here = if (smb) SmbPath.normalize(panel.path) else panel.path.trimEnd('/')

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 16.dp),
    ) {
        Spacer(Modifier.height(14.dp))
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            BackTile(onBack = onClose, description = stringResource(R.string.GoBack))
            Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                Text(
                    text = stringResource(
                        if (panel.pickingShare) R.string.remote_pick_share else R.string.remote_browse_title,
                    ),
                    fontSize = 22.sp,
                    fontWeight = FontWeight.Bold,
                    color = primary,
                )
                Text(
                    text = if (panel.pickingShare) {
                        stringResource(R.string.remote_pick_share_hint)
                    } else {
                        panel.path.ifEmpty { "/" }
                    },
                    fontSize = 12.sp,
                    color = secondary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            // 选共享阶段没有"上一层"（那已经是最外层）。
            // SMB 在共享根目录时它退到共享列表（不是原地不动），所以也要显示；
            // WebDAV 的根目录没有更上层，隐藏。
            val showUp = !panel.pickingShare &&
                (smb || !(here.isEmpty() || here == "/"))
            if (showUp) {
                PillLabel(text = stringResource(R.string.remote_browse_up), onClick = onUp, filled = false)
            }
        }
        Spacer(Modifier.height(12.dp))

        when {
            panel.busy -> Text(stringResource(R.string.remote_browse_loading), fontSize = 13.sp, color = secondary)
            panel.error != null -> Text(
                text = stringResource(R.string.remote_browse_failed, panel.error.orEmpty()),
                fontSize = 13.sp,
                color = secondary,
            )

            panel.dirs.isEmpty() -> EmptyState(
                // 「空目录」和「只有文件、没有子目录」要分开说：
                // NAS 的 music 共享常常根目录平铺上千首歌，一个子目录都没有。
                // 只说"没有子目录"会让人以为列目录失败了，而这时用户要选的正是当前这层。
                hint = if (panel.fileCount > 0) {
                    stringResource(R.string.remote_browse_files_only, panel.fileCount)
                } else {
                    stringResource(R.string.remote_browse_none)
                },
                iconRes = R.drawable.ic_library,
                modifier = Modifier.padding(top = 24.dp),
            )

            else -> panel.dirs.forEach { dir ->
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(vertical = 5.dp)
                        .clip(RoundedCornerShape(18.dp))
                        .clickable { onEnter(dir) }
                        .padding(horizontal = 12.dp, vertical = 12.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    Box(
                        modifier = Modifier
                            .size(38.dp)
                            .clip(RoundedCornerShape(12.dp))
                            .background(Color(palette.primary).copy(alpha = 0.22f)),
                        contentAlignment = Alignment.Center,
                    ) {
                        Text(
                            text = dir.name.take(1),
                            fontSize = 14.sp,
                            fontWeight = FontWeight.Bold,
                            color = primary,
                        )
                    }
                    Text(
                        text = dir.name,
                        fontSize = 15.sp,
                        color = primary,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f),
                    )
                    Icon(
                        painter = painterResource(R.drawable.ic_arrow_forward),
                        contentDescription = null,
                        tint = secondary,
                        modifier = Modifier.size(16.dp),
                    )
                }
            }
        }
        Spacer(Modifier.height(14.dp))
        // 确认按钮排在最后：上面那串列表是"走进去看看"，这一颗才是"就定在这层"。
        // 选共享阶段不显示 —— 那时还没进任何共享，没有"这层目录"可定。
        if (!panel.pickingShare) {
            PillLabel(text = stringResource(R.string.remote_browse_pick), onClick = onPick, filled = true)
        }
        Spacer(Modifier.height(120.dp))
    }
}

/** 玻璃输入框：透明容器、无下划线，标签与光标走调色板 */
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
