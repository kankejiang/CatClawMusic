package com.catclaw.music.kt.ui.screen

import android.widget.Toast
import androidx.activity.compose.BackHandler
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
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.data.db.sync.SyncPairEntity
import com.catclaw.music.kt.data.db.sync.SyncReleasedFileEntity
import com.catclaw.music.kt.data.sync.SyncConflict
import com.catclaw.music.kt.data.sync.SyncConflictChoice
import com.catclaw.music.kt.data.sync.SyncDeletePolicy
import com.catclaw.music.kt.data.sync.SyncDirection
import com.catclaw.music.kt.data.sync.SyncLayout
import com.catclaw.music.kt.data.sync.SyncPhase
import com.catclaw.music.kt.data.sync.SyncProgress
import com.catclaw.music.kt.data.sync.isLibrarySource
import com.catclaw.music.kt.data.sync.joinRemotePath
import com.catclaw.music.kt.data.sync.rootDisplayName
import com.catclaw.music.kt.data.sync.rootPaths
import com.catclaw.music.kt.data.sync.uniqueSubfolderNames
import com.catclaw.music.kt.data.sync.withRootPaths
import com.catclaw.music.kt.ui.components.FileBrowserDialog
import com.catclaw.music.kt.ui.components.FileBrowserEntry
import com.catclaw.music.kt.ui.components.LocalFileBrowser
import com.catclaw.music.kt.ui.theme.GlassChip
import com.catclaw.music.kt.ui.theme.GlassSwitch
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.glassCard
import com.catclaw.music.kt.ui.theme.highlightOnGlassCard
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/**
 * 「同步方案」引导式设置。
 *
 * 与旧的一页式同步对编辑器不同：先选目的（备份 / 下载 / 双向预告），再按
 * 5 步配好内容、规则、自动同步与确认。设计原则是「安全默认退出自动流程」：
 * 自动同步不删除 NAS、首次只合并、释放空间保留云端索引、删除方案不删任何文件。
 */
@Composable
fun NetworkSyncScreen(
    onBack: () -> Unit,
    onOpenRemote: () -> Unit = {},
    viewModel: NetworkSyncViewModel = hiltViewModel(),
) {
    SyncPlanScreen(onBack = onBack, onOpenRemote = onOpenRemote, viewModel = viewModel)
}

@Composable
fun SyncPlanScreen(
    onBack: () -> Unit,
    onOpenRemote: () -> Unit = {},
    viewModel: NetworkSyncViewModel = hiltViewModel(),
) {
    val context = LocalContext.current
    val profiles by viewModel.webDavProfiles.collectAsStateWithLifecycle()
    val pairs by viewModel.pairs.collectAsStateWithLifecycle()
    val localSongCount by viewModel.localSongCount.collectAsStateWithLifecycle()
    val syncState by viewModel.syncState.collectAsStateWithLifecycle()

    // page: 0 = 方案列表，1 = 方案详情，2 = 5 步引导
    var page by rememberSaveable { mutableIntStateOf(0) }
    var selectedId by rememberSaveable { mutableLongStateOf(-1L) }
    var step by rememberSaveable { mutableIntStateOf(1) }
    var draft by remember { mutableStateOf<SyncPairEntity?>(null) }
    var pendingDelete by remember { mutableStateOf<SyncPairEntity?>(null) }
    var syncDialogOpen by remember { mutableStateOf(false) }
    var conflictApplyAll by remember { mutableStateOf(false) }
    var released by remember { mutableStateOf<List<SyncReleasedFileEntity>>(emptyList()) }
    val selectedPair = remember(pairs, selectedId) { pairs.firstOrNull { it.id == selectedId } }

    fun toast(text: String) = Toast.makeText(context, text, Toast.LENGTH_SHORT).show()

    fun backFromWizard() {
        val wasEditing = (draft?.id ?: 0L) > 0
        page = if (wasEditing) 1 else 0
        step = 1
    }

    BackHandler {
        when (page) {
            2 -> if (step > 1) step-- else backFromWizard()
            1 -> page = 0
            else -> onBack()
        }
    }

    LaunchedEffect(page, selectedId, syncState.running, syncState.message, syncState.error) {
        if (page == 1 && selectedId > 0) {
            released = runCatching { viewModel.released(selectedId) }.getOrDefault(emptyList())
        }
    }
    LaunchedEffect(syncState.conflict) { conflictApplyAll = false }

    fun startSync(pair: SyncPairEntity) {
        conflictApplyAll = false
        syncDialogOpen = true
        viewModel.clearSyncState()
        viewModel.sync(
            pair = pair,
            direction = null,
            deletePolicy = SyncDeletePolicy.KEEP,
            conflictPolicy = SyncConflictPolicy.ASK,
        )
    }

    when (page) {
        2 -> {
            val current = draft
        if (current == null) {
                Spacer(Modifier.fillMaxSize())
            } else {
                PlanWizard(
                    draft = current,
                    profiles = profiles,
                    localSongCount = localSongCount,
                    viewModel = viewModel,
                    step = step,
                    onDraft = { draft = it },
                    onBack = { if (step > 1) step-- else backFromWizard() },
                    onPrev = { if (step > 1) step-- },
                    onNext = {
                        val error = validateStep(step, current, profiles)
                        if (error != null) {
                            toast(error)
                        } else if (step < 5) {
                            step++
                        } else {
                            val toSave = current.copy(
                                name = current.name.trim().ifBlank {
                                    if (current.mode == SyncPairEntity.MODE_DOWNLOAD) "NAS 音乐下载" else "手机音乐备份"
                                },
                                remoteRootPath = normalizeSyncRemotePath(current.remoteRootPath),
                                audioOnly = current.audioOnly,
                                skipHidden = current.skipHidden,
                            )
                            viewModel.save(toSave) { saved ->
                                draft = saved
                                selectedId = saved.id
                                step = 1
                                page = 1
                                toast("同步方案已保存")
                            }
                        }
                    },
                    onOpenRemote = onOpenRemote,
                )
            }
        }
        1 -> {
            val pair = selectedPair
            if (pair == null) {
                Column(
                    modifier = Modifier.fillMaxSize().padding(24.dp),
                    horizontalAlignment = Alignment.CenterHorizontally,
                    verticalArrangement = Arrangement.Center,
                ) {
                    Text(
                        if (selectedId > 0) "正在读取方案…" else "方案不存在",
                        color = Color(LocalCatClawPalette.current.textSecondary),
                        fontSize = 13.sp,
                    )
                    Spacer(Modifier.height(10.dp))
                    PillButton("返回方案列表", filled = false) { page = 0 }
                }
            } else {
                PlanDetail(
                    pair = pair,
                    profiles = profiles,
                    released = released,
                    syncRunning = syncState.running,
                    onBack = { page = 0 },
                    onSync = { startSync(pair) },
                    onEdit = {
                        draft = pair
                        step = 1
                        page = 2
                    },
                    onDelete = { pendingDelete = pair },
                    onAuto = { enabled -> viewModel.setAutoEnabled(pair, enabled) },
                    onOpenRemote = onOpenRemote,
                )
            }
        }
        else -> PlanList(
            pairs = pairs,
            profiles = profiles,
            localSongCount = localSongCount,
            onBack = onBack,
            onCreate = {
                draft = defaultPlanDraft(profiles.firstOrNull()?.id ?: 0)
                step = 1
                page = 2
            },
            onOpen = { pair ->
                selectedId = pair.id
                page = 1
            },
            onOpenRemote = onOpenRemote,
        )
    }

    // ── 同步进度 / 冲突 / 结果 ───────────────────────────────────────────
    if (syncDialogOpen) {
        val conflict = syncState.conflict
        val running = syncState.running
        AlertDialog(
            onDismissRequest = {
                if (!running) {
                    syncDialogOpen = false
                    viewModel.clearSyncState()
                }
            },
            containerColor = Color(LocalCatClawPalette.current.backgroundStops.last().argb),
            title = {
                Text(
                    text = when {
                        conflict != null -> "处理同名冲突"
                        running -> if (selectedPair?.firstSyncDone == false) "正在首次同步" else "正在同步"
                        syncState.error != null -> "同步未完成"
                        else -> "同步结果"
                    },
                    color = Color(LocalCatClawPalette.current.textPrimary),
                    fontWeight = FontWeight.SemiBold,
                )
            },
            text = {
                Column(modifier = Modifier.fillMaxWidth()) {
                    when {
                        conflict != null -> ConflictContent(
                            conflict = conflict,
                            applyAll = conflictApplyAll,
                            onApplyAll = { conflictApplyAll = it },
                        )
                        running -> SyncRunProgress(
                            progress = syncState.progress,
                            cancelling = syncState.cancelling,
                        )
                        else -> Text(
                            text = syncState.error ?: syncState.message ?: "同步完成",
                            color = Color(LocalCatClawPalette.current.textPrimary),
                            fontSize = 13.sp,
                            lineHeight = 20.sp,
                        )
                    }
                }
            },
            confirmButton = {
                when {
                    conflict != null -> PillButton(
                        label = "覆盖",
                        filled = true,
                    ) { viewModel.resolveConflict(SyncConflictChoice.OVERWRITE, conflictApplyAll) }
                    running -> Text("")
                    else -> PillButton("完成", filled = true) {
                        syncDialogOpen = false
                        viewModel.clearSyncState()
                    }
                }
            },
            dismissButton = {
                when {
                    conflict != null -> Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        PillButton("保留目标", filled = false) {
                            viewModel.resolveConflict(SyncConflictChoice.KEEP_TARGET, conflictApplyAll)
                        }
                        PillButton("跳过", filled = false) {
                            viewModel.resolveConflict(SyncConflictChoice.SKIP, conflictApplyAll)
                        }
                    }
                    running -> PillButton(
                        label = if (syncState.cancelling) "正在取消…" else "取消同步",
                        filled = false,
                        enabled = !syncState.cancelling,
                    ) { viewModel.cancelSync() }
                    else -> {}
                }
            },
        )
    }

    pendingDelete?.let { pair ->
        AlertDialog(
            onDismissRequest = { pendingDelete = null },
            containerColor = Color(LocalCatClawPalette.current.backgroundStops.last().argb),
            title = {
                Text("删除同步方案？", color = Color(LocalCatClawPalette.current.textPrimary))
            },
            text = {
                Text(
                    text = "只会移除这个同步方案的设置、基线与云端条目记录；不会删除手机或 NAS 上的任何文件。",
                    color = Color(LocalCatClawPalette.current.textSecondary),
                    fontSize = 13.sp,
                    lineHeight = 20.sp,
                )
            },
            confirmButton = {
                PillButton("删除方案", filled = true) {
                    pendingDelete = null
                    viewModel.delete(pair) {
                        if (selectedId == pair.id) {
                            selectedId = -1
                            page = 0
                        }
                        toast("方案已删除，文件未改动")
                    }
                }
            },
            dismissButton = {
                PillButton("取消", filled = false) { pendingDelete = null }
            },
        )
    }
}

