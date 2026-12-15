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
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.music.kt.R
import com.catclaw.music.kt.core.model.ConnectionProfile
import com.catclaw.music.kt.data.db.sync.SyncPairEntity
import com.catclaw.music.kt.data.sync.SyncConflict
import com.catclaw.music.kt.data.sync.SyncConflictChoice
import com.catclaw.music.kt.data.sync.SyncConflictReason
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
import com.catclaw.music.kt.ui.permission.LocalNetworkPermissionBanner
import com.catclaw.music.kt.ui.permission.rememberLocalNetworkPermission
import com.catclaw.music.kt.ui.theme.GlassChip
import com.catclaw.music.kt.ui.theme.GlassSwitch
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.glassCard
import com.catclaw.music.kt.ui.theme.highlightOnGlassCard
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import kotlin.math.roundToInt

/**
 * 设置 → 音源 → 网络同步。
 *
 * 只在这里管理「同步对」：本机文件夹（可多个）、WebDAV 目录、权威源、自动同步开关。
 * 不在网络音频服务页面内，连接管理和文件同步是两件事。
 */
@Composable
fun NetworkSyncScreen(
    onBack: () -> Unit,
    onOpenRemote: () -> Unit = {},
    viewModel: NetworkSyncViewModel = hiltViewModel(),
) {
    val palette = LocalCatClawPalette.current
    val context = LocalContext.current
    val profiles by viewModel.webDavProfiles.collectAsStateWithLifecycle()
    val pairs by viewModel.pairs.collectAsStateWithLifecycle()
    val localSongCount by viewModel.localSongCount.collectAsStateWithLifecycle()

    var editing by remember { mutableStateOf(false) }
    // 旋转屏幕时 ViewModel 里的同步还在跑；弹层必须能重建，否则冲突询问没有界面可答。
    var manualPairId by rememberSaveable { mutableStateOf<Long?>(null) }
    var manualDirection by rememberSaveable { mutableStateOf(SyncDirection.LOCAL_TO_REMOTE) }
    var manualDelete by rememberSaveable { mutableStateOf(SyncDeletePolicy.MIRROR) }
    var manualConflictPolicy by rememberSaveable { mutableStateOf(SyncConflictPolicy.ASK) }
    var conflictApplyAll by rememberSaveable { mutableStateOf(false) }
    val syncState by viewModel.syncState.collectAsStateWithLifecycle()
    var draft by remember {
        mutableStateOf(SyncPairEntity(name = "", connectionId = 0, localRootUri = "", remoteRootPath = ""))
    }
    var pendingDelete by remember { mutableStateOf<SyncPairEntity?>(null) }
    val manualPair = remember(pairs, manualPairId) { pairs.firstOrNull { it.id == manualPairId } }

    BackHandler(enabled = editing) { editing = false }

    LaunchedEffect(syncState.message, syncState.error) {
        val text = syncState.error ?: syncState.message ?: return@LaunchedEffect
        Toast.makeText(context, text, Toast.LENGTH_LONG).show()
    }

    // 处理完一个冲突，弹层会换成下一个文件；「本次全部」要重置，避免误用上一次的选择。
    LaunchedEffect(syncState.conflict) { conflictApplyAll = false }

    if (editing) {
        SyncPairEditor(
            draft = draft,
            profiles = profiles,
            viewModel = viewModel,
            onDraft = { draft = it },
            onBack = { editing = false },
            onSave = {
                val missingSource = !draft.isLibrarySource && draft.rootPaths().isEmpty()
                if (draft.connectionId == 0 || missingSource || draft.remoteRootPath.isBlank()) {
                    Toast.makeText(context, R.string.network_sync_incomplete, Toast.LENGTH_SHORT).show()
                } else {
                    viewModel.save(draft.copy(remoteRootPath = normalizeRemotePath(draft.remoteRootPath))) {
                        Toast.makeText(context, R.string.network_sync_saved, Toast.LENGTH_SHORT).show()
                        editing = false
                    }
                }
            },
            onDelete = if (draft.id > 0) {
                { pendingDelete = draft }
            } else null,
            localSongCount = localSongCount,
        )
    } else {
        NetworkSyncHome(
            profiles = profiles,
            pairs = pairs,
            onBack = onBack,
            onOpenRemote = onOpenRemote,
            onAdd = {
                draft = SyncPairEntity(
                    name = "音乐库",
                    connectionId = profiles.firstOrNull()?.id ?: 0,
                    localRootUri = "",
                    remoteRootPath = "",
                )
                editing = true
            },
            onEdit = {
                draft = it
                editing = true
            },
            onAuto = { pair, enabled -> viewModel.setAutoEnabled(pair, enabled) },
            onManual = { pair ->
                viewModel.clearSyncState()
                manualPairId = pair.id
                manualDirection = if (pair.isLibrarySource || pair.authority == SyncPairEntity.AUTHORITY_LOCAL) {
                    SyncDirection.LOCAL_TO_REMOTE
                } else {
                    SyncDirection.REMOTE_TO_LOCAL
                }
                manualDelete = if (pair.isLibrarySource) SyncDeletePolicy.KEEP else SyncDeletePolicy.MIRROR
                manualConflictPolicy = SyncConflictPolicy.ASK
                conflictApplyAll = false
            },
        )
    }

    manualPair?.let { pair ->
        val conflict = syncState.conflict
        androidx.compose.material3.AlertDialog(
            onDismissRequest = {
                if (!syncState.running) {
                    manualPairId = null
                    viewModel.clearSyncState()
                }
            },
            title = {
                Text(
                    stringResource(
                        if (conflict != null) R.string.network_sync_conflict_title else R.string.network_sync_manual,
                    ),
                )
            },
            text = {
                when {
                    conflict != null -> ConflictBody(
                        conflict = conflict,
                        progress = syncState.progress,
                        applyAll = conflictApplyAll,
                        onApplyAll = { conflictApplyAll = it },
                    )

                    syncState.running -> SyncProgressBody(
                        progress = syncState.progress,
                        cancelling = syncState.cancelling,
                    )

                    else -> ManualSyncConfigBody(
                        pair = pair,
                        direction = manualDirection,
                        onDirection = { manualDirection = it },
                        deletePolicy = manualDelete,
                        onDeletePolicy = { manualDelete = it },
                        conflictPolicy = manualConflictPolicy,
                        onConflictPolicy = { manualConflictPolicy = it },
                        error = syncState.error,
                        message = syncState.message,
                    )
                }
            },
            confirmButton = {
                when {
                    conflict != null -> PillButton(
                        label = stringResource(R.string.network_sync_conflict_overwrite_action),
                        filled = true,
                    ) {
                        viewModel.resolveConflict(SyncConflictChoice.OVERWRITE, conflictApplyAll)
                    }

                    syncState.running -> PillButton(
                        label = stringResource(
                            if (syncState.cancelling) {
                                R.string.network_sync_cancelling
                            } else {
                                R.string.network_sync_syncing
                            },
                        ),
                        filled = true,
                        enabled = false,
                    ) {}

                    else -> PillButton(
                        label = stringResource(R.string.network_sync_start),
                        filled = true,
                    ) {
                        viewModel.sync(
                            pair = pair,
                            direction = manualDirection,
                            deletePolicy = manualDelete,
                            conflictPolicy = manualConflictPolicy,
                        ) { manualPairId = null }
                    }
                }
            },
            dismissButton = {
                when {
                    conflict != null -> Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        PillButton(
                            label = stringResource(R.string.network_sync_conflict_keep_action),
                            filled = false,
                        ) {
                            viewModel.resolveConflict(SyncConflictChoice.KEEP_TARGET, conflictApplyAll)
                        }
                        PillButton(
                            label = stringResource(R.string.network_sync_conflict_skip_action),
                            filled = false,
                        ) {
                            viewModel.resolveConflict(SyncConflictChoice.SKIP, conflictApplyAll)
                        }
                    }

                    syncState.running -> PillButton(
                        label = stringResource(R.string.network_sync_cancel_sync),
                        filled = false,
                        enabled = !syncState.cancelling,
                    ) {
                        viewModel.cancelSync()
                    }

                    else -> PillButton(stringResource(R.string.Cancel), filled = false) {
                        manualPairId = null
                        viewModel.clearSyncState()
                    }
                }
            },
            containerColor = Color(palette.backgroundStops.last().argb),
        )
    }

    pendingDelete?.let { pair ->
        androidx.compose.material3.AlertDialog(
            onDismissRequest = { pendingDelete = null },
            title = { Text(stringResource(R.string.network_sync_title)) },
            text = { Text(stringResource(R.string.network_sync_delete_confirm)) },
            confirmButton = {
                PillButton(stringResource(R.string.network_sync_delete), filled = true) {
                    viewModel.delete(pair) {
                        pendingDelete = null
                        editing = false
                        Toast.makeText(context, R.string.network_sync_deleted, Toast.LENGTH_SHORT).show()
                    }
                }
            },
            dismissButton = {
                PillButton(stringResource(R.string.Cancel), filled = false) { pendingDelete = null }
            },
            containerColor = Color(palette.backgroundStops.last().argb),
        )
    }
}

