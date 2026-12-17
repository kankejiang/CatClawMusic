package com.catclaw.music.kt.ui.lx

import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextField
import androidx.compose.material3.TextFieldDefaults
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
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.music.kt.R
import com.catclaw.music.kt.lxmusic.scripts.LxScriptInfo
import com.catclaw.music.kt.ui.components.RdTopBar
import com.catclaw.music.kt.ui.theme.BackTile
import com.catclaw.music.kt.ui.theme.EmptyState
import com.catclaw.music.kt.ui.theme.GlassChip
import com.catclaw.music.kt.ui.theme.GlassSwitch
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.PillLabel
import com.catclaw.music.kt.ui.theme.glassCard
import androidx.compose.ui.res.stringResource

/**
 * LX 音源脚本管理（P3）：导入文件/粘贴、启停、删除。
 *
 * 脚本只在本地解析元信息，真正的 `lx.*` 协议由 :lxmusic 的 preload 沙箱执行。
 */
@Composable
fun LxScriptsScreen(
    onBack: () -> Unit,
    viewModel: LxScriptsViewModel = hiltViewModel(),
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val state by viewModel.state.collectAsStateWithLifecycle()
    val context = LocalContext.current
    var showPasteDialog by remember { mutableStateOf(false) }
    var pasteText by remember { mutableStateOf("") }
    var showUrlDialog by remember { mutableStateOf(false) }
    var urlText by remember { mutableStateOf("") }
    var logScript by remember { mutableStateOf<LxScriptInfo?>(null) }

    val filePicker = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        uri?.let { viewModel.importUri(it, context.contentResolver) }
    }

    LaunchedEffect(state.message) {
        // 用系统 Toast 已足够；页内不额外引入 SnackbarHost
        state.message?.let {
            android.widget.Toast.makeText(context, it, android.widget.Toast.LENGTH_SHORT).show()
            viewModel.consumeMessage()
        }
    }

    Column(modifier = Modifier.fillMaxSize().statusBarsPadding().padding(horizontal = 16.dp)) {
        RdTopBar(
            title = stringResource(R.string.lx_scripts_title),
            subtitle = stringResource(R.string.lx_scripts_count, state.scripts.size),
            onBack = onBack,
            backDescription = stringResource(R.string.lx_back),
        )

        Row(
            modifier = Modifier.fillMaxWidth().padding(top = 10.dp),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            LxScriptAction(
                text = stringResource(R.string.lx_script_import_file),
                onClick = { filePicker.launch(arrayOf("text/plain", "application/javascript", "*/*")) },
            )
            LxScriptAction(
                text = stringResource(R.string.lx_script_paste),
                onClick = {
                    pasteText = ""
                    showPasteDialog = true
                },
            )
            LxScriptAction(
                text = stringResource(R.string.lx_script_link),
                onClick = {
                    urlText = ""
                    showUrlDialog = true
                },
            )
        }

        Text(
            text = stringResource(R.string.lx_scripts_hint),
            fontSize = 11.sp,
            color = secondary.copy(alpha = 0.85f),
            modifier = Modifier.padding(top = 10.dp, bottom = 8.dp),
        )

        if (com.catclaw.music.kt.data.permission.StorageAccess.canUseAllFilesAccess() &&
            !com.catclaw.music.kt.data.download.PublicMusicDir.canWrite(context)
        ) {
            GlassChip(
                label = stringResource(R.string.lx_allow_all_files),
                selected = false,
                onClick = {
                    runCatching {
                        context.startActivity(
                            android.content.Intent(
                                android.provider.Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION,
                                android.net.Uri.parse("package:${context.packageName}"),
                            ),
                        )
                    }
                },
                compact = true,
            )
        }

        if (state.scripts.isEmpty()) {
            Box(
                modifier = Modifier.fillMaxSize().padding(top = 24.dp),
                contentAlignment = Alignment.TopCenter,
            ) {
                EmptyState(
                    hint = stringResource(R.string.lx_not_imported_scripts),
                    iconRes = R.drawable.ic_library,
                    palette = palette,
                )
            }
        } else {
            LazyColumn(modifier = Modifier.fillMaxSize()) {
                itemsIndexed(state.scripts, key = { _, script -> script.id }) { index, script ->
                    ScriptRow(
                        script = script,
                        notice = state.notices[script.id],
                        canMoveUp = index > 0,
                        canMoveDown = index < state.scripts.lastIndex,
                        onMoveUp = { viewModel.move(script.id, -1) },
                        onMoveDown = { viewModel.move(script.id, 1) },
                        onToggle = { viewModel.setEnabled(script.id, it) },
                        onShowLogs = { logScript = script },
                        onDelete = { viewModel.delete(script.id) },
                    )
                }
            }
        }
    }

    if (showUrlDialog) {
        AlertDialog(
            onDismissRequest = { showUrlDialog = false },
            containerColor = Color(palette.backgroundStops.last().argb),
            title = { Text(stringResource(R.string.lx_script_import_url_title), color = primary) },
            text = {
                TextField(
                    value = urlText,
                    onValueChange = { urlText = it },
                    modifier = Modifier.fillMaxWidth(),
                    singleLine = true,
                    placeholder = { Text("https://…/lx-source.js", color = secondary) },
                    colors = TextFieldDefaults.colors(
                        focusedContainerColor = Color.Transparent,
                        unfocusedContainerColor = Color.Transparent,
                        focusedIndicatorColor = Color.Transparent,
                        unfocusedIndicatorColor = Color.Transparent,
                        focusedTextColor = primary,
                        unfocusedTextColor = primary,
                        cursorColor = Color(palette.primary),
                    ),
                )
            },
            confirmButton = {
                PillLabel(
                    text = stringResource(R.string.lx_script_import),
                    onClick = {
                        showUrlDialog = false
                        viewModel.importUrl(urlText)
                    },
                )
            },
            dismissButton = {
                PillLabel(
                    text = stringResource(R.string.lx_cancel),
                    onClick = { showUrlDialog = false },
                    filled = false,
                )
            },
        )
    }

    if (showPasteDialog) {
        AlertDialog(
            onDismissRequest = { showPasteDialog = false },
            containerColor = Color(palette.backgroundStops.last().argb),
            title = { Text(stringResource(R.string.lx_script_paste_title), color = primary) },
            text = {
                TextField(
                    value = pasteText,
                    onValueChange = { pasteText = it },
                    modifier = Modifier.fillMaxWidth().heightIn(min = 160.dp, max = 320.dp),
                    placeholder = { Text(stringResource(R.string.lx_script_paste_hint), color = secondary) },
                    colors = TextFieldDefaults.colors(
                        focusedContainerColor = Color.Transparent,
                        unfocusedContainerColor = Color.Transparent,
                        focusedIndicatorColor = Color.Transparent,
                        unfocusedIndicatorColor = Color.Transparent,
                        focusedTextColor = primary,
                        unfocusedTextColor = primary,
                        cursorColor = Color(palette.primary),
                    ),
                )
            },
            confirmButton = {
                PillLabel(
                    text = stringResource(R.string.lx_script_import),
                    onClick = {
                        showPasteDialog = false
                        viewModel.importText(pasteText)
                    },
                )
            },
            dismissButton = {
                PillLabel(
                    text = stringResource(R.string.lx_cancel),
                    onClick = { showPasteDialog = false },
                    filled = false,
                )
            },
        )
    }

    logScript?.let { script ->
        AlertDialog(
            onDismissRequest = { logScript = null },
            containerColor = Color(palette.backgroundStops.last().argb),
            title = { Text(stringResource(R.string.lx_script_logs_title, script.name), color = primary) },
            text = {
                val lines = viewModel.logsFor(script.id)
                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .heightIn(max = 420.dp)
                        .verticalScroll(rememberScrollState()),
                ) {
                    if (lines.isEmpty()) {
                        Text(
                            text = stringResource(R.string.lx_script_log_empty),
                            fontSize = 12.sp,
                            color = secondary,
                        )
                    } else {
                        lines.forEach { line ->
                            Text(
                                text = line,
                                fontSize = 11.sp,
                                color = primary,
                                modifier = Modifier.padding(vertical = 1.dp),
                            )
                        }
                    }
                }
            },
            confirmButton = {
                PillLabel(text = stringResource(R.string.lx_close), onClick = { logScript = null }, filled = false)
            },
        )
    }
}

