package com.catclaw.music.kt.ui.download

import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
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
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.music.kt.R
import com.catclaw.music.kt.core.model.SongDetailFormat
import com.catclaw.music.kt.data.download.DownloadState
import com.catclaw.music.kt.data.download.DownloadTask
import com.catclaw.music.kt.ui.components.FadeUpPage
import com.catclaw.music.kt.ui.components.SecondaryLayer
import com.catclaw.music.kt.ui.components.SecondaryPageStack
import com.catclaw.music.kt.ui.components.rememberLastNonNull
import com.catclaw.music.kt.ui.player.CoverTile
import com.catclaw.music.kt.ui.song.SongDetailScreen
import com.catclaw.music.kt.ui.theme.BackTile
import com.catclaw.music.kt.ui.theme.GlassChip
import com.catclaw.music.kt.ui.theme.catClawBackground
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.PillLabel
import com.catclaw.music.kt.ui.theme.glassCard
import com.catclaw.music.kt.ui.theme.highlightOnGlassCard

/**
 * 下载管理 —— 按 .trae/specs/download-redesign/demo.html v3 重做。
 *
 * 版式：标题栏（右上 ☰ 设置抽屉）→ 统计 → 存储 → 筛选 chips → 任务卡；
 * 交互：长按任务进多选、⋮ 更多菜单、批量暂停/继续/取消/删除（删除确认可选连文件一起删）。
 */