@Composable
private fun ManualSyncConfigBody(
    pair: SyncPairEntity,
    direction: SyncDirection,
    onDirection: (SyncDirection) -> Unit,
    deletePolicy: SyncDeletePolicy,
    onDeletePolicy: (SyncDeletePolicy) -> Unit,
    conflictPolicy: SyncConflictPolicy,
    onConflictPolicy: (SyncConflictPolicy) -> Unit,
    error: String?,
    message: String?,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val library = pair.isLibrarySource
    val roots = pair.rootPaths()
    val first = roots.firstOrNull()?.let { rootDisplayName(it).ifBlank { it } }.orEmpty()
    val rootSummary = if (library) {
        stringResource(R.string.network_sync_source_library)
    } else if (roots.size <= 1) {
        first
    } else {
        stringResource(R.string.network_sync_folder_summary, first, roots.size)
    }
    Column(
        modifier = Modifier
            .heightIn(max = 430.dp)
            .verticalScroll(rememberScrollState()),
    ) {
        Text(
            text = pair.name.ifBlank { stringResource(R.string.network_sync_manual) },
            fontSize = 14.sp,
            fontWeight = FontWeight.SemiBold,
            color = primary,
        )
        Text(
            text = stringResource(
                R.string.network_sync_pair_summary,
                rootSummary,
                pair.remoteRootPath.ifBlank { "/" },
            ),
            fontSize = 11.sp,
            color = secondary,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(top = 2.dp, bottom = 10.dp),
        )
        Text(
            stringResource(R.string.network_sync_manual_hint),
            fontSize = 12.sp,
            color = secondary,
        )
        Spacer(Modifier.height(12.dp))
        Text(stringResource(R.string.network_sync_direction), fontSize = 12.sp, color = secondary)
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.padding(top = 6.dp)) {
            GlassChip(
                label = stringResource(R.string.network_sync_local_to_remote),
                selected = direction == SyncDirection.LOCAL_TO_REMOTE,
                onClick = { onDirection(SyncDirection.LOCAL_TO_REMOTE) },
            )
            if (!library) {
                GlassChip(
                    label = stringResource(R.string.network_sync_remote_to_local),
                    selected = direction == SyncDirection.REMOTE_TO_LOCAL,
                    onClick = { onDirection(SyncDirection.REMOTE_TO_LOCAL) },
                )
            }
        }
        if (library) {
            Text(
                text = stringResource(R.string.network_sync_library_manual_hint),
                fontSize = 11.sp,
                color = secondary,
                lineHeight = 16.sp,
                modifier = Modifier.padding(top = 6.dp),
            )
        }
        if (pair.freeLocalSpace && direction == SyncDirection.LOCAL_TO_REMOTE) {
            Text(
                text = stringResource(R.string.network_sync_free_space_manual_hint),
                fontSize = 11.sp,
                color = Color(0xFFFFB86B),
                lineHeight = 16.sp,
                modifier = Modifier.padding(top = 6.dp),
            )
        }
        Spacer(Modifier.height(12.dp))
        Text(stringResource(R.string.network_sync_delete_policy), fontSize = 12.sp, color = secondary)
        if (library) {
            Text(
                text = stringResource(R.string.network_sync_library_delete_hint),
                fontSize = 11.sp,
                color = secondary,
                lineHeight = 16.sp,
                modifier = Modifier.padding(top = 6.dp),
            )
        } else {
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.padding(top = 6.dp)) {
                GlassChip(
                    label = stringResource(R.string.network_sync_delete_keep),
                    selected = deletePolicy == SyncDeletePolicy.KEEP,
                    onClick = { onDeletePolicy(SyncDeletePolicy.KEEP) },
                )
                GlassChip(
                    label = stringResource(R.string.network_sync_delete_mirror),
                    selected = deletePolicy == SyncDeletePolicy.MIRROR,
                    onClick = { onDeletePolicy(SyncDeletePolicy.MIRROR) },
                )
            }
        }
        Spacer(Modifier.height(12.dp))
        Text(stringResource(R.string.network_sync_conflict_policy), fontSize = 12.sp, color = secondary)
        FlowRow(
            modifier = Modifier
                .fillMaxWidth()
                .padding(top = 6.dp),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            GlassChip(
                label = stringResource(R.string.network_sync_conflict_ask),
                selected = conflictPolicy == SyncConflictPolicy.ASK,
                onClick = { onConflictPolicy(SyncConflictPolicy.ASK) },
            )
            GlassChip(
                label = stringResource(R.string.network_sync_conflict_overwrite),
                selected = conflictPolicy == SyncConflictPolicy.OVERWRITE,
                onClick = { onConflictPolicy(SyncConflictPolicy.OVERWRITE) },
            )
            GlassChip(
                label = stringResource(R.string.network_sync_conflict_keep),
                selected = conflictPolicy == SyncConflictPolicy.KEEP,
                onClick = { onConflictPolicy(SyncConflictPolicy.KEEP) },
            )
            GlassChip(
                label = stringResource(R.string.network_sync_conflict_skip),
                selected = conflictPolicy == SyncConflictPolicy.SKIP,
                onClick = { onConflictPolicy(SyncConflictPolicy.SKIP) },
            )
        }
        Text(
            text = stringResource(R.string.network_sync_conflict_hint),
            fontSize = 11.sp,
            color = secondary,
            lineHeight = 16.sp,
            modifier = Modifier.padding(top = 6.dp),
        )
        error?.takeIf { it.isNotBlank() }?.let {
            Text(
                text = it,
                fontSize = 11.sp,
                color = Color(0xFFFF9C9C),
                modifier = Modifier.padding(top = 10.dp),
            )
        }
        message?.takeIf { it.isNotBlank() }?.let {
            Text(
                text = it,
                fontSize = 11.sp,
                color = Color(highlightOnGlassCard(palette)),
                modifier = Modifier.padding(top = 10.dp),
            )
        }
    }
}