@Composable
private fun ScriptRow(
    script: LxScriptInfo,
    notice: String?,
    canMoveUp: Boolean,
    canMoveDown: Boolean,
    onMoveUp: () -> Unit,
    onMoveDown: () -> Unit,
    onToggle: (Boolean) -> Unit,
    onShowLogs: () -> Unit,
    onDelete: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(vertical = 4.dp)
            .clip(RoundedCornerShape(18.dp))
            .glassCard(palette = palette, corner = 18)
            .padding(horizontal = 12.dp, vertical = 8.dp),
    ) {
        GlassSwitch(
            label = script.name,
            checked = script.enabled,
            onChange = onToggle,
            subtitle = buildString {
                append(
                    listOf(script.version, script.author)
                        .filter { it.isNotBlank() }
                        .joinToString(" · "),
                )
                if (!notice.isNullOrBlank()) {
                    if (isNotEmpty()) append(" · ")
                    append("提示：").append(notice)
                }
            }.ifBlank { null },
            palette = palette,
        )
        Row(
            modifier = Modifier.fillMaxWidth().padding(top = 2.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(text = stringResource(R.string.lx_scripts_order), fontSize = 11.sp, color = secondary.copy(alpha = 0.8f))
            Spacer(Modifier.width(4.dp))
            // 列表顺序即取链尝试顺序：轻量的上下箭头足够，不做拖拽
            MoveArrow(enabled = canMoveUp, text = "↑", onClick = onMoveUp)
            MoveArrow(enabled = canMoveDown, text = "↓", onClick = onMoveDown)
            Spacer(Modifier.weight(1f))
            LxScriptAction(text = stringResource(R.string.lx_logs), onClick = onShowLogs)
            Spacer(Modifier.width(6.dp))
            LxScriptAction(text = stringResource(R.string.lx_delete), onClick = onDelete)
        }
    }
}

/** 脚本页的紧凑动作胶囊（11sp/5dp），比全局 44dp 胶囊更适合一排三个。 */
@Composable
private fun LxScriptAction(text: String, onClick: () -> Unit) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val shape = RoundedCornerShape(999.dp)
    Text(
        text = text,
        fontSize = 11.sp,
        fontWeight = FontWeight.SemiBold,
        color = ink,
        maxLines = 1,
        modifier = Modifier
            .clip(shape)
            .background(ink.copy(alpha = 0.08f))
            .border(1.dp, ink.copy(alpha = 0.16f), shape)
            .clickable(onClick = onClick)
            .padding(horizontal = 10.dp, vertical = 5.dp),
    )
}

@Composable
private fun MoveArrow(enabled: Boolean, text: String, onClick: () -> Unit) {
    val palette = LocalCatClawPalette.current
    Text(
        text = text,
        fontSize = 15.sp,
        color = Color(palette.textSecondary).copy(alpha = if (enabled) 1f else 0.25f),
        modifier = Modifier.padding(horizontal = 5.dp).clickable(enabled = enabled, onClick = onClick),
    )
}