@Composable
fun DownloadsScreen(onBack: () -> Unit, viewModel: DownloadsViewModel = hiltViewModel()) {
    val palette = LocalCatClawPalette.current
    val tasks by viewModel.tasks.collectAsStateWithLifecycle()
    val snapshot by viewModel.snapshot.collectAsStateWithLifecycle()
    val speedKbps by viewModel.speedKbps.collectAsStateWithLifecycle()
    val concurrent by viewModel.concurrent.collectAsStateWithLifecycle()
    val filter by viewModel.filter.collectAsStateWithLifecycle()
    val multiSelect by viewModel.multiSelect.collectAsStateWithLifecycle()
    val selected by viewModel.selected.collectAsStateWithLifecycle()
    val speeds by viewModel.speeds.collectAsStateWithLifecycle()
    val deleteRequest by viewModel.deleteRequest.collectAsStateWithLifecycle()
    val showSettings by viewModel.showSettings.collectAsStateWithLifecycle()
    val notice by viewModel.notice.collectAsStateWithLifecycle()
    val songInfoId by viewModel.songInfoId.collectAsStateWithLifecycle()

    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val context = LocalContext.current
    var menuTask by remember { mutableStateOf<DownloadTask?>(null) }

    LaunchedEffect(Unit) { viewModel.refresh() }
    LaunchedEffect(notice) {
        notice?.let {
            android.widget.Toast.makeText(context, it, android.widget.Toast.LENGTH_SHORT).show()
            viewModel.consumeNotice()
        }
    }

    // 歌曲信息直接复用曲库/播放页那套详情页（标签编辑、歌词匹配、封面匹配都在里面）。
    // 以前是 `if (songInfoId != null) { SongDetailScreen(); return }` 的瞬间切换，现在改成推入层；
    // 退场动画期间 songInfoId 已清空，所以层内容用 rememberLastNonNull 留住最后一次的 id。
    val shownSongId = rememberLastNonNull(songInfoId)

    // 推入层共用的整页底：层内容不自己铺主题背景会透出下面被压暗的下载列表；
    // 同时挡一层命中测试 —— 子页没铺满的空白处（如横屏详情的空栏）点击不该落到下层任务卡上。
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

    val shown = tasks.filter {
        when (filter) {
            DownloadsViewModel.Filter.All -> true
            DownloadsViewModel.Filter.Running -> it.state == DownloadState.Running || it.state == DownloadState.Queued || it.state == DownloadState.Paused
            DownloadsViewModel.Filter.Done -> it.state == DownloadState.Done
            DownloadsViewModel.Filter.Failed -> it.state == DownloadState.Failed
        }
    }

    SecondaryPageStack(
            // 全面屏：背景铺满整屏，内容让出状态栏
            contentInsetTop = false,
        layers = listOf(
            SecondaryLayer("downloads-song-detail", visible = songInfoId != null) {
                shownSongId?.let { id ->
                    Box(Modifier.fillMaxSize()) {
                        layerBackdrop()
                        SongDetailScreen(
                            songId = id,
                            load = { viewModel.songDetail(it) },
                            loadLyrics = { viewModel.lyricsFor(it) },
                            onPlay = { viewModel.playSongById(it) },
                            onBack = { viewModel.closeSongInfo() },
                        )
                    }
                }
            },
        ),
        base = {
            Box(Modifier.fillMaxSize()) {
                Column(
                    modifier = Modifier
                        .fillMaxSize()
                        .verticalScroll(rememberScrollState())
                        .padding(horizontal = 16.dp)
                        .padding(bottom = if (multiSelect) 104.dp else 28.dp),
                ) {
                    Spacer(Modifier.height(12.dp))
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        if (multiSelect) {
                            Box(
                                modifier = Modifier
                                    .size(42.dp)
                                    .clip(RoundedCornerShape(14.dp))
                                    .background(secondary.copy(alpha = 0.10f))
                                    .clickable { viewModel.exitMultiSelect() },
                                contentAlignment = Alignment.Center,
                            ) { Text("✕", fontSize = 16.sp, color = primary) }
                        } else {
                            BackTile(onBack = onBack, description = stringResource(R.string.GoBack))
                        }
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                text = if (multiSelect) {
                                    stringResource(R.string.downloads_selected_count, selected.size)
                                } else {
                                    stringResource(R.string.downloads_title)
                                },
                                fontSize = 24.sp,
                                fontWeight = FontWeight.Bold,
                                color = primary,
                            )
                            Text(
                                text = if (multiSelect) {
                                    stringResource(R.string.downloads_multi_sub)
                                } else {
                                    stringResource(R.string.downloads_subtitle)
                                },
                                fontSize = 12.sp,
                                color = secondary,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                            )
                        }
                        if (multiSelect) {
                            Text(
                                text = stringResource(R.string.downloads_select_all),
                                fontSize = 12.sp,
                                color = secondary,
                                modifier = Modifier
                                    .clip(RoundedCornerShape(999.dp))
                                    .clickable { viewModel.selectAll() }
                                    .padding(horizontal = 10.dp, vertical = 8.dp),
                            )
                        } else {
                            Box(
                                modifier = Modifier
                                    .size(42.dp)
                                    .clip(RoundedCornerShape(14.dp))
                                    .background(secondary.copy(alpha = 0.10f))
                                    .clickable { viewModel.toggleSettings() },
                                contentAlignment = Alignment.Center,
                            ) { Text("☰", fontSize = 17.sp, color = secondary) }
                        }
                    }
                    Spacer(Modifier.height(14.dp))

                    if (!multiSelect) {
                        // ① 统计
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .glassCard(palette = palette, corner = 22)
                                .padding(vertical = 12.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            StatCell(tasks.size.toString(), stringResource(R.string.downloads_stat_tasks), primary, secondary, Modifier.weight(1f))
                            VerticalHairline(secondary)
                            StatCell(
                                tasks.count { it.state == DownloadState.Running || it.state == DownloadState.Queued }.toString(),
                                stringResource(R.string.downloads_stat_running), primary, secondary, Modifier.weight(1f),
                            )
                            VerticalHairline(secondary)
                            StatCell(
                                tasks.count { it.state == DownloadState.Done }.toString(),
                                stringResource(R.string.downloads_stat_done), primary, secondary, Modifier.weight(1f),
                            )
                        }
                        Spacer(Modifier.height(10.dp))

                        // ② 存储
                        Column(
                            modifier = Modifier
                                .fillMaxWidth()
                                .glassCard(palette = palette, corner = 22)
                                .padding(horizontal = 14.dp, vertical = 12.dp),
                        ) {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Text(stringResource(R.string.downloads_used), fontSize = 12.5.sp, color = secondary)
                                Spacer(Modifier.weight(1f))
                                Text(
                                    text = SongDetailFormat.bytes(snapshot.directoryBytes).ifBlank { stringResource(R.string.downloads_zero) },
                                    fontSize = 12.5.sp,
                                    fontWeight = FontWeight.SemiBold,
                                    color = primary,
                                )
                            }
                            Spacer(Modifier.height(8.dp))
                            val usedFraction = if (tasks.any { it.total > 0 }) {
                                (tasks.sumOf { it.downloaded }.toFloat() / tasks.sumOf { it.total }.coerceAtLeast(1)).coerceIn(0f, 1f)
                            } else 0f
                            Box(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .height(7.dp)
                                    .clip(RoundedCornerShape(999.dp))
                                    .background(secondary.copy(alpha = 0.16f)),
                            ) {
                                Box(
                                    Modifier
                                        .fillMaxWidth(usedFraction)
                                        .height(7.dp)
                                        .background(Color(palette.primaryDark)),
                                )
                            }
                            Spacer(Modifier.height(7.dp))
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Text(
                                    text = snapshot.directoryPath,
                                    fontSize = 10.5.sp,
                                    color = secondary.copy(alpha = 0.75f),
                                    maxLines = 1,
                                    overflow = TextOverflow.MiddleEllipsis,
                                    modifier = Modifier.weight(1f),
                                )
                                Text(
                                    text = stringResource(R.string.downloads_clear_cache),
                                    fontSize = 10.5.sp,
                                    color = Color(highlightOnGlassCard(palette)),
                                    modifier = Modifier
                                        .clip(RoundedCornerShape(999.dp))
                                        .clickable { viewModel.clearCache() }
                                        .padding(start = 10.dp, top = 4.dp, bottom = 4.dp),
                                )
                            }
                        }
                        Spacer(Modifier.height(10.dp))

                        // ③ 筛选
                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            val chips = listOf(
                                DownloadsViewModel.Filter.All to stringResource(R.string.downloads_filter_all) to tasks.size,
                                DownloadsViewModel.Filter.Running to stringResource(R.string.downloads_filter_running) to
                                    tasks.count { it.state == DownloadState.Running || it.state == DownloadState.Queued || it.state == DownloadState.Paused },
                                DownloadsViewModel.Filter.Done to stringResource(R.string.downloads_filter_done) to
                                    tasks.count { it.state == DownloadState.Done },
                                DownloadsViewModel.Filter.Failed to stringResource(R.string.downloads_filter_failed) to
                                    tasks.count { it.state == DownloadState.Failed },
                            )
                            chips.forEach { (pair, count) ->
                                val (f, label) = pair
                                GlassChip(
                                    label = if (count > 0) "$label $count" else label,
                                    selected = filter == f,
                                    onClick = { viewModel.setFilter(f) },
                                    palette = palette,
                                    compact = true,
                                )
                            }
                        }
                        Spacer(Modifier.height(6.dp))
                        if (tasks.isNotEmpty()) {
                            Text(
                                text = stringResource(R.string.downloads_long_press_hint),
                                fontSize = 10.sp,
                                color = secondary.copy(alpha = 0.7f),
                                modifier = Modifier.padding(horizontal = 4.dp, vertical = 4.dp),
                            )
                        }
                        Spacer(Modifier.height(4.dp))
                    }

                    // ④ 任务列表 / 空态
                    if (shown.isEmpty()) {
                        EmptyDownloads(primary = primary, secondary = secondary, hasTasks = tasks.isNotEmpty())
                    } else {
                        shown.forEach { task ->
                            TaskCard(
                                task = task,
                                selected = task.songId in selected,
                                multiSelect = multiSelect,
                                speed = speeds[task.songId] ?: 0L,
                                onOpenMenu = { menuTask = task },
                                onLongPress = { viewModel.enterMultiSelect(task.songId) },
                                onToggleSelect = { viewModel.toggleSelected(task.songId) },
                                onPause = { viewModel.pause(task.songId) },
                                onResume = { viewModel.resume(task.songId) },
                                onCancel = { viewModel.cancel(task.songId) },
                                onDelete = { viewModel.requestDelete(task.songId) },
                                onAddToLibrary = { viewModel.addToLibrary(task.songId) },
                            )
                            Spacer(Modifier.height(9.dp))
                        }
                    }
                }

                // 设置抽屉（右侧覆盖面板）：统一走淡入上浮，不参与整页推入的层级
                FadeUpPage(visible = showSettings) {
                    Box(
                        Modifier
                            .fillMaxSize()
                            .background(Color.Black.copy(alpha = 0.5f))
                            .clickable { viewModel.toggleSettings() },
                    )
                    Row(modifier = Modifier.fillMaxSize()) {
                        Spacer(Modifier.weight(0.14f))
                        Column(
                            modifier = Modifier
                                .fillMaxSize()
                                .weight(0.86f)
                                .background(Color(0xFF14161E))
                                .padding(horizontal = 18.dp, vertical = 28.dp),
                        ) {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Column(Modifier.weight(1f)) {
                                    Text(
                                        text = stringResource(R.string.downloads_settings),
                                        fontSize = 17.sp,
                                        fontWeight = FontWeight.Bold,
                                        color = primary,
                                    )
                                    Text(
                                        text = snapshot.directoryPath,
                                        fontSize = 10.sp,
                                        color = secondary.copy(alpha = 0.75f),
                                        maxLines = 1,
                                        overflow = TextOverflow.MiddleEllipsis,
                                        modifier = Modifier.padding(top = 3.dp),
                                    )
                                }
                                Box(
                                    modifier = Modifier
                                        .size(30.dp)
                                        .clip(RoundedCornerShape(10.dp))
                                        .background(secondary.copy(alpha = 0.12f))
                                        .clickable { viewModel.toggleSettings() },
                                    contentAlignment = Alignment.Center,
                                ) { Text("✕", fontSize = 13.sp, color = secondary) }
                            }
                            Spacer(Modifier.height(14.dp))
                            DrawerRow(
                                label = stringResource(R.string.downloads_dir),
                                value = snapshot.directoryPath,
                                primary = primary,
                                secondary = secondary,
                            )
                            DrawerRow(
                                label = stringResource(R.string.downloads_speed_limit),
                                value = if (speedKbps > 0) "$speedKbps KB/s" else stringResource(R.string.downloads_speed_unlimited),
                                primary = primary,
                                secondary = secondary,
                                onClick = viewModel::cycleSpeedLimit,
                            )
                            DrawerRow(
                                label = stringResource(R.string.downloads_concurrency),
                                value = concurrent.toString(),
                                primary = primary,
                                secondary = secondary,
                                onClick = viewModel::cycleConcurrent,
                            )
                            Spacer(Modifier.height(14.dp))
                            Text(
                                text = stringResource(R.string.downloads_more),
                                fontSize = 10.sp,
                                color = secondary.copy(alpha = 0.6f),
                                modifier = Modifier.padding(bottom = 2.dp),
                            )
                            DrawerRow(
                                label = stringResource(R.string.downloads_clear_completed),
                                value = "",
                                primary = primary,
                                secondary = secondary,
                                onClick = { viewModel.clearCompleted(); viewModel.toggleSettings() },
                            )
                            DrawerRow(
                                label = stringResource(R.string.downloads_clear_all),
                                value = "",
                                primary = primary,
                                secondary = secondary,
                                onClick = { viewModel.clearAll(); viewModel.toggleSettings() },
                            )
                            DrawerRow(
                                label = stringResource(R.string.downloads_clear_cache),
                                value = SongDetailFormat.bytes(snapshot.directoryBytes).ifBlank { stringResource(R.string.downloads_zero) },
                                primary = primary,
                                secondary = secondary,
                                onClick = { viewModel.clearCache(); viewModel.toggleSettings() },
                            )
                            Spacer(Modifier.weight(1f))
                            Text(
                                text = stringResource(R.string.downloads_empty),
                                fontSize = 10.sp,
                                color = secondary.copy(alpha = 0.55f),
                                lineHeight = 15.sp,
                            )
                        }
                    }
                }

                // 多选底部操作栏
                if (multiSelect) {
                    Row(
                        modifier = Modifier
                            .align(Alignment.BottomCenter)
                            .fillMaxWidth()
                            .padding(horizontal = 14.dp, vertical = 14.dp)
                            .glassCard(palette = palette, corner = 22)
                            .padding(horizontal = 12.dp, vertical = 10.dp)
                            .navigationBarsPadding(),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        BatchButton(stringResource(R.string.downloads_pause), primary, secondary) { viewModel.pauseSelected() }
                        BatchButton(stringResource(R.string.downloads_resume), primary, secondary) { viewModel.resumeSelected() }
                        BatchButton(stringResource(R.string.download_cancel), primary, secondary) { viewModel.cancelSelected() }
                        Spacer(Modifier.weight(1f))
                        BatchButton(
                            text = stringResource(R.string.Delete),
                            primary = Color(0xFFFFB4B4),
                            secondary = secondary,
                            danger = true,
                        ) { viewModel.requestDeleteSelected() }
                    }
                }

                // 更多菜单
                menuTask?.let { task ->
                    Dialog(onDismissRequest = { menuTask = null }) {
                        Column(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clip(RoundedCornerShape(24.dp))
                                .background(Color(0xFF171A22))
                                .padding(18.dp),
                        ) {
                            Text(task.title, fontSize = 16.sp, fontWeight = FontWeight.Bold, color = primary, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Text(
                                text = listOf(task.artist, task.format, formatBytes(task.total)).filter { it.isNotBlank() }.joinToString(" · "),
                                fontSize = 11.sp,
                                color = secondary,
                                modifier = Modifier.padding(top = 3.dp, bottom = 10.dp),
                            )
                            if (task.state == DownloadState.Done) {
                                MenuRow(stringResource(R.string.downloads_song_info), primary) {
                                    menuTask = null
                                    viewModel.openSongInfo(task.songId)
                                }
                                MenuRow(stringResource(R.string.downloads_add_to_library), Color(0xFF7BE3C4)) {
                                    viewModel.addToLibrary(task.songId)
                                    menuTask = null
                                }
                            }
                            when (task.state) {
                                DownloadState.Running, DownloadState.Queued -> MenuRow("暂停", primary) {
                                    viewModel.pause(task.songId); menuTask = null
                                }
                                DownloadState.Paused, DownloadState.Failed -> MenuRow(
                                    if (task.state == DownloadState.Failed) stringResource(R.string.downloads_retry) else stringResource(R.string.downloads_resume),
                                    primary,
                                ) { viewModel.resume(task.songId); menuTask = null }
                                DownloadState.Done -> Unit
                            }
                            if (task.state != DownloadState.Done) {
                                MenuRow(stringResource(R.string.download_cancel), primary) {
                                    viewModel.cancel(task.songId); menuTask = null
                                }
                            }
                            MenuRow(
                                text = stringResource(if (task.state == DownloadState.Done) R.string.downloads_delete_file else R.string.Delete),
                                color = Color(0xFFFFB4B4),
                            ) {
                                menuTask = null
                                viewModel.requestDelete(task.songId)
                            }
                        }
                    }
                }

                // 删除确认（可选连文件一起删）
                if (deleteRequest.ids.isNotEmpty()) {
                    var deleteFiles by remember { mutableStateOf(true) }
                    Dialog(onDismissRequest = { viewModel.dismissDeleteDialog() }) {
                        Column(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clip(RoundedCornerShape(24.dp))
                                .background(Color(0xFF171A22))
                                .padding(18.dp),
                        ) {
                            Text(
                                text = stringResource(R.string.downloads_delete_title, deleteRequest.ids.size),
                                fontSize = 17.sp,
                                fontWeight = FontWeight.Bold,
                                color = primary,
                            )
                            if (deleteRequest.doneCount + deleteRequest.runningCount > 0) {
                                Text(
                                    text = stringResource(
                                        R.string.downloads_delete_sub,
                                        deleteRequest.doneCount,
                                        deleteRequest.runningCount,
                                    ),
                                    fontSize = 11.sp,
                                    color = secondary,
                                    modifier = Modifier.padding(top = 3.dp),
                                )
                            }
                            Spacer(Modifier.height(12.dp))
                            Row(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .clip(RoundedCornerShape(14.dp))
                                    .background(secondary.copy(alpha = 0.07f))
                                    .clickable { deleteFiles = !deleteFiles }
                                    .padding(horizontal = 12.dp, vertical = 11.dp),
                                verticalAlignment = Alignment.CenterVertically,
                            ) {
                                Box(
                                    modifier = Modifier
                                        .size(20.dp)
                                        .clip(RoundedCornerShape(6.dp))
                                        .background(if (deleteFiles) Color(palette.primaryDark) else secondary.copy(alpha = 0.25f)),
                                    contentAlignment = Alignment.Center,
                                ) { if (deleteFiles) Text("✓", fontSize = 11.sp, color = Color.White, fontWeight = FontWeight.Bold) }
                                Spacer(Modifier.width(11.dp))
                                Column(Modifier.weight(1f)) {
                                    Text(stringResource(R.string.downloads_delete_with_file), fontSize = 13.sp, color = primary)
                                    Text(
                                        text = stringResource(R.string.downloads_delete_with_file_sub, formatBytes(deleteRequest.bytes)),
                                        fontSize = 10.sp,
                                        color = secondary.copy(alpha = 0.75f),
                                        modifier = Modifier.padding(top = 2.dp),
                                    )
                                }
                            }
                            Text(
                                text = stringResource(R.string.downloads_delete_record_only),
                                fontSize = 10.sp,
                                color = secondary.copy(alpha = 0.65f),
                                lineHeight = 15.sp,
                                modifier = Modifier.padding(top = 8.dp),
                            )
                            Spacer(Modifier.height(14.dp))
                            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                                Text(
                                    text = stringResource(R.string.Cancel),
                                    fontSize = 13.sp,
                                    color = primary,
                                    textAlign = TextAlign.Center,
                                    modifier = Modifier
                                        .weight(1f)
                                        .clip(RoundedCornerShape(14.dp))
                                        .background(secondary.copy(alpha = 0.10f))
                                        .clickable { viewModel.dismissDeleteDialog() }
                                        .padding(vertical = 12.dp),
                                )
                                Text(
                                    text = stringResource(R.string.downloads_delete_title, deleteRequest.ids.size),
                                    fontSize = 13.sp,
                                    fontWeight = FontWeight.Bold,
                                    color = Color(0xFF1A0F0F),
                                    textAlign = TextAlign.Center,
                                    modifier = Modifier
                                        .weight(1f)
                                        .clip(RoundedCornerShape(14.dp))
                                        .background(Color(0xFFFF8E8E))
                                        .clickable { viewModel.confirmDelete(deleteFiles) }
                                        .padding(vertical = 12.dp),
                                )
                            }
                        }
                    }
                }
            }
        },
    )
}