@Composable
private fun ConflictBody(
    conflict: SyncConflict,
    progress: SyncProgress?,
    applyAll: Boolean,
    onApplyAll: (Boolean) -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    Column(
        modifier = Modifier
            .heightIn(max = 430.dp)
            .verticalScroll(rememberScrollState()),
    ) {
        SyncProgressLine(progress, compact = true)
        Spacer(Modifier.height(10.dp))
        Text(
            text = conflict.relativePath,
            fontSize = 14.sp,
            fontWeight = FontWeight.SemiBold,
            color = primary,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
        )
        if (conflict.mountLabel.isNotBlank()) {
            Text(
                text = conflict.mountLabel,
                fontSize = 10.sp,
                color = secondary,
                modifier = Modifier.padding(top = 2.dp),
            )
        }
        Text(
            text = stringResource(
                if (conflict.direction == SyncDirection.LOCAL_TO_REMOTE) {
                    R.string.network_sync_local_to_remote
                } else {
                    R.string.network_sync_remote_to_local
                },
            ),
            fontSize = 10.sp,
            color = secondary,
            modifier = Modifier.padding(top = 2.dp),
        )
        Text(
            text = stringResource(conflictReasonRes(conflict.reason)),
            fontSize = 12.sp,
            color = secondary,
            lineHeight = 17.sp,
            modifier = Modifier.padding(top = 8.dp),
        )
        Spacer(Modifier.height(10.dp))
        ConflictSide(
            tag = stringResource(R.string.network_sync_conflict_local),
            bytes = conflict.local.size,
            modifiedSeconds = conflict.local.modifiedSeconds,
        )
        Spacer(Modifier.height(6.dp))
        ConflictSide(
            tag = stringResource(R.string.network_sync_conflict_remote),
            bytes = conflict.remote.size,
            modifiedSeconds = conflict.remote.modifiedSeconds,
        )
        Spacer(Modifier.height(12.dp))
        GlassChip(
            label = stringResource(R.string.network_sync_conflict_apply_all),
            selected = applyAll,
            onClick = { onApplyAll(!applyAll) },
        )
        Text(
            text = stringResource(R.string.network_sync_conflict_action_hint),
            fontSize = 10.sp,
            color = secondary,
            lineHeight = 15.sp,
            modifier = Modifier.padding(top = 6.dp),
        )
    }
}