/* ── 方案列表 ─────────────────────────────────────────────────────────── */

@Composable
private fun PlanList(
    pairs: List<SyncPairEntity>,
    profiles: List<ConnectionProfile>,
    localSongCount: Int,
    onBack: () -> Unit,
    onCreate: () -> Unit,
    onOpen: (SyncPairEntity) -> Unit,
    onOpenRemote: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val accent = Color(highlightOnGlassCard(palette))
    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 16.dp),
    ) {
        Spacer(Modifier.height(8.dp))
        SubHeader(title = "同步方案设置", onBack = onBack)
        Spacer(Modifier.height(14.dp))
        Text("同步方案，\n一步步配好。", color = primary, fontSize = 25.sp, fontWeight = FontWeight.Bold, lineHeight = 33.sp)
        Spacer(Modifier.height(8.dp))
        Text(
            "先选目的，再定方向。备份、下载、双向三种方案分开管理，不再靠“权威源”猜删了会怎样。",
            color = secondary,
            fontSize = 12.sp,
            lineHeight = 19.sp,
        )
        Spacer(Modifier.height(14.dp))

        SectionCard(title = "默认安全保护") {
            RuleLine("自动同步只新增、更新和下载，从不删除 NAS 文件")
            RuleLine("首次同步只合并：两边独有的文件都会保留")
            RuleLine("上传校验通过后才释放手机文件；保留云端索引，不生成空音频占位")
            RuleLine("同名冲突不会静默覆盖；自动同步遇到冲突先跳过并保留两份")
        }

        Text(
            "我的方案 · ${pairs.size} 个",
            color = secondary,
            fontSize = 12.sp,
            fontWeight = FontWeight.SemiBold,
            modifier = Modifier.padding(start = 2.dp, bottom = 8.dp),
        )
        if (pairs.isEmpty()) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(bottom = 14.dp)
                    .glassCard(palette = palette, corner = 22)
                    .padding(18.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                Text("还没有同步方案", color = primary, fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
                Spacer(Modifier.height(6.dp))
                Text(
                    "新建后只保存规则，不会立刻移动或删除任何文件。",
                    color = secondary,
                    fontSize = 12.sp,
                    lineHeight = 18.sp,
                )
                Spacer(Modifier.height(10.dp))
                PillButton(label = "新建同步方案", filled = true, onClick = onCreate)
            }
        } else {
            pairs.forEach { pair ->
                PlanListCard(
                    pair = pair,
                    profile = profiles.firstOrNull { it.id == pair.connectionId },
                    onClick = { onOpen(pair) },
                )
            }
        }

        if (profiles.isEmpty()) {
            Text(
                "还没有可用的 WebDAV 连接。先到网络音源里添加家里的 NAS，再回来新建方案。",
                color = secondary,
                fontSize = 11.sp,
                lineHeight = 17.sp,
                modifier = Modifier.padding(horizontal = 2.dp, vertical = 4.dp),
            )
            PillButton(label = "去管理网络连接", filled = false, onClick = onOpenRemote)
            Spacer(Modifier.height(10.dp))
        }
        PillButton(label = "＋ 新建同步方案", filled = true, onClick = onCreate)
        Text(
            "用 5 个小问题配好方向、位置、保护和计划；每个方案独立管理，彼此不覆盖。",
            color = secondary,
            fontSize = 11.sp,
            lineHeight = 17.sp,
            modifier = Modifier.padding(top = 10.dp, bottom = 24.dp),
        )
    }
}

@Composable
private fun PlanListCard(
    pair: SyncPairEntity,
    profile: ConnectionProfile?,
    onClick: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val accent = Color(highlightOnGlassCard(palette))
    val shape = RoundedCornerShape(22.dp)
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(bottom = 11.dp)
            .glassCard(palette = palette, corner = 22)
            .clip(shape)
            .clickable(role = Role.Button, onClick = onClick)
            .padding(horizontal = 16.dp, vertical = 14.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Column(modifier = Modifier.weight(1f)) {
                Text(pair.name.ifBlank { "未命名方案" }, color = primary, fontSize = 16.sp, fontWeight = FontWeight.SemiBold)
                Text(
                    text = modeLabel(pair) + " · " + (profile?.name ?: "未选择 NAS"),
                    color = accent,
                    fontSize = 11.sp,
                    modifier = Modifier.padding(top = 3.dp),
                )
            }
            Text(
                text = if (pair.autoEnabled) "自动" else "手动",
                color = if (pair.autoEnabled) accent else secondary,
                fontSize = 11.sp,
                fontWeight = FontWeight.SemiBold,
                modifier = Modifier
                    .clip(RoundedCornerShape(999.dp))
                    .background(primary.copy(alpha = 0.08f))
                    .padding(horizontal = 10.dp, vertical = 5.dp),
            )
        }
        Text(
            text = routeLabel(pair, profile),
            color = secondary,
            fontSize = 12.sp,
            lineHeight = 18.sp,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(top = 10.dp),
        )
        Spacer(Modifier.height(8.dp))
        Text(
            text = storageLabel(pair) + " · " + scheduleLabel(pair) + conditionsSuffix(pair),
            color = secondary,
            fontSize = 11.sp,
            lineHeight = 17.sp,
        )
        Text(
            text = if (pair.lastSyncAt > 0) {
                "上次同步 ${formatSyncTime(pair.lastSyncAt)}" + (pair.lastResult?.let { " · $it" } ?: "")
            } else {
                "尚未首次同步 · 首次只合并，不删除"
            },
            color = secondary,
            fontSize = 11.sp,
            lineHeight = 17.sp,
            modifier = Modifier.padding(top = 5.dp),
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
        )
    }
}