@Composable
private fun StatCell(value: String, label: String, primary: Color, secondary: Color, modifier: Modifier = Modifier) {
    Column(modifier = modifier, horizontalAlignment = Alignment.CenterHorizontally) {
        Text(value, fontSize = 21.sp, fontWeight = FontWeight.Bold, color = primary)
        Text(label, fontSize = 10.5.sp, color = secondary, modifier = Modifier.padding(top = 2.dp))
    }
}

@Composable
private fun VerticalHairline(secondary: Color) {
    Box(Modifier.width(0.5.dp).height(24.dp).background(secondary.copy(alpha = 0.14f)))
}

@Composable
private fun DrawerRow(
    label: String,
    value: String,
    primary: Color,
    secondary: Color,
    onClick: (() -> Unit)? = null,
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .then(if (onClick != null) Modifier.clickable(onClick = onClick) else Modifier)
            .padding(vertical = 13.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(label, fontSize = 13.sp, color = primary, modifier = Modifier.weight(1f))
        Text(
            text = value,
            fontSize = 11.sp,
            color = secondary,
            maxLines = 1,
            overflow = TextOverflow.MiddleEllipsis,
            modifier = Modifier.widthIn(max = 170.dp),
        )
        if (onClick != null) Text("›", fontSize = 15.sp, color = secondary, modifier = Modifier.padding(start = 6.dp))
    }
    Box(Modifier.fillMaxWidth().height(0.5.dp).background(secondary.copy(alpha = 0.10f)))
}