@Composable
private fun ConflictSide(tag: String, bytes: Long, modifiedSeconds: Long) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    Row(verticalAlignment = Alignment.CenterVertically) {
        Box(
            modifier = Modifier
                .widthIn(min = 42.dp)
                .clip(RoundedCornerShape(7.dp))
                .background(Color(palette.primary).copy(alpha = 0.10f))
                .padding(horizontal = 8.dp, vertical = 3.dp),
            contentAlignment = Alignment.Center,
        ) {
            Text(tag, fontSize = 10.sp, fontWeight = FontWeight.Bold, color = secondary, maxLines = 1)
        }
        Spacer(Modifier.width(8.dp))
        Text(
            text = buildString {
                append(sizeLabel(bytes))
                if (modifiedSeconds > 0) {
                    append(" · ")
                    append(syncTimeLabel(modifiedSeconds * 1000L))
                }
            },
            fontSize = 12.sp,
            color = primary,
        )
    }
}

@Composable
private fun SyncProgressBody(progress: SyncProgress?, cancelling: Boolean) {
    Column {
        SyncProgressLine(progress, compact = false)
        if (cancelling) {
            Text(
                text = stringResource(R.string.network_sync_cancelling),
                fontSize = 10.sp,
                color = Color(LocalCatClawPalette.current.textSecondary),
                modifier = Modifier.padding(top = 5.dp),
            )
        }
    }
}

@Composable
private fun SyncProgressLine(progress: SyncProgress?, compact: Boolean) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val value = progress ?: SyncProgress()
    val fraction = value.fraction
    val percent = fraction?.let { "${(it * 100).roundToInt()}%" }

    Row(verticalAlignment = Alignment.CenterVertically) {
        Text(
            text = stringResource(phaseRes(value.phase)),
            fontSize = if (compact) 11.sp else 13.sp,
            fontWeight = FontWeight.SemiBold,
            color = primary,
            modifier = Modifier.weight(1f),
        )
        if (percent != null) {
            Text(percent, fontSize = if (compact) 11.sp else 13.sp, fontWeight = FontWeight.Bold, color = Color(highlightOnGlassCard(palette)))
        }
    }
    Spacer(Modifier.height(7.dp))
    if (fraction != null) {
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .height(if (compact) 4.dp else 6.dp)
                .clip(RoundedCornerShape(3.dp))
                .background(Color(palette.textPrimary).copy(alpha = 0.10f)),
        ) {
            Box(
                modifier = Modifier
                    .fillMaxHeight()
                    .fillMaxWidth(fraction)
                    .background(Color(highlightOnGlassCard(palette))),
            )
        }
    } else {
        LinearProgressIndicator(
            modifier = Modifier
                .fillMaxWidth()
                .height(if (compact) 4.dp else 6.dp)
                .clip(RoundedCornerShape(3.dp)),
            color = Color(highlightOnGlassCard(palette)),
            trackColor = Color(palette.textPrimary).copy(alpha = 0.10f),
        )
    }
    if (value.total > 0) {
        Text(
            text = "${value.completed}/${value.total}" +
                if (value.bytesTotal > 0) " · ${sizeLabel(value.bytesDone)} / ${sizeLabel(value.bytesTotal)}" else "",
            fontSize = 10.sp,
            color = secondary,
            modifier = Modifier.padding(top = 5.dp),
        )
    }
    value.currentPath?.takeIf { it.isNotBlank() }?.let { path ->
        Text(
            text = path,
            fontSize = 10.sp,
            color = secondary,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(top = 2.dp),
        )
    }
    if (!compact || value.uploaded + value.downloaded + value.skipped + value.kept + value.failed + value.freed > 0) {
        Text(
            text = stringResource(
                R.string.network_sync_progress_counts,
                value.uploaded,
                value.downloaded,
                value.skipped,
                value.kept,
                value.failed,
                value.freed,
            ),
            fontSize = 10.sp,
            color = secondary,
            modifier = Modifier.padding(top = 3.dp),
        )
    }
}

