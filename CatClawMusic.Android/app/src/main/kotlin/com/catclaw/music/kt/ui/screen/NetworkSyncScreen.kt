package com.catclaw.music.kt.ui.screen

import android.net.Uri
import android.widget.Toast
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.ui.window.Dialog
import com.catclaw.music.kt.core.model.ConnectionProfile
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.music.kt.R
import com.catclaw.music.kt.data.db.sync.SyncPairEntity
import com.catclaw.music.kt.data.sync.SyncDeletePolicy
import com.catclaw.music.kt.data.sync.RemoteFolder
import com.catclaw.music.kt.data.sync.SyncDirection
import com.catclaw.music.kt.ui.theme.GlassChip
import com.catclaw.music.kt.ui.theme.GlassSwitch
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.settings.FolderPickerDialog
import com.catclaw.music.kt.ui.theme.highlightOnGlassCard
import com.catclaw.music.kt.ui.theme.glassCard
import com.catclaw.music.kt.ui.theme.inkOn
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/**
 * 设置 → 音源 → 网络同步。
 *
 * 只在这里管理「同步对」：本地文件夹、WebDAV 目录、权威源、自动同步开关。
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

    var editing by remember { mutableStateOf(false) }
    var manualPair by remember { mutableStateOf<SyncPairEntity?>(null) }
    var manualDirection by remember { mutableStateOf(SyncDirection.LOCAL_TO_REMOTE) }
    var manualDelete by remember { mutableStateOf(SyncDeletePolicy.MIRROR) }
    val syncState by viewModel.syncState.collectAsStateWithLifecycle()
    var draft by remember { mutableStateOf(SyncPairEntity(name = "", connectionId = 0, localRootUri = "", remoteRootPath = "")) }
    var pendingDelete by remember { mutableStateOf<SyncPairEntity?>(null) }

    BackHandler(enabled = editing) { editing = false }

    LaunchedEffect(syncState.message, syncState.error) {
        val text = syncState.error ?: syncState.message ?: return@LaunchedEffect
        Toast.makeText(context, text, Toast.LENGTH_LONG).show()
    }

    if (editing) {
        SyncPairEditor(
            draft = draft,
            profiles = profiles,
            viewModel = viewModel,
            onDraft = { draft = it },
            onBack = { editing = false },
            onSave = {
                if (draft.connectionId == 0 || draft.localRootUri.isBlank() || draft.remoteRootPath.isBlank()) {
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
                manualPair = pair
                manualDirection = if (pair.authority == SyncPairEntity.AUTHORITY_LOCAL) {
                    SyncDirection.LOCAL_TO_REMOTE
                } else {
                    SyncDirection.REMOTE_TO_LOCAL
                }
                manualDelete = SyncDeletePolicy.MIRROR
            },
        )
    }

    manualPair?.let { pair ->
        androidx.compose.material3.AlertDialog(
            onDismissRequest = { if (!syncState.running) manualPair = null },
            title = { Text(stringResource(R.string.network_sync_manual)) },
            text = {
                Column {
                    Text(stringResource(R.string.network_sync_manual_hint), fontSize = 12.sp, color = Color(palette.textSecondary))
                    Spacer(Modifier.height(12.dp))
                    Text(stringResource(R.string.network_sync_direction), fontSize = 12.sp, color = Color(palette.textSecondary))
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.padding(top = 6.dp)) {
                        GlassChip(
                            label = stringResource(R.string.network_sync_local_to_remote),
                            selected = manualDirection == SyncDirection.LOCAL_TO_REMOTE,
                            onClick = { manualDirection = SyncDirection.LOCAL_TO_REMOTE },
                        )
                        GlassChip(
                            label = stringResource(R.string.network_sync_remote_to_local),
                            selected = manualDirection == SyncDirection.REMOTE_TO_LOCAL,
                            onClick = { manualDirection = SyncDirection.REMOTE_TO_LOCAL },
                        )
                    }
                    Spacer(Modifier.height(12.dp))
                    Text(stringResource(R.string.network_sync_delete_policy), fontSize = 12.sp, color = Color(palette.textSecondary))
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.padding(top = 6.dp)) {
                        GlassChip(
                            label = stringResource(R.string.network_sync_delete_keep),
                            selected = manualDelete == SyncDeletePolicy.KEEP,
                            onClick = { manualDelete = SyncDeletePolicy.KEEP },
                        )
                        GlassChip(
                            label = stringResource(R.string.network_sync_delete_mirror),
                            selected = manualDelete == SyncDeletePolicy.MIRROR,
                            onClick = { manualDelete = SyncDeletePolicy.MIRROR },
                        )
                    }
                    if (syncState.running) {
                        Spacer(Modifier.height(12.dp))
                        Text(stringResource(R.string.network_sync_syncing), fontSize = 12.sp, color = Color(highlightOnGlassCard(palette)))
                    }
                }
            },
            confirmButton = {
                PillButton(
                    label = stringResource(
                        if (syncState.running) R.string.network_sync_syncing else R.string.network_sync_start,
                    ),
                    filled = true,
                    enabled = !syncState.running,
                ) {
                    viewModel.sync(pair, manualDirection, manualDelete) { manualPair = null }
                }
            },
            dismissButton = {
                PillButton(stringResource(R.string.Cancel), filled = false, enabled = !syncState.running) {
                    manualPair = null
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
private fun NetworkSyncHome(
    profiles: List<com.catclaw.music.kt.core.model.ConnectionProfile>,
    pairs: List<SyncPairEntity>,
    onBack: () -> Unit,
    onOpenRemote: () -> Unit,
    onAdd: () -> Unit,
    onEdit: (SyncPairEntity) -> Unit,
    onAuto: (SyncPairEntity, Boolean) -> Unit,
    onManual: (SyncPairEntity) -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)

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
        PathLine("L", localFolderLabel(pair.localRootUri), primary, secondary)
        Spacer(Modifier.height(5.dp))
        PathLine("R", pair.remoteRootPath.ifBlank { "/" }, primary, secondary)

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
                overflow = androidx.compose.ui.text.style.TextOverflow.Ellipsis,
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
    profiles: List<com.catclaw.music.kt.core.model.ConnectionProfile>,
    viewModel: NetworkSyncViewModel,
    onDraft: (SyncPairEntity) -> Unit,
    onBack: () -> Unit,
    onSave: () -> Unit,
    onDelete: (() -> Unit)?,
) {
    val context = LocalContext.current
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)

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

        SectionCard(title = stringResource(R.string.network_sync_local_folder)) {
            Text(
                text = localFolderLabel(draft.localRootUri).ifBlank { stringResource(R.string.network_sync_not_picked) },
                fontSize = 13.sp,
                color = primary,
                modifier = Modifier.padding(bottom = 10.dp),
            )
            PillButton(stringResource(R.string.network_sync_pick_folder), filled = false) {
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
                    selected = draft.authority == SyncPairEntity.AUTHORITY_LOCAL,
                    onClick = { onDraft(draft.copy(authority = SyncPairEntity.AUTHORITY_LOCAL)) },
                )
                GlassChip(
                    label = stringResource(R.string.network_sync_authority_remote),
                    selected = draft.authority == SyncPairEntity.AUTHORITY_REMOTE,
                    onClick = { onDraft(draft.copy(authority = SyncPairEntity.AUTHORITY_REMOTE)) },
                )
            }
            Spacer(Modifier.height(12.dp))
            Text(stringResource(R.string.network_sync_interval), fontSize = 12.sp, color = secondary)
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.padding(top = 6.dp)) {
                listOf(30 to R.string.network_sync_interval_30, 60 to R.string.network_sync_interval_60, 360 to R.string.network_sync_interval_360)
                    .forEach { (minutes, label) ->
                        GlassChip(
                            label = stringResource(label),
                            selected = draft.intervalMinutes == minutes,
                            onClick = { onDraft(draft.copy(intervalMinutes = minutes)) },
                        )
                    }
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
        FolderPickerDialog(
            onDismiss = { showLocalPicker = false },
            onPick = { path ->
                onDraft(draft.copy(localRootUri = path))
                showLocalPicker = false
            },
        )
    }

    if (showRemotePicker) {
        profiles.firstOrNull { it.id == draft.connectionId }?.let { profile ->
            RemoteFolderPickerDialog(
                profile = profile,
                viewModel = viewModel,
                initialPath = draft.remoteRootPath,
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
private fun RemoteFolderPickerDialog(
    profile: ConnectionProfile,
    viewModel: NetworkSyncViewModel,
    initialPath: String,
    onDismiss: () -> Unit,
    onPick: (String) -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    var currentPath by remember {
        mutableStateOf(initialPath.ifBlank { profile.basePath.ifBlank { "/" } })
    }
    var entries by remember { mutableStateOf<List<RemoteFolder>>(emptyList()) }
    var loading by remember { mutableStateOf(true) }
    var error by remember { mutableStateOf<String?>(null) }

    LaunchedEffect(currentPath) {
        loading = true
        error = null
        viewModel.remoteFolders(profile, currentPath)
            .onSuccess { entries = it }
            .onFailure { error = it.message ?: it.javaClass.simpleName }
        loading = false
    }

    Dialog(onDismissRequest = onDismiss) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .heightIn(max = 560.dp)
                .clip(RoundedCornerShape(24.dp))
                .background(Color(palette.backgroundStops.last().argb).copy(alpha = 0.97f))
                .glassCard(palette = palette, corner = 24)
                .padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Text(
                stringResource(R.string.network_sync_remote_picker_title),
                fontSize = 18.sp,
                fontWeight = FontWeight.Bold,
                color = primary,
            )
            Text(currentPath.ifBlank { "/" }, fontSize = 11.sp, color = secondary, maxLines = 2)
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(12.dp))
                    .clickable(enabled = currentPath != "/") {
                        currentPath = currentPath.trimEnd('/').substringBeforeLast('/').ifBlank { "/" }
                    }
                    .padding(horizontal = 10.dp, vertical = 7.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                Text("↑", fontSize = 16.sp, color = if (currentPath != "/") primary else secondary.copy(alpha = 0.4f))
                Text(stringResource(R.string.folder_picker_up), fontSize = 13.sp, color = if (currentPath != "/") primary else secondary.copy(alpha = 0.4f))
            }
            Box(modifier = Modifier.fillMaxWidth().heightIn(min = 120.dp, max = 320.dp)) {
                when {
                    loading -> Text(stringResource(R.string.network_sync_remote_loading), fontSize = 12.sp, color = secondary)
                    error != null -> Text(
                        stringResource(R.string.network_sync_remote_failed) + ": " + error,
                        fontSize = 11.sp,
                        color = Color(0xFFFF9C9C),
                    )
                    entries.isEmpty() -> Text(stringResource(R.string.network_sync_remote_empty), fontSize = 12.sp, color = secondary)
                    else -> LazyColumn {
                        items(entries, key = { it.path }) { entry ->
                            Row(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .clip(RoundedCornerShape(10.dp))
                                    .clickable { currentPath = entry.path }
                                    .padding(horizontal = 8.dp, vertical = 9.dp),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(8.dp),
                            ) {
                                Icon(
                                    painter = painterResource(R.drawable.ic_nav_folder),
                                    contentDescription = null,
                                    tint = secondary,
                                    modifier = Modifier.size(17.dp),
                                )
                                Text(entry.name, fontSize = 13.sp, color = primary, modifier = Modifier.weight(1f))
                                Text("›", fontSize = 15.sp, color = secondary.copy(alpha = 0.6f))
                            }
                        }
                    }
                }
            }
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                PillButton(stringResource(R.string.Cancel), filled = false) { onDismiss() }
                PillButton(stringResource(R.string.network_sync_remote_use), filled = true) { onPick(currentPath) }
            }
        }
    }
}

private fun normalizeRemotePath(path: String): String {
    val clean = path.trim()
    if (clean.isEmpty() || clean == "/") return "/"
    return "/" + clean.trim('/')
}

private fun syncTimeLabel(ms: Long): String =
    SimpleDateFormat("MM-dd HH:mm", Locale.getDefault()).format(Date(ms))

private fun localFolderLabel(uri: String): String {
    if (uri.isBlank()) return ""
    return runCatching {
        Uri.parse(uri).lastPathSegment?.substringAfterLast(':')?.substringAfterLast('/')
            ?.takeIf { it.isNotBlank() }
            ?: uri.substringAfterLast('/').substringAfterLast(':')
    }.getOrDefault(uri)
}