@Composable
private fun BatchButton(
    text: String,
    primary: Color,
    secondary: Color,
    danger: Boolean = false,
    onClick: () -> Unit,
) {
    Text(
        text = text,
        fontSize = 11.sp,
        color = primary,
        modifier = Modifier
            .clip(RoundedCornerShape(999.dp))
            .background(if (danger) Color(0xFFFF8E8E).copy(alpha = 0.14f) else secondary.copy(alpha = 0.10f))
            .clickable(onClick = onClick)
            .padding(horizontal = 11.dp, vertical = 8.dp),
    )
}

@Composable
private fun MenuRow(text: String, color: Color, onClick: () -> Unit) {
    Text(
        text = text,
        fontSize = 14.sp,
        color = color,
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(12.dp))
            .clickable(onClick = onClick)
            .padding(horizontal = 8.dp, vertical = 12.dp),
    )
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun TaskCard(
    task: DownloadTask,
    selected: Boolean,
    multiSelect: Boolean,
    speed: Long,
    onOpenMenu: () -> Unit,
    onLongPress: () -> Unit,
    onToggleSelect: () -> Unit,
    onPause: () -> Unit,
    onResume: () -> Unit,
    onCancel: () -> Unit,
    onDelete: () -> Unit,
    onAddToLibrary: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val fraction = if (task.total > 0) (task.downloaded.toFloat() / task.total).coerceIn(0f, 1f) else 0f
    val running = task.state == DownloadState.Running
    val etaSeconds = if (running && speed > 0 && task.total > task.downloaded) {
        (task.total - task.downloaded) / speed
    } else 0L

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .glassCard(palette = palette, corner = 22)
            .then(
                if (multiSelect) {
                    Modifier.clickable(onClick = onToggleSelect)
                } else {
                    Modifier.combinedClickable(onClick = onOpenMenu, onLongClick = onLongPress)
                },
            )
            .padding(horizontal = 12.dp, vertical = 11.dp),
    ) {
        Row(verticalAlignment = Alignment.Top) {
            if (multiSelect) {
                Box(
                    modifier = Modifier
                        .padding(top = 14.dp, end = 10.dp)
                        .size(20.dp)
                        .clip(CircleShape)
                        .background(if (selected) Color(palette.primaryDark) else secondary.copy(alpha = 0.20f)),
                    contentAlignment = Alignment.Center,
                ) { if (selected) Text("✓", fontSize = 11.sp, color = Color.White, fontWeight = FontWeight.Bold) }
            }
            CoverTile(
                coverArtPath = task.coverPath,
                audioPath = null,
                maxPx = 96,
                modifier = Modifier
                    .size(48.dp)
                    .clip(RoundedCornerShape(13.dp))
                    .background(Color(palette.primary).copy(alpha = 0.12f)),
            ) {
                Text(task.title.take(1), fontSize = 17.sp, fontWeight = FontWeight.Bold, color = primary)
            }
            Spacer(Modifier.width(11.dp))
            Column(Modifier.weight(1f)) {
                Text(
                    text = task.title,
                    fontSize = 14.5.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = primary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                Row(
                    modifier = Modifier.padding(top = 4.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(5.dp),
                ) {
                    Text(
                        text = task.artist.ifBlank { task.fileName },
                        fontSize = 10.5.sp,
                        color = secondary,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f, fill = false),
                    )
                    if (task.format.isNotBlank()) TagText(task.format, secondary)
                    when (task.state) {
                        DownloadState.Done -> TagText(stringResource(R.string.download_done), Color(0xFF7BE3C4))
                        DownloadState.Running -> TagText(stringResource(R.string.downloads_state_running), Color(0xFF8FB4FF))
                        else -> Unit
                    }
                }
            }
            Column(horizontalAlignment = Alignment.End, modifier = Modifier.padding(start = 8.dp)) {
                Text(
                    text = when (task.state) {
                        DownloadState.Running -> formatSpeed(speed)
                        DownloadState.Queued -> stringResource(R.string.downloads_state_queued)
                        DownloadState.Paused -> stringResource(R.string.downloads_state_paused)
                        DownloadState.Done -> formatBytes(task.total)
                        DownloadState.Failed -> stringResource(R.string.download_failed)
                    },
                    fontSize = 11.5.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = if (running) primary else secondary,
                )
                if (running && etaSeconds > 0) {
                    Text(
                        text = stringResource(R.string.downloads_remaining, formatEta(etaSeconds)),
                        fontSize = 10.sp,
                        color = secondary.copy(alpha = 0.75f),
                        modifier = Modifier.padding(top = 2.dp),
                    )
                }
            }
            if (!multiSelect) {
                Box(
                    modifier = Modifier
                        .padding(start = 6.dp, top = 2.dp)
                        .size(30.dp)
                        .clip(RoundedCornerShape(10.dp))
                        .background(secondary.copy(alpha = 0.10f))
                        .clickable(onClick = onOpenMenu),
                    contentAlignment = Alignment.Center,
                ) { Text("⋯", fontSize = 14.sp, color = secondary) }
            }
        }

        if (task.state == DownloadState.Running || task.state == DownloadState.Paused) {
            Spacer(Modifier.height(9.dp))
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .height(5.dp)
                    .clip(RoundedCornerShape(999.dp))
                    .background(secondary.copy(alpha = 0.16f)),
            ) {
                Box(
                    Modifier
                        .fillMaxWidth(fraction)
                        .height(5.dp)
                        .background(if (task.state == DownloadState.Paused) secondary.copy(alpha = 0.4f) else Color(palette.primaryDark)),
                )
            }
            Spacer(Modifier.height(6.dp))
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    text = stringResource(R.string.downloads_bytes, formatBytes(task.downloaded), formatBytes(task.total)),
                    fontSize = 10.sp,
                    color = secondary.copy(alpha = 0.8f),
                )
                Spacer(Modifier.weight(1f))
                Text(
                    text = "${(fraction * 100).toInt()}%",
                    fontSize = 10.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = if (running) Color(0xFF7BE3C4) else secondary,
                )
            }
        }

        if (!multiSelect) {
            Spacer(Modifier.height(8.dp))
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                when (task.state) {
                    DownloadState.Running, DownloadState.Queued -> {
                        SmallBtn(stringResource(R.string.downloads_pause), secondary, primary, onPause)
                        SmallBtn(stringResource(R.string.download_cancel), secondary, secondary, onCancel)
                    }
                    DownloadState.Paused -> {
                        SmallBtn(stringResource(R.string.downloads_resume), secondary, primary, onResume)
                        SmallBtn(stringResource(R.string.download_cancel), secondary, secondary, onCancel)
                    }
                    DownloadState.Failed -> {
                        SmallBtn(stringResource(R.string.downloads_retry), secondary, primary, onResume)
                        SmallBtn(stringResource(R.string.Delete), secondary, secondary, onDelete)
                    }
                    DownloadState.Done -> {
                        SmallBtn(stringResource(R.string.downloads_add_to_library), Color(0xFF7BE3C4).copy(alpha = 0.16f), Color(0xFF7BE3C4)) {
                            onAddToLibrary()
                        }
                        SmallBtn(stringResource(R.string.Delete), secondary, Color(0xFFFFB4B4), onDelete)
                    }
                }
            }
        }
    }
}