@Composable
private fun NetworkSyncHome(
    profiles: List<ConnectionProfile>,
    pairs: List<SyncPairEntity>,
    onBack: () -> Unit,
    onOpenRemote: () -> Unit,
    onAdd: () -> Unit,
    onEdit: (SyncPairEntity) -> Unit,
    onAuto: (SyncPairEntity, Boolean) -> Unit,
    onManual: (SyncPairEntity) -> Unit,
) {
    val secondary = Color(LocalCatClawPalette.current.textSecondary)
    // 网络同步的远端就是 NAS 上的 WebDAV：Android 17 起没「本地网络」权限会一直连接超时
    val localNetwork = rememberLocalNetworkPermission()

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 16.dp),
    ) {
        Spacer(Modifier.height(8.dp))
        SubHeader(title = stringResource(R.string.network_sync_title), onBack = onBack)
        Spacer(Modifier.height(4.dp))
        Text(
            text = stringResource(R.string.network_sync_manual_desc),
            fontSize = 12.sp,
            color = secondary,
            modifier = Modifier.padding(horizontal = 4.dp, vertical = 8.dp),
        )

        if (localNetwork.needsPermission) {
            LocalNetworkPermissionBanner(state = localNetwork)
            Spacer(Modifier.height(12.dp))
        }

        if (profiles.isEmpty()) {
            SectionCard(title = stringResource(R.string.network_sync_requires_webdav_title)) {
                Text(
                    text = stringResource(R.string.network_sync_requires_webdav_desc),
                    fontSize = 13.sp,
                    color = secondary,
                    lineHeight = 20.sp,
                )
                Spacer(Modifier.height(12.dp))
                PillButton(stringResource(R.string.network_sync_open_remote), filled = true, onClick = onOpenRemote)
            }
            Spacer(Modifier.height(24.dp))
            return@Column
        }

        if (pairs.isEmpty()) {
            SectionCard(title = stringResource(R.string.network_sync_empty_title)) {
                Text(
                    text = stringResource(R.string.network_sync_empty_desc),
                    fontSize = 13.sp,
                    color = secondary,
                    lineHeight = 20.sp,
                )
                Spacer(Modifier.height(12.dp))
                PillButton(stringResource(R.string.network_sync_add_pair), filled = true, onClick = onAdd)
            }
        } else {
            pairs.forEach { pair ->
                SyncPairCard(
                    pair = pair,
                    profileName = profiles.firstOrNull { it.id == pair.connectionId }?.name
                        ?: stringResource(R.string.network_sync_no_connection),
                    onEdit = { onEdit(pair) },
                    onAuto = { onAuto(pair, it) },
                    onManual = { onManual(pair) },
                )
            }
            Spacer(Modifier.height(6.dp))
            PillButton(stringResource(R.string.network_sync_add_pair), filled = true, onClick = onAdd)
        }
        Spacer(Modifier.height(28.dp))
    }
}

@Composable
private fun SyncPairCard(
    pair: SyncPairEntity,
    profileName: String,
    onEdit: () -> Unit,
    onAuto: (Boolean) -> Unit,
    onManual: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val roots = pair.rootPaths()

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(bottom = 12.dp)
            .glassCard(palette = palette, corner = 24)
            .padding(14.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Box(
                modifier = Modifier
                    .size(38.dp)
                    .clip(RoundedCornerShape(12.dp))
                    .background(Color(palette.primary).copy(alpha = 0.16f)),
                contentAlignment = Alignment.Center,
            ) {
                Icon(
                    painter = painterResource(R.drawable.ic_nav_sync),
                    contentDescription = null,
                    tint = Color(palette.primaryLight),
                    modifier = Modifier.size(19.dp),
                )
            }
            Spacer(Modifier.size(11.dp))
            Column(Modifier.weight(1f)) {
                Text(pair.name.ifBlank { stringResource(R.string.network_sync_title) }, fontSize = 15.sp, fontWeight = FontWeight.SemiBold, color = primary)
                Text(profileName, fontSize = 11.sp, color = secondary, modifier = Modifier.padding(top = 2.dp))
            }
            PillButton(stringResource(R.string.network_sync_config), filled = false, onClick = onEdit)
        }

        Spacer(Modifier.height(10.dp))
        val library = pair.isLibrarySource
        val first = roots.firstOrNull()?.let { rootDisplayName(it).ifBlank { it } }.orEmpty()
        PathLine(
            tag = "L",
            text = if (library) {
                stringResource(R.string.network_sync_source_library)
            } else if (roots.size <= 1) {
                first
            } else {
                stringResource(R.string.network_sync_folder_summary, first, roots.size)
            },
            primary = primary,
            secondary = secondary,
        )
        Spacer(Modifier.height(5.dp))
        PathLine("R", pair.remoteRootPath.ifBlank { "/" }, primary, secondary)
        if (!library && roots.size > 1) {
            Spacer(Modifier.height(4.dp))
            Text(
                text = stringResource(
                    if (pair.layoutMode == SyncLayout.SUBFOLDERS) {
                        R.string.network_sync_layout_subfolders
                    } else {
                        R.string.network_sync_layout_merge
                    },
                ),
                fontSize = 10.sp,
                color = secondary,
                modifier = Modifier.padding(start = 25.dp),
            )
        }
        Spacer(Modifier.height(4.dp))
        val intervalText = when (pair.intervalMinutes) {
            SyncPairEntity.INTERVAL_ON_NEW_SONG -> stringResource(R.string.network_sync_interval_new_song)
            30 -> stringResource(R.string.network_sync_interval_30)
            360 -> stringResource(R.string.network_sync_interval_360)
            else -> stringResource(R.string.network_sync_interval_60)
        }
        var planText = if (pair.autoEnabled) {
            stringResource(R.string.network_sync_plan_interval, intervalText)
        } else {
            stringResource(R.string.network_sync_plan_off)
        }
        if (pair.autoEnabled && pair.wifiOnly) planText += " · " + stringResource(R.string.network_sync_wifi_only)
        if (pair.freeLocalSpace) planText += " · " + stringResource(R.string.network_sync_free_space_short)
        Text(
            text = planText,
            fontSize = 10.sp,
            color = secondary,
            modifier = Modifier.padding(start = 25.dp, top = 2.dp),
        )

        Spacer(Modifier.height(8.dp))
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(
                text = if (pair.lastSyncAt > 0) {
                    stringResource(R.string.network_sync_last_sync, syncTimeLabel(pair.lastSyncAt))
                } else {
                    stringResource(R.string.network_sync_never_synced)
                },
                fontSize = 11.sp,
                color = secondary,
                modifier = Modifier.weight(1f),
            )
            PillButton(stringResource(R.string.network_sync_manual_action), filled = false, onClick = onManual)
        }
        pair.lastResult?.takeIf { it.isNotBlank() }?.let { result ->
            Text(
                text = result,
                fontSize = 11.sp,
                color = Color(highlightOnGlassCard(palette)),
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.padding(top = 4.dp),
            )
        }
        GlassSwitch(
            label = stringResource(R.string.network_sync_auto),
            checked = pair.autoEnabled,
            onChange = onAuto,
            subtitle = stringResource(
                if (pair.authority == SyncPairEntity.AUTHORITY_LOCAL) {
                    R.string.network_sync_authority_local_hint
                } else {
                    R.string.network_sync_authority_remote_hint
                },
            ),
        )
    }
}