/* ── 方案详情 ─────────────────────────────────────────────────────────── */

@Composable
private fun PlanDetail(
    pair: SyncPairEntity,
    profiles: List<ConnectionProfile>,
    released: List<SyncReleasedFileEntity>,
    syncRunning: Boolean,
    onBack: () -> Unit,
    onSync: () -> Unit,
    onEdit: () -> Unit,
    onDelete: () -> Unit,
    onAuto: (Boolean) -> Unit,
    onOpenRemote: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val accent = Color(highlightOnGlassCard(palette))
    val profile = profiles.firstOrNull { it.id == pair.connectionId }
    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 16.dp),
    ) {
        Spacer(Modifier.height(8.dp))
        SubHeader(title = "方案详情", onBack = onBack)
        Spacer(Modifier.height(12.dp))

        Column(
            modifier = Modifier
                .fillMaxWidth()
                .glassCard(palette = palette, corner = 24)
                .padding(16.dp),
        ) {
            Text(pair.name.ifBlank { "未命名方案" }, color = primary, fontSize = 21.sp, fontWeight = FontWeight.Bold)
            Text(
                modeLabel(pair) + " · " + if (pair.firstSyncDone) "已建立基线" else "待首次同步",
                color = accent,
                fontSize = 12.sp,
                modifier = Modifier.padding(top = 4.dp),
            )
            Text(
                routeLabel(pair, profile),
                color = secondary,
                fontSize = 12.sp,
                lineHeight = 18.sp,
                modifier = Modifier.padding(top = 10.dp),
            )
            if (!pair.firstSyncDone) {
                Text(
                    "首次同步只合并：双方独有文件都保留，不会删除任何一方。",
                    color = secondary,
                    fontSize = 11.sp,
                    lineHeight = 17.sp,
                    modifier = Modifier.padding(top = 8.dp),
                )
            }
            Spacer(Modifier.height(12.dp))
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                PillButton(
                    label = if (pair.firstSyncDone) "立即同步" else "开始首次同步",
                    filled = true,
                    enabled = !syncRunning && pair.mode != SyncPairEntity.MODE_TWOWAY,
                    onClick = onSync,
                )
                PillButton(label = "编辑方案", filled = false, onClick = onEdit)
            }
            Spacer(Modifier.height(7.dp))
            GlassSwitch(
                label = "自动同步",
                subtitle = if (pair.autoEnabled) "按计划在后台运行，可能被系统省电延后" else "仅手动：只在点「立即同步」时运行",
                checked = pair.autoEnabled,
                onChange = onAuto,
            )
            if (profile == null) {
                Text(
                    "这个方案指向的 WebDAV 连接已不存在，请点「编辑方案」重新选择。",
                    color = accent,
                    fontSize = 11.sp,
                    lineHeight = 17.sp,
                    modifier = Modifier.padding(top = 4.dp),
                )
                PillButton(label = "管理网络连接", filled = false, onClick = onOpenRemote)
            }
        }
        Spacer(Modifier.height(14.dp))

        SectionCard(title = "最近同步") {
            Text(
                text = when {
                    pair.lastSyncAt > 0 -> "上次同步 ${formatSyncTime(pair.lastSyncAt)}"
                    else -> "尚未同步"
                },
                color = primary,
                fontSize = 13.sp,
                fontWeight = FontWeight.SemiBold,
            )
            Text(
                text = pair.lastResult ?: if (pair.firstSyncDone) "没有变化" else "首次同步只做并集，不删除文件。",
                color = secondary,
                fontSize = 12.sp,
                lineHeight = 18.sp,
                modifier = Modifier.padding(top = 4.dp),
            )
            Text(
                text = "自动同步：只新增、更新和下载，从不删除 NAS 文件。",
                color = secondary,
                fontSize = 11.sp,
                modifier = Modifier.padding(top = 4.dp),
            )
        }

        if (pair.mode == SyncPairEntity.MODE_BACKUP &&
            pair.sourceMode == SyncPairEntity.SOURCE_LIBRARY &&
            pair.freeLocalSpace
        ) {
            SectionCard(title = "云端条目 · 仅索引") {
                val totalBytes = released.sumOf { it.size }
                Text(
                    text = if (released.isEmpty()) "还没有已释放的文件" else "已释放 ${released.size} 首 · 约 ${formatBytes(totalBytes)}",
                    color = primary,
                    fontSize = 13.sp,
                    fontWeight = FontWeight.SemiBold,
                )
                Text(
                    "这些歌曲只保存在 NAS，手机端保留索引，不生成空的音频占位文件。点播直接从 NAS 串流。",
                    color = secondary,
                    fontSize = 11.sp,
                    lineHeight = 17.sp,
                    modifier = Modifier.padding(top = 4.dp),
                )
                released.take(8).forEach { item ->
                    Column(modifier = Modifier.padding(top = 9.dp)) {
                        Text(item.title.ifBlank { item.remotePath }, color = primary, fontSize = 13.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        Text(
                            "${formatBytes(item.size)} · 仅 NAS · ${item.remotePath}",
                            color = secondary,
                            fontSize = 10.sp,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                    }
                }
                if (released.size > 8) {
                    Text("还有 ${released.size - 8} 首…", color = secondary, fontSize = 11.sp, modifier = Modifier.padding(top = 6.dp))
                }
            }
        }

        SectionCard(title = "方案规则") {
            RuleLine("目的：${modeLabel(pair)}（${modeHero(pair)}）")
            RuleLine("路线：${routeLabel(pair, profile)}")
            RuleLine("手机存储：${storageLabel(pair)}")
            RuleLine("自动计划：${scheduleLabel(pair)}${conditionsSuffix(pair)}")
            RuleLine("过滤：${filterLabel(pair)}")
            RuleLine("冲突：不静默覆盖；自动同步保留两份，手动同步时询问")
        }

        SectionCard(title = "安全规则") {
            Text("这些保护不需要重复开关：", color = accent, fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
            RuleLine("自动同步永不删除 NAS；首次同步只合并，不删除任何一方。")
            RuleLine("只有上传并校验成功后才按设置释放手机文件；失败不释放。")
            RuleLine("删除方案只移除规则与基线，不会删除手机或 NAS 上的文件。")
            RuleLine("更换 NAS 或手机目录只会重建同步索引，不会删除原文件。")
            RuleLine("后台任务可能被系统省电策略延后；延迟不会改变上述规则，随时可手动同步。")
            Text(
                "目前没有自动清理 NAS 的入口；任何删除都必须由你手动列出清单并二次确认。",
                color = secondary,
                fontSize = 11.sp,
                lineHeight = 17.sp,
                modifier = Modifier.padding(top = 6.dp),
            )
        }

        Row(
            modifier = Modifier.padding(top = 2.dp, bottom = 26.dp),
            horizontalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            PillButton(label = "编辑方案", filled = false, onClick = onEdit)
            PillButton(label = "删除方案", filled = false, onClick = onDelete)
        }
    }
}

/* ── 5 步引导 ─────────────────────────────────────────────────────────── */

@Composable
private fun PlanWizard(
    draft: SyncPairEntity,
    profiles: List<ConnectionProfile>,
    localSongCount: Int,
    viewModel: NetworkSyncViewModel,
    step: Int,
    onDraft: (SyncPairEntity) -> Unit,
    onBack: () -> Unit,
    onPrev: () -> Unit,
    onNext: () -> Unit,
    onOpenRemote: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val accent = Color(highlightOnGlassCard(palette))
    val stepLabel = listOf("方式", "内容", "规则", "自动同步", "确认")[step - 1]
    Column(modifier = Modifier.fillMaxSize()) {
        Column(modifier = Modifier.padding(horizontal = 16.dp)) {
            Spacer(Modifier.height(8.dp))
            SubHeader(title = if (draft.id > 0) "编辑同步方案" else "新建同步方案", onBack = onBack)
            Spacer(Modifier.height(10.dp))
            Text(
                "第 $step 步，共 5 步 · $stepLabel",
                color = accent,
                fontSize = 11.sp,
                fontWeight = FontWeight.SemiBold,
            )
            Spacer(Modifier.height(7.dp))
            Row(horizontalArrangement = Arrangement.spacedBy(5.dp), modifier = Modifier.fillMaxWidth()) {
                for (i in 1..5) {
                    Box(
                        modifier = Modifier
                            .weight(1f)
                            .height(4.dp)
                            .clip(RoundedCornerShape(999.dp))
                            .background(if (i <= step) Color(palette.primary) else primary.copy(alpha = 0.12f)),
                    )
                }
            }
            Spacer(Modifier.height(12.dp))
        }

        Column(
            modifier = Modifier
                .weight(1f)
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 16.dp),
        ) {
            when (step) {
                1 -> WizardStepMode(draft, onDraft)
                2 -> WizardStepContent(draft, profiles, localSongCount, onDraft, onOpenRemote, viewModel)
                3 -> WizardStepRules(draft, onDraft)
                4 -> WizardStepAuto(draft, onDraft)
                else -> WizardStepReview(draft, profiles, localSongCount, onDraft)
            }
            Spacer(Modifier.height(18.dp))
        }

        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 16.dp)
                .padding(bottom = 16.dp, top = 6.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            if (step > 1) {
                PillButton(label = "上一步", filled = false, onClick = onPrev)
                Spacer(Modifier.width(10.dp))
            }
            Box(modifier = Modifier.weight(1f))
            PillButton(
                label = if (step < 5) "下一步" else if (draft.id > 0) "保存修改" else "创建方案",
                filled = true,
                onClick = onNext,
            )
        }
    }
}