@Composable
private fun TagText(text: String, color: Color) {
    Text(
        text = text,
        fontSize = 9.sp,
        color = color,
        maxLines = 1,
        modifier = Modifier
            .clip(RoundedCornerShape(5.dp))
            .background(color.copy(alpha = 0.13f))
            .padding(horizontal = 5.dp, vertical = 1.dp),
    )
}

@Composable
private fun SmallBtn(text: String, bg: Color, fg: Color, onClick: () -> Unit) {
    Text(
        text = text,
        fontSize = 11.sp,
        color = fg,
        modifier = Modifier
            .clip(RoundedCornerShape(999.dp))
            .background(bg.copy(alpha = 0.10f))
            .clickable(onClick = onClick)
            .padding(horizontal = 11.dp, vertical = 6.dp),
    )
}

@Composable
private fun EmptyDownloads(primary: Color, secondary: Color, hasTasks: Boolean) {
    Column(
        modifier = Modifier.fillMaxWidth().padding(top = 40.dp, bottom = 12.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Box(
            modifier = Modifier.size(58.dp).clip(CircleShape).background(secondary.copy(alpha = 0.10f)),
            contentAlignment = Alignment.Center,
        ) {
            Text("⤓", fontSize = 24.sp, color = secondary)
        }
        Text(
            text = stringResource(
                if (hasTasks) R.string.downloads_filter_empty else R.string.downloads_empty_title,
            ),
            fontSize = 15.sp,
            fontWeight = FontWeight.Medium,
            color = primary,
            modifier = Modifier.padding(top = 16.dp),
        )
        Text(
            text = stringResource(R.string.downloads_empty),
            fontSize = 12.5.sp,
            lineHeight = 19.sp,
            color = secondary,
            textAlign = TextAlign.Center,
            modifier = Modifier.padding(top = 8.dp, start = 32.dp, end = 32.dp),
        )
    }
}

private fun formatBytes(bytes: Long): String = SongDetailFormat.bytes(bytes).ifBlank { "0 B" }

private fun formatSpeed(bytesPerSecond: Long): String = when {
    bytesPerSecond <= 0 -> "—"
    bytesPerSecond >= 1024 * 1024 -> "%.1f MB/s".format(bytesPerSecond / 1024f / 1024f)
    bytesPerSecond >= 1024 -> "%.0f KB/s".format(bytesPerSecond / 1024f)
    bytesPerSecond > 0 -> "$bytesPerSecond B/s"
    else -> "—"
}

private fun formatEta(seconds: Long): String {
    val s = seconds.coerceAtLeast(0)
    return "%02d:%02d".format(s / 60, s % 60)
}