@Composable
private fun PathLine(tag: String, text: String, primary: Color, secondary: Color) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        Box(
            modifier = Modifier
                .size(18.dp)
                .clip(RoundedCornerShape(6.dp))
                .background(primary.copy(alpha = 0.07f)),
            contentAlignment = Alignment.Center,
        ) {
            Text(tag, fontSize = 8.sp, fontWeight = FontWeight.Bold, color = secondary)
        }
        Spacer(Modifier.size(7.dp))
        Text(text.ifBlank { "/" }, fontSize = 11.sp, color = secondary, maxLines = 1)
    }
}

@Composable
private fun SyncPairEditor(
    draft: SyncPairEntity,
    profiles: List<ConnectionProfile>,
    viewModel: NetworkSyncViewModel,
    onDraft: (SyncPairEntity) -> Unit,
    onBack: () -> Unit,
    onSave: () -> Unit,
    onDelete: (() -> Unit)?,
    localSongCount: Int = 0,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val roots = draft.rootPaths()
    val librarySource = draft.isLibrarySource

    var showLocalPicker by remember { mutableStateOf(false) }
    var showRemotePicker by remember { mutableStateOf(false) }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 16.dp),
    ) {
        Spacer(Modifier.height(8.dp))
        SubHeader(title = stringResource(R.string.network_sync_edit_pair), onBack = onBack)

        SectionCard(title = stringResource(R.string.network_sync_connection)) {
            if (profiles.isEmpty()) {
                Text(stringResource(R.string.network_sync_no_connection), color = secondary, fontSize = 13.sp)
            } else {
                profiles.forEach { profile ->
                    val selected = profile.id == draft.connectionId
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .padding(vertical = 3.dp)
                            .clip(RoundedCornerShape(12.dp))
                            .border(
                                width = 1.dp,
                                color = if (selected) Color(palette.primary).copy(alpha = 0.5f) else Color.Transparent,
                                shape = RoundedCornerShape(12.dp),
                            )
                            .background(if (selected) Color(palette.primary).copy(alpha = 0.10f) else Color.Transparent)
                            .clickable { onDraft(draft.copy(connectionId = profile.id)) }
                            .padding(horizontal = 10.dp, vertical = 9.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Text(
                            text = "WebDAV",
                            fontSize = 9.sp,
                            fontWeight = FontWeight.Bold,
                            color = Color(highlightOnGlassCard(palette)),
                            modifier = Modifier
                                .clip(RoundedCornerShape(5.dp))
                                .background(Color(palette.primary).copy(alpha = 0.12f))
                                .padding(horizontal = 5.dp, vertical = 3.dp),
                        )
                        Spacer(Modifier.size(8.dp))
                        Text(
                            text = profile.name,
                            fontSize = 13.sp,
                            color = primary,
                            modifier = Modifier.weight(1f),
                        )
                        if (selected) Text("✓", color = Color(highlightOnGlassCard(palette)), fontSize = 14.sp)
                    }
                }
            }
        }

        SectionCard(title = stringResource(R.string.network_sync_name)) {
            GlassField(
                value = draft.name,
                onValue = { onDraft(draft.copy(name = it)) },
                label = stringResource(R.string.network_sync_name),
            )
        }

        SectionCard(title = stringResource(R.string.network_sync_source)) {
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                GlassChip(
                    label = stringResource(R.string.network_sync_source_library),
                    selected = librarySource,
                    onClick = {
                        // 音乐库只做「本机 → NAS」，切到音乐库时权威源固定为本机。
                        onDraft(
                            draft.copy(
                                sourceMode = SyncPairEntity.SOURCE_LIBRARY,
                                authority = SyncPairEntity.AUTHORITY_LOCAL,
                            ),
                        )
                    },
                )
                GlassChip(
                    label = stringResource(R.string.network_sync_source_folders),
                    selected = !librarySource,
                    onClick = { onDraft(draft.copy(sourceMode = SyncPairEntity.SOURCE_FOLDERS)) },
                )
            }
            Text(
                text = if (librarySource) {
                    stringResource(R.string.network_sync_source_library_hint, localSongCount)
                } else {
                    stringResource(R.string.network_sync_source_folders_hint)
                },
                fontSize = 11.sp,
                color = secondary,
                lineHeight = 16.sp,
                modifier = Modifier.padding(top = 8.dp),
            )
            if (librarySource) {
                Text(
                    text = stringResource(R.string.network_sync_library_upload_only_hint),
                    fontSize = 11.sp,
                    color = secondary,
                    lineHeight = 16.sp,
                    modifier = Modifier.padding(top = 4.dp),
                )
            }
        }

        if (!librarySource) SectionCard(title = stringResource(R.string.network_sync_local_folders)) {
            if (roots.isEmpty()) {
                Text(
                    text = stringResource(R.string.network_sync_not_picked),
                    fontSize = 13.sp,
                    color = secondary,
                    modifier = Modifier.padding(bottom = 10.dp),
                )
            } else {
                roots.forEachIndexed { index, root ->
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .padding(vertical = 4.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Icon(
                            painter = painterResource(R.drawable.ic_nav_folder),
                            contentDescription = null,
                            tint = Color(highlightOnGlassCard(palette)),
                            modifier = Modifier.size(18.dp),
                        )
                        Spacer(Modifier.width(9.dp))
                        Column(Modifier.weight(1f)) {
                            Text(
                                text = rootDisplayName(root).ifBlank { root },
                                fontSize = 13.sp,
                                color = primary,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                            )
                            Text(
                                text = root,
                                fontSize = 10.sp,
                                color = secondary,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                            )
                        }
                        Text(
                            text = stringResource(R.string.network_sync_remove_folder),
                            fontSize = 12.sp,
                            color = Color(0xFFFF9C9C),
                            modifier = Modifier
                                .clickable {
                                    onDraft(draft.withRootPaths(roots.filterIndexed { i, _ -> i != index }))
                                }
                                .padding(horizontal = 6.dp, vertical = 4.dp),
                        )
                    }
                }
                Spacer(Modifier.height(8.dp))
            }
            PillButton(stringResource(R.string.network_sync_add_folder), filled = false) {
                showLocalPicker = true
            }
        }

        SectionCard(title = stringResource(R.string.network_sync_remote_folder)) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                GlassField(
                    value = draft.remoteRootPath,
                    onValue = { onDraft(draft.copy(remoteRootPath = it)) },
                    label = stringResource(R.string.network_sync_remote_hint),
                    modifier = Modifier.weight(1f),
                )
                PillButton(stringResource(R.string.network_sync_browse_remote), filled = false) {
                    showRemotePicker = true
                }
            }
        }

        if (!librarySource && roots.size > 1) {
            SectionCard(title = stringResource(R.string.network_sync_layout)) {
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    GlassChip(
                        label = stringResource(R.string.network_sync_layout_merge),
                        selected = draft.layoutMode == SyncLayout.MERGE,
                        onClick = { onDraft(draft.copy(layoutMode = SyncLayout.MERGE)) },
                    )
                    GlassChip(
                        label = stringResource(R.string.network_sync_layout_subfolders),
                        selected = draft.layoutMode == SyncLayout.SUBFOLDERS,
                        onClick = { onDraft(draft.copy(layoutMode = SyncLayout.SUBFOLDERS)) },
                    )
                }
                Text(
                    text = stringResource(
                        if (draft.layoutMode == SyncLayout.SUBFOLDERS) {
                            R.string.network_sync_layout_subfolders_hint
                        } else {
                            R.string.network_sync_layout_merge_hint
                        },
                    ),
                    fontSize = 11.sp,
                    color = secondary,
                    lineHeight = 16.sp,
                    modifier = Modifier.padding(top = 8.dp),
                )
                if (draft.layoutMode == SyncLayout.SUBFOLDERS) {
                    val subNames = uniqueSubfolderNames(roots)
                    Spacer(Modifier.height(6.dp))
                    roots.forEachIndexed { index, root ->
                        Text(
                            text = "${rootDisplayName(root).ifBlank { root }} → " +
                                joinRemotePath(draft.remoteRootPath, subNames[index]),
                            fontSize = 10.sp,
                            color = secondary,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                    }
                }
            }
        }

        SectionCard(title = stringResource(R.string.network_sync_auto)) {
            GlassSwitch(
                label = stringResource(R.string.network_sync_auto),
                subtitle = stringResource(R.string.network_sync_auto_desc),
                checked = draft.autoEnabled,
                onChange = { onDraft(draft.copy(autoEnabled = it)) },
            )
            Text(
                text = stringResource(R.string.network_sync_first_sync_hint),
                fontSize = 11.sp,
                color = secondary,
                lineHeight = 16.sp,
                modifier = Modifier.padding(top = 4.dp),
            )
            Spacer(Modifier.height(8.dp))
            Text(stringResource(R.string.network_sync_authority), fontSize = 12.sp, color = secondary)
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.padding(top = 6.dp)) {
                GlassChip(
                    label = stringResource(R.string.network_sync_authority_local),
                    selected = draft.authority == SyncPairEntity.AUTHORITY_LOCAL || librarySource,
                    onClick = { onDraft(draft.copy(authority = SyncPairEntity.AUTHORITY_LOCAL)) },
                )
                if (!librarySource) {
                    GlassChip(
                        label = stringResource(R.string.network_sync_authority_remote),
                        selected = draft.authority == SyncPairEntity.AUTHORITY_REMOTE,
                        // 切到 NAS 权威源后「上传后释放本机空间」没有意义，顺手关掉避免留下隐性设置。
                        onClick = {
                            onDraft(draft.copy(authority = SyncPairEntity.AUTHORITY_REMOTE, freeLocalSpace = false))
                        },
                    )
                }
            }
            if (librarySource) {
                Text(
                    text = stringResource(R.string.network_sync_library_authority_hint),
                    fontSize = 11.sp,
                    color = secondary,
                    lineHeight = 16.sp,
                    modifier = Modifier.padding(top = 6.dp),
                )
            }
            if (draft.authority == SyncPairEntity.AUTHORITY_LOCAL || librarySource) {
                Spacer(Modifier.height(8.dp))
                GlassSwitch(
                    label = stringResource(R.string.network_sync_free_space),
                    subtitle = stringResource(R.string.network_sync_free_space_desc),
                    checked = draft.freeLocalSpace,
                    onChange = { onDraft(draft.copy(freeLocalSpace = it)) },
                )
                if (draft.freeLocalSpace) {
                    Text(
                        text = stringResource(R.string.network_sync_free_space_warning),
                        fontSize = 11.sp,
                        color = Color(0xFFFFB86B),
                        lineHeight = 16.sp,
                        modifier = Modifier.padding(top = 5.dp),
                    )
                }
            }
            Spacer(Modifier.height(12.dp))
            Text(stringResource(R.string.network_sync_interval), fontSize = 12.sp, color = secondary)
            FlowRow(
                modifier = Modifier.padding(top = 6.dp),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                listOf(
                    30 to R.string.network_sync_interval_30,
                    60 to R.string.network_sync_interval_60,
                    360 to R.string.network_sync_interval_360,
                    SyncPairEntity.INTERVAL_ON_NEW_SONG to R.string.network_sync_interval_new_song,
                ).forEach { (minutes, label) ->
                    GlassChip(
                        label = stringResource(label),
                        selected = draft.intervalMinutes == minutes,
                        onClick = { onDraft(draft.copy(intervalMinutes = minutes)) },
                    )
                }
            }
            if (draft.intervalMinutes == SyncPairEntity.INTERVAL_ON_NEW_SONG) {
                Text(
                    text = stringResource(R.string.network_sync_interval_new_song_hint),
                    fontSize = 11.sp,
                    color = secondary,
                    lineHeight = 16.sp,
                    modifier = Modifier.padding(top = 6.dp),
                )
            }
            GlassSwitch(
                label = stringResource(R.string.network_sync_wifi_only),
                checked = draft.wifiOnly,
                onChange = { onDraft(draft.copy(wifiOnly = it)) },
            )
        }

        Spacer(Modifier.height(6.dp))
        Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            PillButton(stringResource(R.string.network_sync_save), filled = true) { onSave() }
            onDelete?.let { PillButton(stringResource(R.string.network_sync_delete), filled = false, onClick = it) }
        }
        Spacer(Modifier.height(28.dp))
    }

    if (showLocalPicker) {
        FileBrowserDialog(
            title = stringResource(R.string.folder_picker_title),
            initialPath = roots.lastOrNull { it.startsWith("/") } ?: LocalFileBrowser.root(),
            rootPath = LocalFileBrowser.root(),
            requireAllFilesAccess = true,
            load = { path -> LocalFileBrowser.list(path) },
            onDismiss = { showLocalPicker = false },
            onPick = { path ->
                if (path !in roots) onDraft(draft.withRootPaths(roots + path))
                showLocalPicker = false
            },
        )
    }

    if (showRemotePicker) {
        profiles.firstOrNull { it.id == draft.connectionId }?.let { profile ->
            FileBrowserDialog(
                title = stringResource(R.string.network_sync_remote_picker_title),
                initialPath = draft.remoteRootPath,
                rootPath = "/",
                requireAllFilesAccess = false,
                load = { path ->
                    viewModel.remoteFolders(profile, path).map { list ->
                        list.map { FileBrowserEntry(name = it.name, path = it.path) }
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

private fun conflictReasonRes(reason: SyncConflictReason): Int = when (reason) {
    SyncConflictReason.FIRST_SYNC_DIFFERENT -> R.string.network_sync_conflict_reason_first
    SyncConflictReason.BOTH_CHANGED -> R.string.network_sync_conflict_reason_both
    SyncConflictReason.TARGET_CHANGED -> R.string.network_sync_conflict_reason_target
}

private fun phaseRes(phase: SyncPhase): Int = when (phase) {
    SyncPhase.PREPARING -> R.string.network_sync_progress_preparing
    SyncPhase.LISTING -> R.string.network_sync_progress_listing
    SyncPhase.PLANNING -> R.string.network_sync_progress_planning
    SyncPhase.TRANSFERRING -> R.string.network_sync_progress_transferring
    SyncPhase.FINALIZING -> R.string.network_sync_progress_finalizing
    SyncPhase.DONE -> R.string.network_sync_progress_done
    SyncPhase.CANCELLED -> R.string.network_sync_cancelled
}

private fun normalizeRemotePath(path: String): String {
    val clean = path.trim()
    if (clean.isEmpty() || clean == "/") return "/"
    return "/" + clean.trim('/')
}

private fun syncTimeLabel(ms: Long): String =
    SimpleDateFormat("MM-dd HH:mm", Locale.getDefault()).format(Date(ms))

private fun sizeLabel(bytes: Long): String = when {
    bytes < 1024L -> "$bytes B"
    bytes < 1024L * 1024L -> String.format(Locale.US, "%.1f KB", bytes / 1024.0)
    bytes < 1024L * 1024L * 1024L -> String.format(Locale.US, "%.1f MB", bytes / (1024.0 * 1024.0))
    else -> String.format(Locale.US, "%.2f GB", bytes / (1024.0 * 1024.0 * 1024.0))
}