@Composable
private fun WizardStepMode(draft: SyncPairEntity, onDraft: (SyncPairEntity) -> Unit) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val accent = Color(highlightOnGlassCard(palette))
    Text("先选目的，再定方向", color = primary, fontSize = 20.sp, fontWeight = FontWeight.Bold)
    Text(
        "备份、下载、双向是三种明确的方案，不再用“权威源”让你推导“删了会怎样”。",
        color = secondary,
        fontSize = 12.sp,
        lineHeight = 18.sp,
        modifier = Modifier.padding(top = 5.dp, bottom = 12.dp),
    )
    ModeChoiceCard(
        title = "备份到 NAS",
        badge = "推荐",
        desc = "把手机里的音乐上传到 NAS 保存，NAS 上其他文件不受影响。",
        foot = "手机 → NAS · 可开启上传后释放手机空间",
        selected = draft.mode == SyncPairEntity.MODE_BACKUP,
        enabled = true,
        accent = accent,
        onClick = {
            onDraft(
                draft.copy(
                    mode = SyncPairEntity.MODE_BACKUP,
                    authority = SyncPairEntity.AUTHORITY_LOCAL,
                    sourceMode = if (draft.mode == SyncPairEntity.MODE_DOWNLOAD) SyncPairEntity.SOURCE_LIBRARY else draft.sourceMode,
                    freeLocalSpace = if (draft.mode == SyncPairEntity.MODE_DOWNLOAD) false else draft.freeLocalSpace,
                    intervalMinutes = if (draft.mode == SyncPairEntity.MODE_DOWNLOAD) SyncPairEntity.INTERVAL_DAILY else draft.intervalMinutes,
                    name = defaultNameFor(draft, SyncPairEntity.MODE_BACKUP),
                    remoteRootPath = defaultRemoteFor(draft, SyncPairEntity.MODE_BACKUP),
                ),
            )
        },
    )
    Spacer(Modifier.height(10.dp))
    ModeChoiceCard(
        title = "从 NAS 下载",
        badge = null,
        desc = "把 NAS 里的音乐下载到手机，离线也能播放。",
        foot = "NAS → 手机 · 不会修改或删除 NAS 上的文件",
        selected = draft.mode == SyncPairEntity.MODE_DOWNLOAD,
        enabled = true,
        accent = accent,
        onClick = {
            onDraft(
                draft.copy(
                    mode = SyncPairEntity.MODE_DOWNLOAD,
                    authority = SyncPairEntity.AUTHORITY_REMOTE,
                    sourceMode = SyncPairEntity.SOURCE_FOLDERS,
                    freeLocalSpace = false,
                    layoutMode = SyncLayout.MERGE,
                    intervalMinutes = if (draft.intervalMinutes == SyncPairEntity.INTERVAL_DAILY) SyncPairEntity.INTERVAL_WEEKLY else draft.intervalMinutes,
                    name = defaultNameFor(draft, SyncPairEntity.MODE_DOWNLOAD),
                    remoteRootPath = defaultRemoteFor(draft, SyncPairEntity.MODE_DOWNLOAD),
                ),
            )
        },
    )
    Spacer(Modifier.height(10.dp))
    ModeChoiceCard(
        title = "双向同步",
        badge = "高级 · 待支持",
        desc = "手机和 NAS 两边的修改会合并，同名冲突保留两份。",
        foot = "需要明确的冲突规则 · 后端引擎待接入，当前不可创建",
        selected = false,
        enabled = false,
        accent = accent,
        onClick = {},
    )
    Text(
        "下一步再选手机端内容与 NAS 目录。每个方案彼此独立，不会互相覆盖。",
        color = secondary,
        fontSize = 11.sp,
        lineHeight = 17.sp,
        modifier = Modifier.padding(top = 10.dp),
    )
}

@Composable
private fun WizardStepContent(
    draft: SyncPairEntity,
    profiles: List<ConnectionProfile>,
    localSongCount: Int,
    onDraft: (SyncPairEntity) -> Unit,
    onOpenRemote: () -> Unit,
    viewModel: NetworkSyncViewModel,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val accent = Color(highlightOnGlassCard(palette))
    val roots = draft.rootPaths()
    val isDownload = draft.mode == SyncPairEntity.MODE_DOWNLOAD
    val librarySource = draft.isLibrarySource && !isDownload
    var showLocalPicker by remember { mutableStateOf(false) }
    var showRemotePicker by remember { mutableStateOf(false) }

    Text(if (isDownload) "从 NAS 下载到哪里" else "同步哪些音乐", color = primary, fontSize = 20.sp, fontWeight = FontWeight.Bold)
    Text(
        if (isDownload) "选择 NAS 来源目录和手机保存目录；下载后离线可用。"
        else "选择手机端来源和 NAS 保存目录。先选 NAS 连接，再挑目录。",
        color = secondary,
        fontSize = 12.sp,
        lineHeight = 18.sp,
        modifier = Modifier.padding(top = 5.dp, bottom = 12.dp),
    )

    SectionCard(title = "NAS 连接") {
        if (profiles.isEmpty()) {
            Text("还没有启用的 WebDAV 连接。请先添加家里的 NAS。", color = secondary, fontSize = 12.sp)
            Spacer(Modifier.height(8.dp))
            PillButton(label = "去管理网络连接", filled = false, onClick = onOpenRemote)
        } else {
            FlowRow(
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                profiles.forEach { profile ->
                    GlassChip(
                        label = profile.name,
                        selected = draft.connectionId == profile.id,
                        onClick = { onDraft(draft.copy(connectionId = profile.id)) },
                    )
                }
            }
            profiles.firstOrNull { it.id == draft.connectionId }?.let { p ->
                Text(
                    "WebDAV · ${p.host}:${p.port} · 可用即连接",
                    color = secondary,
                    fontSize = 11.sp,
                    modifier = Modifier.padding(top = 8.dp),
                )
            }
        }
    }

    SectionCard(title = if (isDownload) "NAS 来源目录" else "NAS 保存目录") {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            GlassField(
                value = draft.remoteRootPath,
                onValue = { onDraft(draft.copy(remoteRootPath = it)) },
                label = if (isDownload) "NAS 来源路径" else "NAS 保存路径",
                modifier = Modifier.weight(1f),
            )
            PillButton(
                label = "选择",
                filled = false,
                enabled = profiles.any { it.id == draft.connectionId },
                onClick = { showRemotePicker = true },
            )
        }
        Text(
            if (isDownload) "保持 NAS 上的相对目录结构下载到手机。"
            else "保留相对目录结构；更换目录会重建索引，不会删除 NAS 原文件。",
            color = secondary,
            fontSize = 11.sp,
            lineHeight = 17.sp,
            modifier = Modifier.padding(top = 8.dp),
        )
    }

    if (!isDownload) {
        SectionCard(title = "手机端内容") {
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                GlassChip(
                    label = "手机音乐库",
                    selected = librarySource,
                    onClick = {
                        onDraft(
                            draft.copy(
                                sourceMode = SyncPairEntity.SOURCE_LIBRARY,
                                freeLocalSpace = false,
                            ),
                        )
                    },
                )
                GlassChip(
                    label = "选择文件夹",
                    selected = !librarySource,
                    onClick = {
                        onDraft(
                            draft.copy(
                                sourceMode = SyncPairEntity.SOURCE_FOLDERS,
                                freeLocalSpace = false,
                            ),
                        )
                    },
                )
            }
            Text(
                if (librarySource) "手机音乐库里现有的 $localSongCount 首本地歌曲；之后新增入库的歌也会自动纳入。"
                else "只同步所选文件夹里的音频文件；可添加多个文件夹。",
                color = secondary,
                fontSize = 11.sp,
                lineHeight = 17.sp,
                modifier = Modifier.padding(top = 9.dp),
            )
        }
    }

    if (!librarySource) {
        SectionCard(title = if (isDownload) "下载到手机" else "手机文件夹") {
            if (roots.isEmpty()) {
                Text("还没有选择手机文件夹。", color = secondary, fontSize = 12.sp)
            } else {
                roots.forEachIndexed { index, root ->
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .padding(vertical = 4.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Text("▸", color = accent, fontSize = 13.sp)
                        Spacer(Modifier.width(8.dp))
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                rootDisplayName(root).ifBlank { root },
                                color = primary,
                                fontSize = 13.sp,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                            )
                            Text(root, color = secondary, fontSize = 10.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        }
                        Text(
                            "移除",
                            color = Color(0xFFFF9C9C),
                            fontSize = 12.sp,
                            modifier = Modifier
                                .clip(RoundedCornerShape(8.dp))
                                .clickable {
                                    onDraft(draft.withRootPaths(roots.filterIndexed { i, _ -> i != index }))
                                }
                                .padding(horizontal = 6.dp, vertical = 5.dp),
                        )
                    }
                }
            }
            Spacer(Modifier.height(8.dp))
            PillButton(label = if (isDownload) "选择下载目录" else "添加文件夹", filled = false) {
                showLocalPicker = true
            }
            if (isDownload && roots.size > 1) {
                Text(
                    "多个下载目录时，下载文件会写入第一个目录；保持 NAS 的相对目录结构。",
                    color = secondary,
                    fontSize = 11.sp,
                    lineHeight = 17.sp,
                    modifier = Modifier.padding(top = 8.dp),
                )
            } else if (!isDownload && roots.size > 1) {
                Spacer(Modifier.height(10.dp))
                Text("多个文件夹在 NAS 上怎么排布？", color = primary, fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.padding(top = 7.dp)) {
                    GlassChip(
                        label = "每个文件夹一个子目录",
                        selected = draft.layoutMode == SyncLayout.SUBFOLDERS,
                        onClick = { onDraft(draft.copy(layoutMode = SyncLayout.SUBFOLDERS)) },
                    )
                    GlassChip(
                        label = "合并到同一目录",
                        selected = draft.layoutMode == SyncLayout.MERGE,
                        onClick = { onDraft(draft.copy(layoutMode = SyncLayout.MERGE)) },
                    )
                }
                if (draft.layoutMode == SyncLayout.SUBFOLDERS) {
                    val names = uniqueSubfolderNames(roots)
                    roots.forEachIndexed { index, root ->
                        Text(
                            "${rootDisplayName(root).ifBlank { root }} → ${
                                joinRemotePath(draft.remoteRootPath, names[index])
                            }",
                            color = secondary,
                            fontSize = 10.sp,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.padding(top = 5.dp),
                        )
                    }
                }
            }
        }
    }

    if (isDownload) {
        Text(
            "从 NAS 下载的歌会保存到所选手机文件夹，离线也能播放。删除手机上的下载文件不会影响 NAS 原文件。",
            color = secondary,
            fontSize = 11.sp,
            lineHeight = 17.sp,
            modifier = Modifier.padding(top = 2.dp),
        )
    }

    if (showLocalPicker) {
        FileBrowserDialog(
            title = if (isDownload) "选择下载目录" else "选择手机文件夹",
            initialPath = roots.lastOrNull { it.startsWith("/") } ?: LocalFileBrowser.root(),
            rootPath = LocalFileBrowser.root(),
            requireAllFilesAccess = true,
            load = { path -> LocalFileBrowser.list(path) },
            onDismiss = { showLocalPicker = false },
            onPick = { path ->
                val latest = draft
                val currentRoots = latest.rootPaths()
                if (path !in currentRoots) onDraft(latest.withRootPaths(currentRoots + path))
                showLocalPicker = false
            },
        )
    }
    if (showRemotePicker) {
        profiles.firstOrNull { it.id == draft.connectionId }?.let { profile ->
            FileBrowserDialog(
                title = if (isDownload) "选择 NAS 来源目录" else "选择 NAS 保存目录",
                initialPath = draft.remoteRootPath,
                rootPath = "/",
                requireAllFilesAccess = false,
                load = { path ->
                    viewModel.remoteFolders(profile, path).map { folders ->
                        folders.map { folder -> FileBrowserEntry(name = folder.name, path = folder.path) }
                    }
                },
                onDismiss = { showRemotePicker = false },
                onPick = { path ->
                    onDraft(draft.copy(remoteRootPath = path))
                    showRemotePicker = false
                },
            )
        }
    }
}

@Composable
private fun WizardStepRules(draft: SyncPairEntity, onDraft: (SyncPairEntity) -> Unit) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val accent = Color(highlightOnGlassCard(palette))
    val isDownload = draft.mode == SyncPairEntity.MODE_DOWNLOAD
    val canRelease = !isDownload && draft.sourceMode == SyncPairEntity.SOURCE_LIBRARY
    Text(if (isDownload) "下载后的手机文件？" else "上传成功后，手机里的文件？", color = primary, fontSize = 20.sp, fontWeight = FontWeight.Bold)
    Text(
        if (isDownload) "下载后离线也能播放；手机上的副本与 NAS 原文件互不影响。"
        else "释放空间 ≠ 删除。保留索引、不生成空音频占位，点播时再从 NAS 串流。",
        color = secondary,
        fontSize = 12.sp,
        lineHeight = 18.sp,
        modifier = Modifier.padding(top = 5.dp, bottom = 12.dp),
    )

    if (isDownload) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(bottom = 12.dp)
                .glassCard(palette = palette, corner = 22)
                .padding(16.dp),
        ) {
            Text("下载后离线可用", color = accent, fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
            Spacer(Modifier.height(5.dp))
            Text(
                "从 NAS 下载到手机后离线也能播放；手机上的下载文件只是副本，删除它不会影响 NAS 原文件。",
                color = secondary,
                fontSize = 12.sp,
                lineHeight = 18.sp,
            )
        }
    } else if (canRelease) {
        RuleChoiceCard(
            title = "保留原文件",
            desc = "手机和 NAS 各保留一份，离线也能直接听。",
            selected = !draft.freeLocalSpace,
            accent = accent,
            onClick = { onDraft(draft.copy(freeLocalSpace = false)) },
        )
        Spacer(Modifier.height(10.dp))
        RuleChoiceCard(
            title = "释放手机空间",
            desc = "上传并读回校验通过后才删手机音频；保留云端索引，点播时从 NAS 串流。",
            selected = draft.freeLocalSpace,
            accent = accent,
            onClick = { onDraft(draft.copy(freeLocalSpace = true)) },
        )
        Spacer(Modifier.height(10.dp))
    } else {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(bottom = 12.dp)
                .glassCard(palette = palette, corner = 22)
                .padding(16.dp),
        ) {
            Text("保留手机原文件", color = accent, fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
            Spacer(Modifier.height(5.dp))
            Text(
                "文件夹来源不会自动删除手机上的音频。想释放手机空间并保留云端索引，请在上一步把手机端内容换成「手机音乐库」。",
                color = secondary,
                fontSize = 12.sp,
                lineHeight = 18.sp,
            )
        }
    }

    SectionCard(title = "安全默认") {
        RuleLine("自动同步只新增、更新和下载，从不删除 NAS 文件。")
        RuleLine("首次同步只合并：两边各自独有的文件都会保留，不删除任何一方。")
        RuleLine("上传校验通过后才释放手机歌文件；释放失败不会丢索引。")
        RuleLine("同名冲突不会静默覆盖：自动保留两份，手动同步会询问你。")
        RuleLine("删除 NAS 只能手动列出清单并二次确认；自动流程没有删除入口。")
    }

    SectionCard(title = "高级设置") {
        GlassSwitch(
            label = "仅同步音频文件",
            subtitle = "跳过封面、歌词、文本等非音频文件",
            checked = draft.audioOnly,
            onChange = { onDraft(draft.copy(audioOnly = it)) },
        )
        GlassSwitch(
            label = "跳过隐藏文件",
            subtitle = "跳过 . 开头的文件/目录与系统缩略图目录",
            checked = draft.skipHidden,
            onChange = { onDraft(draft.copy(skipHidden = it)) },
        )
    }
}

@Composable
private fun WizardStepAuto(draft: SyncPairEntity, onDraft: (SyncPairEntity) -> Unit) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val accent = Color(highlightOnGlassCard(palette))
    Text("什么时候自动同步", color = primary, fontSize = 20.sp, fontWeight = FontWeight.Bold)
    Text(
        "按天 / 周 / 月排，不追着每小时跑。新歌入库后先等 5 分钟合并触发，不因为导入一张专辑就开跑多次。",
        color = secondary,
        fontSize = 12.sp,
        lineHeight = 18.sp,
        modifier = Modifier.padding(top = 5.dp, bottom = 12.dp),
    )
    SectionCard(title = "自动同步") {
        GlassSwitch(
            label = "自动同步",
            subtitle = "关闭后只在方案详情里点「立即同步」时运行；下面计划会保留",
            checked = draft.autoEnabled,
            onChange = { onDraft(draft.copy(autoEnabled = it)) },
        )
    }
    if (draft.autoEnabled) {
        SectionCard(title = "运行时间") {
            val items = listOf(
                Triple(SyncPairEntity.INTERVAL_ON_NEW_SONG, "新歌入库后", "批量扫描后合并触发"),
                Triple(SyncPairEntity.INTERVAL_DAILY, "每天", "每天一次，低峰运行"),
                Triple(SyncPairEntity.INTERVAL_WEEKLY, "每周", "固定一周一次"),
                Triple(SyncPairEntity.INTERVAL_MONTHLY, "每月", "一个月一次"),
            )
            for (row in 0..1) {
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                    for (col in 0..1) {
                        val item = items[row * 2 + col]
                        ScheduleChoiceCard(
                            title = item.second,
                            desc = item.third,
                            selected = draft.intervalMinutes == item.first,
                            accent = accent,
                            primary = primary,
                            secondary = secondary,
                            modifier = Modifier.weight(1f),
                            onClick = { onDraft(draft.copy(intervalMinutes = item.first)) },
                        )
                    }
                }
                if (row == 0) Spacer(Modifier.height(8.dp))
            }
            Spacer(Modifier.height(10.dp))
            Text(
                when (draft.intervalMinutes) {
                    SyncPairEntity.INTERVAL_ON_NEW_SONG -> "检测到新歌后不会立刻开跑：批量扫描结束后等待约 5 分钟，再合并成一次。"
                    SyncPairEntity.INTERVAL_WEEKLY -> "每周一次。适合曲库较大、改动不多的音乐备份。"
                    SyncPairEntity.INTERVAL_MONTHLY -> "每月一次。适合归档和低频使用的方案。"
                    else -> "每天一次。自动同步只在后台欠账时运行，不会因为时间到就重传整库。"
                },
                color = secondary,
                fontSize = 11.sp,
                lineHeight = 17.sp,
            )
        }
        SectionCard(title = "运行条件") {
            GlassSwitch(
                label = "仅 Wi-Fi 时同步",
                subtitle = "关闭后也会使用移动网络",
                checked = draft.wifiOnly,
                onChange = { onDraft(draft.copy(wifiOnly = it)) },
            )
            GlassSwitch(
                label = "仅充电时同步",
                subtitle = "适合大曲库，避免占用电池和前台网络",
                checked = draft.chargingOnly,
                onChange = { onDraft(draft.copy(chargingOnly = it)) },
            )
            Text(
                "系统可能会为省电推迟后台任务；时间表不是准点闹钟，也不会每小时强制扫描。随时可在方案详情手动同步。",
                color = secondary,
                fontSize = 11.sp,
                lineHeight = 17.sp,
                modifier = Modifier.padding(top = 4.dp),
            )
        }
    } else {
        Text(
            "自动同步已关闭：只有你在方案详情里点「立即同步」时才会运行；频率和条件仍会保留，重新打开即可生效。",
            color = secondary,
            fontSize = 12.sp,
            lineHeight = 18.sp,
        )
    }
}

@Composable
private fun WizardStepReview(
    draft: SyncPairEntity,
    profiles: List<ConnectionProfile>,
    localSongCount: Int,
    onDraft: (SyncPairEntity) -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val accent = Color(highlightOnGlassCard(palette))
    val profile = profiles.firstOrNull { it.id == draft.connectionId }
    Text("创建前确认", color = primary, fontSize = 20.sp, fontWeight = FontWeight.Bold)
    Text(
        "创建后可随时修改。删除方案不会删除手机或 NAS 上的文件。",
        color = secondary,
        fontSize = 12.sp,
        lineHeight = 18.sp,
        modifier = Modifier.padding(top = 5.dp, bottom = 12.dp),
    )
    SectionCard(title = "方案名称") {
        GlassField(
            value = draft.name,
            onValue = { onDraft(draft.copy(name = it)) },
            label = "方案名称",
        )
    }
    SectionCard(title = "方案摘要") {
        ReviewRow("方式", modeLabel(draft))
        ReviewRow("方向", modeHero(draft))
        ReviewRow("手机端", localSourceLabel(draft, localSongCount))
        ReviewRow("NAS", "${profile?.name ?: "未选择连接"} · ${draft.remoteRootPath.ifBlank { "未选择目录" }}")
        ReviewRow("存储", storageLabel(draft))
        ReviewRow("计划", scheduleLabel(draft) + conditionsSuffix(draft))
        ReviewRow("过滤", filterLabel(draft))
    }
    Text(
        "安全保护默认开启：首次同步只合并，自动同步永不删除 NAS；释放手机空间必须等上传校验通过，且只在保留云端索引时生效。",
        color = accent,
        fontSize = 11.sp,
        lineHeight = 17.sp,
        modifier = Modifier.padding(start = 2.dp, end = 2.dp, top = 2.dp),
    )
}

/* ── 通用小组件 ───────────────────────────────────────────────────────── */

@Composable
private fun ModeChoiceCard(
    title: String,
    badge: String?,
    desc: String,
    foot: String,
    selected: Boolean,
    enabled: Boolean,
    accent: Color,
    onClick: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val shape = RoundedCornerShape(20.dp)
    val alpha = if (enabled) 1f else 0.5f
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .clip(shape)
            .background(if (selected) Color(palette.primary).copy(alpha = 0.12f) else primary.copy(alpha = 0.05f))
            .border(
                width = if (selected) 1.5.dp else 1.dp,
                color = if (selected) accent.copy(alpha = 0.85f) else primary.copy(alpha = 0.12f),
                shape = shape,
            )
            .clickable(enabled = enabled, role = Role.Button, onClick = onClick)
            .padding(horizontal = 16.dp, vertical = 14.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(title, color = accent.copy(alpha = alpha), fontSize = 16.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
            if (badge != null) {
                Text(
                    badge,
                    color = if (enabled) accent else secondary,
                    fontSize = 10.sp,
                    fontWeight = FontWeight.SemiBold,
                    modifier = Modifier
                        .clip(RoundedCornerShape(999.dp))
                        .background(primary.copy(alpha = 0.08f))
                        .padding(horizontal = 8.dp, vertical = 4.dp),
                )
            }
        }
        Text(desc, color = secondary.copy(alpha = alpha), fontSize = 12.sp, lineHeight = 18.sp, modifier = Modifier.padding(top = 6.dp))
        Text(foot, color = secondary.copy(alpha = alpha), fontSize = 10.sp, lineHeight = 15.sp, modifier = Modifier.padding(top = 6.dp))
    }
}

@Composable
private fun RuleChoiceCard(
    title: String,
    desc: String,
    selected: Boolean,
    accent: Color,
    onClick: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val shape = RoundedCornerShape(18.dp)
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .clip(shape)
            .background(if (selected) Color(palette.primary).copy(alpha = 0.12f) else primary.copy(alpha = 0.05f))
            .border(
                width = if (selected) 1.5.dp else 1.dp,
                color = if (selected) accent.copy(alpha = 0.85f) else primary.copy(alpha = 0.12f),
                shape = shape,
            )
            .clickable(role = Role.RadioButton, onClick = onClick)
            .padding(horizontal = 15.dp, vertical = 12.dp),
    ) {
        Text(
            (if (selected) "● " else "○ ") + title,
            color = if (selected) accent else primary,
            fontSize = 14.sp,
            fontWeight = FontWeight.SemiBold,
        )
        Text(desc, color = secondary, fontSize = 12.sp, lineHeight = 18.sp, modifier = Modifier.padding(top = 4.dp))
    }
}

@Composable
private fun ScheduleChoiceCard(
    title: String,
    desc: String,
    selected: Boolean,
    accent: Color,
    primary: Color,
    secondary: Color,
    modifier: Modifier = Modifier,
    onClick: () -> Unit,
) {
    val shape = RoundedCornerShape(16.dp)
    Column(
        modifier = modifier
            .clip(shape)
            .background(if (selected) accent.copy(alpha = 0.12f) else primary.copy(alpha = 0.04f))
            .border(
                width = if (selected) 1.5.dp else 1.dp,
                color = if (selected) accent.copy(alpha = 0.75f) else primary.copy(alpha = 0.11f),
                shape = shape,
            )
            .clickable(role = Role.RadioButton, onClick = onClick)
            .padding(horizontal = 12.dp, vertical = 11.dp),
    ) {
        Text(title, color = if (selected) accent else primary, fontSize = 13.sp, fontWeight = FontWeight.SemiBold)
        Text(desc, color = secondary, fontSize = 10.sp, lineHeight = 15.sp, modifier = Modifier.padding(top = 3.dp))
    }
}

@Composable
private fun RuleLine(text: String) {
    val secondary = Color(LocalCatClawPalette.current.textSecondary)
    Row(modifier = Modifier.padding(vertical = 4.dp), verticalAlignment = Alignment.Top) {
        Text("•", color = Color(highlightOnGlassCard(LocalCatClawPalette.current)), fontSize = 12.sp)
        Spacer(Modifier.width(7.dp))
        Text(text, color = secondary, fontSize = 12.sp, lineHeight = 18.sp)
    }
}

@Composable
private fun ReviewRow(label: String, value: String) {
    val secondary = Color(LocalCatClawPalette.current.textSecondary)
    val primary = Color(LocalCatClawPalette.current.textPrimary)
    Row(modifier = Modifier.fillMaxWidth().padding(vertical = 5.dp), verticalAlignment = Alignment.Top) {
        Text(label, color = secondary, fontSize = 11.sp, modifier = Modifier.width(56.dp))
        Text(value, color = primary, fontSize = 12.sp, lineHeight = 18.sp, modifier = Modifier.weight(1f))
    }
}

@Composable
private fun ConflictContent(
    conflict: SyncConflict,
    applyAll: Boolean,
    onApplyAll: (Boolean) -> Unit,
) {
    val secondary = Color(LocalCatClawPalette.current.textSecondary)
    val primary = Color(LocalCatClawPalette.current.textPrimary)
    Text("同名文件需要你决定怎么处理：", color = primary, fontSize = 13.sp)
    Text(
        "${conflict.mountLabel.ifBlank { "同步目录" }}/${conflict.relativePath}",
        color = primary,
        fontSize = 12.sp,
        lineHeight = 18.sp,
        modifier = Modifier.padding(top = 6.dp),
    )
    Text(
        "手机 ${formatBytes(conflict.local.size)} · NAS ${formatBytes(conflict.remote.size)}",
        color = secondary,
        fontSize = 11.sp,
        modifier = Modifier.padding(top = 4.dp),
    )
    Text(
        "「覆盖」用当前方向的源文件替换目标；「保留目标」保留目标现状并记为已同步；「跳过」本次不动，保留两份下次再问。",
        color = secondary,
        fontSize = 11.sp,
        lineHeight = 17.sp,
        modifier = Modifier.padding(top = 6.dp),
    )
    Spacer(Modifier.height(8.dp))
    GlassSwitch(
        label = "本次全部按此处理",
        checked = applyAll,
        onChange = onApplyAll,
    )
}

@Composable
private fun SyncRunProgress(progress: SyncProgress?, cancelling: Boolean) {
    val primary = Color(LocalCatClawPalette.current.textPrimary)
    val secondary = Color(LocalCatClawPalette.current.textSecondary)
    val fraction = progress?.fraction
    if (fraction != null) {
        LinearProgressIndicator(
            progress = { fraction },
            modifier = Modifier.fillMaxWidth().height(6.dp).clip(RoundedCornerShape(999.dp)),
            color = Color(highlightOnGlassCard(LocalCatClawPalette.current)),
            trackColor = primary.copy(alpha = 0.12f),
        )
    } else {
        LinearProgressIndicator(
            modifier = Modifier.fillMaxWidth().height(6.dp).clip(RoundedCornerShape(999.dp)),
            color = Color(highlightOnGlassCard(LocalCatClawPalette.current)),
            trackColor = primary.copy(alpha = 0.12f),
        )
    }
    Spacer(Modifier.height(10.dp))
    Text(
        text = when (progress?.phase) {
            SyncPhase.PREPARING -> "正在准备同步…"
            SyncPhase.LISTING -> "正在读取手机与 NAS 目录…"
            SyncPhase.PLANNING -> "正在比较差异（首次只合并）…"
            SyncPhase.TRANSFERRING -> "正在传输，校验通过后才会释放手机文件…"
            SyncPhase.FINALIZING -> "正在写入同步索引…"
            SyncPhase.DONE -> "同步完成"
            SyncPhase.CANCELLED -> "同步已取消"
            else -> "正在安全检查与同步…"
        },
        color = primary,
        fontSize = 13.sp,
    )
    progress?.let { p ->
        Text(
            "上传 ${p.uploaded} · 下载 ${p.downloaded} · 释放 ${p.freed} · 跳过 ${p.skipped} · 失败 ${p.failed}",
            color = secondary,
            fontSize = 11.sp,
            lineHeight = 17.sp,
            modifier = Modifier.padding(top = 6.dp),
        )
        p.currentPath?.takeIf { it.isNotBlank() }?.let { path ->
            Text(
                path,
                color = secondary,
                fontSize = 10.sp,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.padding(top = 6.dp),
            )
        }
    }
    Text(
        "自动同步只新增、更新和下载，不删除 NAS 文件。你可以取消本次同步。",
        color = secondary,
        fontSize = 11.sp,
        lineHeight = 17.sp,
        modifier = Modifier.padding(top = 8.dp),
    )
}

/* ── 纯函数/格式化 ─────────────────────────────────────────────────────── */

private fun defaultPlanDraft(connectionId: Int): SyncPairEntity = SyncPairEntity(
    name = "手机音乐备份",
    connectionId = connectionId,
    localRootUri = "",
    remoteRootPath = "/Music/手机备份",
    autoEnabled = true,
    authority = SyncPairEntity.AUTHORITY_LOCAL,
    intervalMinutes = SyncPairEntity.INTERVAL_DAILY,
    wifiOnly = true,
    sourceMode = SyncPairEntity.SOURCE_LIBRARY,
    freeLocalSpace = false,
    mode = SyncPairEntity.MODE_BACKUP,
    chargingOnly = false,
    audioOnly = true,
    skipHidden = true,
)

private fun defaultNameFor(draft: SyncPairEntity, mode: Int): String {
    val current = draft.name
    if (current.isBlank() || current == "手机音乐备份" || current == "NAS 音乐下载") {
        return if (mode == SyncPairEntity.MODE_DOWNLOAD) "NAS 音乐下载" else "手机音乐备份"
    }
    return current
}

private fun defaultRemoteFor(draft: SyncPairEntity, mode: Int): String {
    val current = draft.remoteRootPath
    if (current.isBlank() || current == "/Music/手机备份" || current == "/Music/收藏") {
        return if (mode == SyncPairEntity.MODE_DOWNLOAD) "/Music/收藏" else "/Music/手机备份"
    }
    return current
}

private fun validateStep(
    step: Int,
    draft: SyncPairEntity,
    profiles: List<ConnectionProfile>,
): String? = when (step) {
    1 -> if (draft.mode == SyncPairEntity.MODE_TWOWAY) "双向同步暂未支持" else null
    2 -> when {
        profiles.none { it.id == draft.connectionId } -> "请选择 WebDAV 连接"
        draft.remoteRootPath.isBlank() -> "请填写或选择 NAS 目录"
        draft.mode == SyncPairEntity.MODE_DOWNLOAD && draft.rootPaths().isEmpty() -> "请选择下载到哪个手机文件夹"
        draft.mode == SyncPairEntity.MODE_BACKUP &&
            draft.sourceMode == SyncPairEntity.SOURCE_FOLDERS &&
            draft.rootPaths().isEmpty() -> "请选择至少一个手机文件夹"
        else -> null
    }
    5 -> if (draft.name.isBlank()) "请填写方案名称" else null
    else -> null
}

private fun normalizeSyncRemotePath(path: String): String {
    val trimmed = path.trim().replace('\\', '/')
    if (trimmed.isEmpty()) return "/"
    val normalized = trimmed.replace(Regex("/+"), "/").let { if (it.startsWith("/")) it else "/$it" }
    return normalized.trimEnd('/').ifEmpty { "/" }
}

private fun modeLabel(pair: SyncPairEntity): String = when {
    pair.mode == SyncPairEntity.MODE_DOWNLOAD -> "从 NAS 下载"
    pair.mode == SyncPairEntity.MODE_TWOWAY -> "双向同步（待支持）"
    else -> "备份到 NAS"
}

private fun modeHero(pair: SyncPairEntity): String = when {
    pair.mode == SyncPairEntity.MODE_DOWNLOAD -> "NAS → 手机"
    pair.mode == SyncPairEntity.MODE_TWOWAY -> "待支持"
    else -> "手机 → NAS"
}

private fun routeLabel(pair: SyncPairEntity, profile: ConnectionProfile?): String {
    val nas = "${profile?.name ?: "NAS"} ${pair.remoteRootPath.ifBlank { "（未选目录）" }}"
    return if (pair.mode == SyncPairEntity.MODE_DOWNLOAD) {
        "$nas → ${if (pair.rootPaths().isEmpty()) "手机文件夹（未选择）" else pair.rootPaths().joinToString("、") { rootDisplayName(it).ifBlank { it } }}"
    } else if (pair.isLibrarySource) {
        "手机音乐库 → $nas"
    } else {
        "手机文件夹（${pair.rootPaths().size} 个）→ $nas"
    }
}

private fun localSourceLabel(pair: SyncPairEntity, localSongCount: Int): String = when {
    pair.mode == SyncPairEntity.MODE_DOWNLOAD -> "下载到手机文件夹（${pair.rootPaths().size} 个）"
    pair.isLibrarySource -> "手机音乐库（$localSongCount 首本地歌曲）"
    else -> "手机文件夹（${pair.rootPaths().size} 个）"
}

private fun scheduleLabel(pair: SyncPairEntity): String {
    if (!pair.autoEnabled) return "仅手动"
    return when (pair.intervalMinutes) {
        SyncPairEntity.INTERVAL_ON_NEW_SONG -> "新歌入库后"
        SyncPairEntity.INTERVAL_WEEKLY -> "每周"
        SyncPairEntity.INTERVAL_MONTHLY -> "每月"
        else -> "每天"
    }
}

private fun conditionsSuffix(pair: SyncPairEntity): String {
    if (!pair.autoEnabled) return ""
    val conditions = ArrayList<String>()
    if (pair.wifiOnly) conditions += "仅 Wi-Fi"
    if (pair.chargingOnly) conditions += "仅充电"
    return if (conditions.isEmpty()) " · 任意网络" else " · " + conditions.joinToString(" + ")
}

private fun storageLabel(pair: SyncPairEntity): String = when {
    pair.mode == SyncPairEntity.MODE_DOWNLOAD -> "离线下载"
    pair.mode == SyncPairEntity.MODE_BACKUP && pair.isLibrarySource && pair.freeLocalSpace -> "释放手机空间 · 云端索引"
    else -> "保留手机原文件"
}

private fun filterLabel(pair: SyncPairEntity): String =
    (if (pair.audioOnly) "仅音频" else "全部文件") + " · " +
        (if (pair.skipHidden) "跳过隐藏文件" else "包含隐藏文件")

private fun formatSyncTime(ms: Long): String =
    if (ms <= 0) "尚未同步" else SimpleDateFormat("yyyy-MM-dd HH:mm", Locale.getDefault()).format(Date(ms))

private fun formatBytes(bytes: Long): String {
    if (bytes <= 0) return "0 B"
    val units = arrayOf("B", "KB", "MB", "GB", "TB")
    var value = bytes.toDouble()
    var index = 0
    while (value >= 1024 && index < units.size - 1) {
        value /= 1024
        index++
    }
    return if (index == 0) "${bytes} B" else String.format(Locale.US, "%.1f %s", value, units[index])
}
