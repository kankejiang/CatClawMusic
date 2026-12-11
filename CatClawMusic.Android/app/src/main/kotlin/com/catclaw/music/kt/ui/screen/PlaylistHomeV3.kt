package com.catclaw.music.kt.ui.screen

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.material3.TextField
import androidx.compose.material3.TextFieldDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.catclaw.music.kt.R
import com.catclaw.music.kt.data.db.PlaylistCover
import com.catclaw.music.kt.data.db.entity.PlaylistEntity
import com.catclaw.music.kt.data.netease.OnlinePlaylist
import com.catclaw.music.kt.ui.player.CoverTile
import com.catclaw.music.kt.ui.playlist.LxRecommendation
import com.catclaw.music.kt.lxmusic.LxPlaylistItem
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.badgeTintOn
import com.catclaw.music.kt.ui.theme.glassCard
import com.catclaw.music.kt.ui.theme.inkOn

/** 网易云在线歌单 + 本地歌单的统一来源，只用于这张首页的筛选与角标 */
private enum class HomeSource { NETEASE, LOCAL, LX }

private enum class HomeFilter { ALL, NETEASE, LOCAL, LX }

private data class HomeRow(
    val key: String,
    val name: String,
    val songCount: Int,
    val source: HomeSource,
    val online: OnlinePlaylist? = null,
    val local: PlaylistEntity? = null,
    val cover: PlaylistCover? = null,
)

/** 推荐区一条卡片：网易云和 LX 的字段形状不同，这里先统一成画卡片需要的几项 */
private data class HomeRec(
    val key: String,
    val title: String,
    val songCount: Int,
    val coverUrl: String?,
    val isNetease: Boolean,
    val sourceName: String? = null,
    val tint: Color,
    val onClick: () -> Unit,
)

/**
 * 歌单首页 v3：网易云 + LX 双云端、推荐歌单、紧凑的全部歌单。
 *
 * 用一条 LazyColumn 承载所有内容，避免「推荐区固定、下面列表自己再滚一层」导致首屏被切。
 * 歌单排序仍在原来的横向舞台（PlaylistScreen 的 landscape 分支）里保留；竖屏这一版按 v3
 * 设计用紧凑行 + ⋯ 管理，删除走确认弹层。
 */
@Composable
internal fun PlaylistHomeV3(
    playlists: List<PlaylistEntity>,
    covers: Map<Int, PlaylistCover>,
    favoritesCount: Int,
    recentCount: Int,
    neteaseAccountName: String?,
    neteasePlaylists: List<OnlinePlaylist>,
    neteaseRecommendations: List<OnlinePlaylist>,
    lxRecommendations: List<LxRecommendation>,
    lxSourceCount: Int,
    lxLoading: Boolean,
    lxPlaylistIds: Set<Int>,
    draft: String,
    creating: Boolean,
    editingId: Int?,
    draftName: String,
    renameTaken: Boolean,
    onDraft: (String) -> Unit,
    onToggleCreate: () -> Unit,
    onCreate: () -> Unit,
    onOpenFavorites: () -> Unit,
    onOpenRecent: () -> Unit,
    onOpenNeteaseMusic: () -> Unit,
    onOpenLxMusic: () -> Unit,
    onOpenNeteasePlaylist: (OnlinePlaylist) -> Unit,
    onOpenLxPlaylist: (LxPlaylistItem, String) -> Unit = { _, _ -> },
    onDraftName: (String) -> Unit,
    onCancelRename: () -> Unit,
    onSaveRename: (Int) -> Unit,
    onStartRename: (Int, String) -> Unit,
    onOpenPlaylist: (Int) -> Unit,
    onDelete: (Int) -> Unit,
    onRefreshLx: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val neteaseTint = Color(0xFFE46A63)
    val lxTint = Color(0xFF78C9BD)

    var filter by remember { mutableStateOf(HomeFilter.ALL) }
    var expandedLocalId by remember { mutableStateOf<Int?>(null) }
    var pendingDelete by remember { mutableStateOf<PlaylistEntity?>(null) }
    var importChooser by remember { mutableStateOf(false) }

    val rows = remember(playlists, neteasePlaylists, lxPlaylistIds, covers) {
        buildList {
            neteasePlaylists.forEach { p ->
                add(
                    HomeRow(
                        key = "ne-${p.id}",
                        name = p.name,
                        songCount = p.songCount,
                        source = HomeSource.NETEASE,
                        online = p,
                    ),
                )
            }
            playlists.forEach { p ->
                add(
                    HomeRow(
                        key = "local-${p.id}",
                        name = p.name,
                        songCount = p.songCount,
                        source = if (p.id in lxPlaylistIds) HomeSource.LX else HomeSource.LOCAL,
                        local = p,
                        cover = covers[p.id],
                    ),
                )
            }
        }
    }
    val filteredRows = when (filter) {
        HomeFilter.ALL -> rows
        HomeFilter.NETEASE -> rows.filter { it.source == HomeSource.NETEASE }
        HomeFilter.LOCAL -> rows.filter { it.source == HomeSource.LOCAL }
        HomeFilter.LX -> rows.filter { it.source == HomeSource.LX }
    }
    val totalSongs = rows.sumOf { it.songCount }
    val summary = stringResource(
        R.string.playlist_home_summary,
        rows.size,
        totalSongs,
        neteasePlaylists.size,
        lxSourceCount,
    )

    val lxRecommendationCards = buildList {
        lxRecommendations.take(3).forEach { rec ->
            val item = rec.playlist
            add(
                HomeRec(
                    key = "rec-lx-${rec.sourceId}-${item.id}",
                    title = item.name,
                    songCount = item.songCount.toIntOrNull() ?: 0,
                    coverUrl = item.coverUrl,
                    isNetease = false,
                    sourceName = rec.sourceName,
                    tint = lxTint,
                    onClick = { onOpenLxPlaylist(item, rec.sourceId) },
                ),
            )
        }
    }
    // 系统推荐和 LX 推荐各占一行：系统推荐用网易云匿名接口，LX 推荐只借内置源拿歌单数据。
    // 这样不会再把“我的歌单”混进推荐，也能一次看到多张 LX 推荐卡。
    val systemRecommendations = neteaseRecommendations.take(3).map { p ->
        HomeRec(
            key = "rec-ne-${p.id}",
            title = p.name,
            songCount = p.songCount,
            coverUrl = p.coverUrl,
            isNetease = true,
            tint = neteaseTint,
            onClick = { onOpenNeteasePlaylist(p) },
        )
    }

    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(start = 18.dp, end = 18.dp, top = 12.dp, bottom = 168.dp),
    ) {
        item("header") {
            Column(modifier = Modifier.padding(top = 2.dp)) {
                Text(
                    text = "MY COLLECTION",
                    fontSize = 9.5.sp,
                    fontWeight = FontWeight.SemiBold,
                    letterSpacing = 1.8.sp,
                    color = secondary,
                )
                Spacer(Modifier.height(5.dp))
                Text(
                    text = stringResource(R.string.MyPlaylists),
                    fontSize = 27.sp,
                    fontWeight = FontWeight.Bold,
                    letterSpacing = (-0.4).sp,
                    color = ink,
                )
                Spacer(Modifier.height(5.dp))
                Text(
                    text = summary,
                    fontSize = 11.sp,
                    color = secondary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }

        item("stats") {
            Row(
                modifier = Modifier.padding(top = 12.dp).fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(7.dp),
            ) {
                HomeStat(
                    iconRes = R.drawable.ic_favorite,
                    label = stringResource(R.string.playlist_entry_favorites),
                    count = favoritesCount,
                    modifier = Modifier.weight(1f),
                    onClick = onOpenFavorites,
                )
                HomeStat(
                    iconRes = R.drawable.ic_history,
                    label = stringResource(R.string.playlist_entry_recent_short),
                    count = recentCount,
                    modifier = Modifier.weight(1f),
                    onClick = onOpenRecent,
                )
                HomeStat(
                    iconRes = R.drawable.ic_cloud,
                    label = stringResource(R.string.disc_filter_netease),
                    count = neteasePlaylists.size,
                    modifier = Modifier.weight(1f),
                    tint = neteaseTint,
                    onClick = onOpenNeteaseMusic,
                )
                HomeStat(
                    iconRes = R.drawable.ic_spark,
                    label = "LX",
                    count = lxSourceCount,
                    suffix = stringResource(R.string.playlist_source_lx_count_suffix),
                    modifier = Modifier.weight(1f),
                    tint = lxTint,
                    onClick = onOpenLxMusic,
                )
            }
        }

        item("sources") {
            Row(
                modifier = Modifier.padding(top = 10.dp).fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                HomeSourceCard(
                    modifier = Modifier.weight(1f),
                    iconRes = R.drawable.ic_cloud,
                    title = stringResource(R.string.netease_music_entry),
                    status = if (neteaseAccountName.isNullOrBlank()) {
                        stringResource(R.string.playlist_source_logged_out)
                    } else {
                        stringResource(R.string.playlist_source_connected, neteasePlaylists.size)
                    },
                    badge = null,
                    tint = neteaseTint,
                    tintArgb = 0xFFE46A63,
                    onClick = onOpenNeteaseMusic,
                )
                HomeSourceCard(
                    modifier = Modifier.weight(1f),
                    iconRes = R.drawable.ic_spark,
                    title = stringResource(R.string.lx_music_entry),
                    status = if (lxLoading) {
                        stringResource(R.string.playlist_source_lx_loading)
                    } else {
                        stringResource(R.string.playlist_source_lx_sources, lxSourceCount)
                    },
                    badge = null,
                    tint = lxTint,
                    tintArgb = 0xFF78C9BD,
                    onClick = onOpenLxMusic,
                )
            }
        }

        item("chips") {
            Row(
                modifier = Modifier.padding(top = 8.dp).fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(7.dp),
            ) {
                HomeQuickAction(
                    modifier = Modifier.weight(1f),
                    iconRes = R.drawable.ic_spark,
                    label = stringResource(R.string.netease_daily),
                    tint = neteaseTint,
                    onClick = onOpenNeteaseMusic,
                )
                HomeQuickAction(
                    modifier = Modifier.weight(1f),
                    iconRes = R.drawable.ic_radio,
                    label = stringResource(R.string.netease_hero_fm),
                    tint = neteaseTint,
                    onClick = onOpenNeteaseMusic,
                )
                HomeQuickAction(
                    modifier = Modifier.weight(1f),
                    iconRes = R.drawable.ic_rank,
                    label = stringResource(R.string.playlist_lx_rank),
                    tint = lxTint,
                    onClick = onOpenLxMusic,
                )
                HomeQuickAction(
                    modifier = Modifier.weight(1f),
                    iconRes = R.drawable.ic_playlist,
                    label = stringResource(R.string.playlist_lx_playlists),
                    tint = lxTint,
                    onClick = onOpenLxMusic,
                )
            }
        }

        if (systemRecommendations.isNotEmpty()) {
            item("recommend-head") {
                Row(
                    modifier = Modifier.padding(top = 16.dp).fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(
                        text = stringResource(R.string.playlist_section_recommend),
                        fontSize = 15.sp,
                        fontWeight = FontWeight.Bold,
                        color = ink,
                    )
                    Spacer(Modifier.width(6.dp))
                    Icon(
                        painter = painterResource(R.drawable.ic_cloud),
                        contentDescription = null,
                        tint = Color(badgeTintOn(palette, neteaseTint.value.toLong())),
                        modifier = Modifier.size(12.dp),
                    )
                    Spacer(Modifier.width(3.dp))
                    Text(
                        text = stringResource(R.string.playlist_section_cloud),
                        fontSize = 9.sp,
                        color = secondary,
                    )
                    Spacer(Modifier.weight(1f))
                    if (lxRecommendations.isNotEmpty()) {
                        Text(
                            text = stringResource(R.string.playlist_refresh),
                            fontSize = 9.5.sp,
                            color = secondary,
                            modifier = Modifier
                                .clip(RoundedCornerShape(8.dp))
                                .clickable(onClick = onRefreshLx)
                                .padding(horizontal = 5.dp, vertical = 4.dp),
                        )
                    }
                }
            }
            item("recommend-grid") {
                Row(
                    modifier = Modifier.padding(top = 8.dp).fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(9.dp),
                ) {
                    systemRecommendations.forEach { rec ->
                        HomeRecCard(rec = rec, modifier = Modifier.weight(1f))
                    }
                    repeat(3 - systemRecommendations.size) {
                        Spacer(Modifier.weight(1f))
                    }
                }
            }
        }

        if (lxRecommendationCards.isNotEmpty()) {
            item("lx-recommend-head") {
                Row(
                    modifier = Modifier.padding(top = 16.dp).fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(
                        text = stringResource(R.string.playlist_section_lx_recommend),
                        fontSize = 15.sp,
                        fontWeight = FontWeight.Bold,
                        color = ink,
                    )
                    Spacer(Modifier.width(7.dp))
                    Text(
                        text = "${lxRecommendationCards.size}",
                        fontSize = 9.5.sp,
                        color = secondary,
                    )
                    Spacer(Modifier.weight(1f))
                    if (lxRecommendations.isNotEmpty()) {
                        Text(
                            text = stringResource(R.string.playlist_refresh),
                            fontSize = 9.5.sp,
                            color = secondary,
                            modifier = Modifier
                                .clip(RoundedCornerShape(8.dp))
                                .clickable(onClick = onRefreshLx)
                                .padding(horizontal = 5.dp, vertical = 4.dp),
                        )
                    }
                }
            }
            item("lx-recommend-grid") {
                Row(
                    modifier = Modifier.padding(top = 8.dp).fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(9.dp),
                ) {
                    lxRecommendationCards.take(3).forEach { rec ->
                        HomeRecCard(rec = rec, modifier = Modifier.weight(1f))
                    }
                    repeat(3 - lxRecommendationCards.size.coerceAtMost(3)) {
                        Spacer(Modifier.weight(1f))
                    }
                }
            }
        }

        item("all-head") {
            Row(
                modifier = Modifier.padding(top = 16.dp).fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    text = stringResource(R.string.playlist_section_all),
                    fontSize = 15.sp,
                    fontWeight = FontWeight.Bold,
                    color = ink,
                )
                Spacer(Modifier.width(7.dp))
                Text(
                    text = stringResource(R.string.playlist_playlist_count, filteredRows.size),
                    fontSize = 9.5.sp,
                    color = secondary,
                )
            }
        }

        item("filters") {
            Row(
                modifier = Modifier
                    .padding(top = 8.dp)
                    .fillMaxWidth()
                    .horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                HomeFilterPill(
                    label = stringResource(R.string.playlist_filter_all),
                    count = rows.size,
                    selected = filter == HomeFilter.ALL,
                    onClick = { filter = HomeFilter.ALL },
                )
                HomeFilterPill(
                    label = stringResource(R.string.disc_filter_netease),
                    count = rows.count { it.source == HomeSource.NETEASE },
                    selected = filter == HomeFilter.NETEASE,
                    tint = neteaseTint,
                    onClick = { filter = HomeFilter.NETEASE },
                )
                HomeFilterPill(
                    label = stringResource(R.string.playlist_filter_local),
                    count = rows.count { it.source == HomeSource.LOCAL },
                    selected = filter == HomeFilter.LOCAL,
                    onClick = { filter = HomeFilter.LOCAL },
                )
                HomeFilterPill(
                    label = stringResource(R.string.playlist_filter_lx),
                    count = rows.count { it.source == HomeSource.LX },
                    selected = filter == HomeFilter.LX,
                    tint = lxTint,
                    onClick = { filter = HomeFilter.LX },
                )
            }
        }

        item("rows") {
            if (filteredRows.isEmpty()) {
                Text(
                    text = stringResource(R.string.playlist_empty_filter),
                    fontSize = 12.sp,
                    color = secondary,
                    modifier = Modifier
                        .padding(top = 10.dp)
                        .fillMaxWidth()
                        .glassCard(palette = palette, corner = 16)
                        .padding(16.dp),
                )
            } else {
                Column(
                    modifier = Modifier
                        .padding(top = 9.dp)
                        .fillMaxWidth()
                        .glassCard(palette = palette, corner = 17),
                ) {
                    filteredRows.forEachIndexed { index, row ->
                        if (row.local != null && editingId == row.local.id) {
                            RenameRow(
                                draft = draftName,
                                taken = renameTaken,
                                onDraft = onDraftName,
                                onCancel = onCancelRename,
                                onSave = { onSaveRename(row.local.id) },
                            )
                        } else {
                            HomePlaylistRow(
                                row = row,
                                expanded = row.local != null && expandedLocalId == row.local.id,
                                onOpen = {
                                    if (row.online != null) onOpenNeteasePlaylist(row.online)
                                    else row.local?.let { onOpenPlaylist(it.id) }
                                },
                                onMore = {
                                    row.local?.let {
                                        expandedLocalId = if (expandedLocalId == it.id) null else it.id
                                    }
                                },
                                onRename = {
                                    row.local?.let {
                                        expandedLocalId = null
                                        onStartRename(it.id, it.name)
                                    }
                                },
                                onDelete = {
                                    row.local?.let {
                                        expandedLocalId = null
                                        pendingDelete = it
                                    }
                                },
                            )
                        }
                        if (index != filteredRows.lastIndex) {
                            Box(
                                modifier = Modifier
                                    .padding(start = 60.dp, end = 10.dp)
                                    .height(1.dp)
                                    .fillMaxWidth()
                                    .background(Color(palette.textPrimary).copy(alpha = 0.07f)),
                            )
                        }
                    }
                }
            }
        }

        item("create") {
            Column(modifier = Modifier.padding(top = 10.dp)) {
                if (creating) {
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .glassCard(palette = palette, corner = 16)
                            .padding(horizontal = 10.dp, vertical = 7.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        TextField(
                            value = draft,
                            onValueChange = onDraft,
                            placeholder = {
                                Text(stringResource(R.string.playlist_name_hint), color = secondary, fontSize = 12.sp)
                            },
                            singleLine = true,
                            colors = TextFieldDefaults.colors(
                                focusedContainerColor = Color.Transparent,
                                unfocusedContainerColor = Color.Transparent,
                                focusedIndicatorColor = Color.Transparent,
                                unfocusedIndicatorColor = Color.Transparent,
                                focusedTextColor = ink,
                                unfocusedTextColor = ink,
                                cursorColor = Color(palette.primary),
                            ),
                            modifier = Modifier.weight(1f),
                        )
                        Spacer(Modifier.width(6.dp))
                        Text(
                            text = stringResource(R.string.playlist_rename_save),
                            fontSize = 12.sp,
                            fontWeight = FontWeight.SemiBold,
                            color = Color(inkOn(palette.primary)),
                            modifier = Modifier
                                .clip(RoundedCornerShape(11.dp))
                                .background(Color(palette.primary))
                                .clickable(onClick = onCreate)
                                .padding(horizontal = 12.dp, vertical = 9.dp),
                        )
                        Spacer(Modifier.width(4.dp))
                        Text(
                            text = stringResource(R.string.playlist_rename_cancel),
                            fontSize = 12.sp,
                            color = secondary,
                            modifier = Modifier
                                .clip(RoundedCornerShape(11.dp))
                                .clickable(onClick = onToggleCreate)
                                .padding(horizontal = 8.dp, vertical = 9.dp),
                        )
                    }
                    Spacer(Modifier.height(8.dp))
                }

                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    HomeActionButton(
                        modifier = Modifier.weight(1f),
                        iconRes = R.drawable.ic_add,
                        label = stringResource(R.string.playlist_new),
                        accent = false,
                        onClick = onToggleCreate,
                    )
                    HomeActionButton(
                        modifier = Modifier.weight(1f),
                        iconRes = R.drawable.ic_nav_download,
                        label = stringResource(R.string.playlist_import_cloud),
                        accent = true,
                        onClick = { importChooser = true },
                    )
                }
                Text(
                    text = stringResource(R.string.playlist_manage_hint),
                    fontSize = 8.5.sp,
                    color = secondary.copy(alpha = 0.62f),
                    modifier = Modifier.fillMaxWidth().padding(top = 8.dp),
                    textAlign = androidx.compose.ui.text.style.TextAlign.Center,
                )
            }
        }
    }

    pendingDelete?.let { target ->
        GlassDialog(onDismiss = { pendingDelete = null }) {
            Text(
                text = stringResource(R.string.playlist_delete_title),
                fontSize = 17.sp,
                fontWeight = FontWeight.Bold,
                color = ink,
            )
            Spacer(Modifier.height(8.dp))
            Text(
                text = stringResource(R.string.playlist_delete_message, target.name),
                fontSize = 12.sp,
                lineHeight = 18.sp,
                color = secondary,
            )
            Spacer(Modifier.height(16.dp))
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.End,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    text = stringResource(R.string.Cancel),
                    fontSize = 13.sp,
                    color = secondary,
                    modifier = Modifier
                        .clip(RoundedCornerShape(10.dp))
                        .clickable { pendingDelete = null }
                        .padding(horizontal = 12.dp, vertical = 8.dp),
                )
                Spacer(Modifier.width(4.dp))
                Text(
                    text = stringResource(R.string.Delete),
                    fontSize = 13.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = Color(palette.textPrimary),
                    modifier = Modifier
                        .clip(RoundedCornerShape(10.dp))
                        .background(Color(0xFFE46A63).copy(alpha = 0.18f))
                        .clickable {
                            onDelete(target.id)
                            pendingDelete = null
                        }
                        .padding(horizontal = 14.dp, vertical = 8.dp),
                )
            }
        }
    }

    if (importChooser) {
        GlassDialog(onDismiss = { importChooser = false }) {
            Text(
                text = stringResource(R.string.playlist_import_choose),
                fontSize = 17.sp,
                fontWeight = FontWeight.Bold,
                color = ink,
            )
            Spacer(Modifier.height(14.dp))
            ImportOption(
                title = stringResource(R.string.playlist_import_netease),
                tint = neteaseTint,
                iconRes = R.drawable.ic_cloud,
            ) {
                importChooser = false
                onOpenNeteaseMusic()
            }
            Spacer(Modifier.height(8.dp))
            ImportOption(
                title = stringResource(R.string.playlist_import_lx),
                tint = lxTint,
                iconRes = R.drawable.ic_spark,
            ) {
                importChooser = false
                onOpenLxMusic()
            }
        }
    }
}

@Composable
private fun HomeStat(
    iconRes: Int,
    label: String,
    count: Int,
    modifier: Modifier = Modifier,
    tint: Color? = null,
    suffix: String = "",
    onClick: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    Row(
        modifier = modifier
            .height(38.dp)
            .glassCard(palette = palette, corner = 13)
            .clickable(onClick = onClick)
            .padding(horizontal = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.Center,
    ) {
        Icon(
            painter = painterResource(iconRes),
            contentDescription = null,
            tint = tint ?: secondary,
            modifier = Modifier.size(13.dp),
        )
        Spacer(Modifier.width(4.dp))
        Text(text = label, fontSize = 10.sp, fontWeight = FontWeight.Medium, color = ink, maxLines = 1)
        Spacer(Modifier.width(3.dp))
        Text(
            text = if (suffix.isBlank()) "$count" else "$count$suffix",
            fontSize = 9.sp,
            color = secondary,
            maxLines = 1,
        )
    }
}

@Composable
private fun HomeSourceCard(
    iconRes: Int,
    title: String,
    status: String,
    badge: String?,
    tint: Color,
    tintArgb: Long,
    modifier: Modifier = Modifier,
    onClick: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val shape = RoundedCornerShape(16.dp)
    Row(
        modifier = modifier
            .height(62.dp)
            .glassCard(palette = palette, corner = 16)
            .border(1.dp, tint.copy(alpha = 0.26f), shape)
            .clickable(onClick = onClick)
            .padding(horizontal = 9.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            modifier = Modifier
                .size(31.dp)
                .clip(RoundedCornerShape(10.dp))
                .background(Brush.linearGradient(listOf(tint, tint.copy(alpha = 0.62f)))),
            contentAlignment = Alignment.Center,
        ) {
            Icon(
                painter = painterResource(iconRes),
                contentDescription = null,
                tint = Color(0xFFFDF8F4),
                modifier = Modifier.size(17.dp),
            )
        }
        Spacer(Modifier.width(8.dp))
        Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(3.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    text = title,
                    fontSize = 11.5.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = ink,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                if (!badge.isNullOrBlank()) {
                    Spacer(Modifier.width(4.dp))
                    Text(
                        text = badge,
                        fontSize = 7.5.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = Color(badgeTintOn(palette, tintArgb)),
                        modifier = Modifier
                            .clip(RoundedCornerShape(4.dp))
                            .background(tint.copy(alpha = 0.12f))
                            .border(1.dp, tint.copy(alpha = 0.22f), RoundedCornerShape(4.dp))
                            .padding(horizontal = 3.dp, vertical = 1.dp),
                    )
                }
            }
            Text(
                text = status,
                fontSize = 9.2.sp,
                color = secondary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        Icon(
            painter = painterResource(R.drawable.ic_nav_chevron),
            contentDescription = null,
            tint = secondary,
            modifier = Modifier.size(11.dp),
        )
    }
}

@Composable
private fun HomeQuickAction(
    iconRes: Int,
    label: String,
    tint: Color,
    modifier: Modifier = Modifier,
    onClick: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    Column(
        modifier = modifier
            .height(42.dp)
            .glassCard(palette = palette, corner = 13)
            .clickable(onClick = onClick),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.Center,
    ) {
        Icon(
            painter = painterResource(iconRes),
            contentDescription = null,
            tint = tint,
            modifier = Modifier.size(15.dp),
        )
        Spacer(Modifier.height(3.dp))
        Text(
            text = label,
            fontSize = 9.sp,
            color = Color(palette.textSecondary),
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
        )
    }
}

@Composable
private fun HomeRecCard(rec: HomeRec, modifier: Modifier = Modifier) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val badge = if (rec.isNetease) stringResource(R.string.disc_filter_netease) else "LX · ${rec.sourceName.orEmpty()}"
    val meta = buildString {
        append(stringResource(R.string.playlist_count, rec.songCount))
        if (!rec.isNetease && !rec.sourceName.isNullOrBlank()) {
            append(" · ")
            append(rec.sourceName)
        }
    }
    Column(modifier = modifier.clip(RoundedCornerShape(14.dp)).clickable(onClick = rec.onClick)) {
        Box {
            CoverTile(
                coverArtPath = rec.coverUrl,
                audioPath = null,
                maxPx = 320,
                modifier = Modifier
                    .fillMaxWidth()
                    .aspectRatio(1f)
                    .clip(RoundedCornerShape(14.dp))
                    .background(Color(palette.primary).copy(alpha = 0.12f)),
            ) {
                Text(
                    text = rec.title.take(1),
                    fontSize = 24.sp,
                    fontWeight = FontWeight.Bold,
                    color = ink,
                )
            }
            Row(
                modifier = Modifier
                    .align(Alignment.TopStart)
                    .padding(7.dp)
                    .clip(RoundedCornerShape(8.dp))
                    .background(Color(0xFF1C1512).copy(alpha = 0.56f))
                    .border(1.dp, rec.tint.copy(alpha = 0.32f), RoundedCornerShape(8.dp))
                    .padding(horizontal = 5.dp, vertical = 3.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Icon(
                    painter = painterResource(R.drawable.ic_cloud),
                    contentDescription = null,
                    tint = Color(0xFFFDF8F4),
                    modifier = Modifier.size(8.dp),
                )
                Spacer(Modifier.width(3.dp))
                Text(
                    text = badge,
                    fontSize = 8.sp,
                    color = Color(0xFFFDF8F4),
                    maxLines = 1,
                )
            }
            Box(
                modifier = Modifier
                    .align(Alignment.BottomEnd)
                    .padding(7.dp)
                    .size(27.dp)
                    .clip(CircleShape)
                    .background(Color(palette.textPrimary).copy(alpha = 0.92f)),
                contentAlignment = Alignment.Center,
            ) {
                Icon(
                    painter = painterResource(R.drawable.ic_play),
                    contentDescription = null,
                    tint = Color(palette.backgroundStops.last().argb),
                    modifier = Modifier.size(11.dp),
                )
            }
        }
        Text(
            text = rec.title,
            fontSize = 11.5.sp,
            fontWeight = FontWeight.Medium,
            color = ink,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(top = 6.dp, start = 1.dp, end = 1.dp),
        )
        Text(
            text = meta,
            fontSize = 9.sp,
            color = secondary,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(top = 3.dp, start = 1.dp, end = 1.dp),
        )
    }
}

@Composable
private fun HomeFilterPill(
    label: String,
    count: Int,
    selected: Boolean,
    onClick: () -> Unit,
    tint: Color? = null,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val bg = if (selected) {
        (tint ?: Color(palette.primary)).copy(alpha = 0.16f)
    } else {
        Color(palette.textPrimary).copy(alpha = 0.055f)
    }
    Row(
        modifier = Modifier
            .height(30.dp)
            .clip(RoundedCornerShape(15.dp))
            .background(bg)
            .border(
                1.dp,
                if (selected) (tint ?: Color(palette.primary)).copy(alpha = 0.28f)
                else Color(palette.textPrimary).copy(alpha = 0.07f),
                RoundedCornerShape(15.dp),
            )
            .clickable(onClick = onClick)
            .padding(horizontal = 10.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            text = label,
            fontSize = 10.5.sp,
            fontWeight = if (selected) FontWeight.Medium else FontWeight.Normal,
            color = if (selected) ink else secondary,
        )
        Spacer(Modifier.width(4.dp))
        Text(
            text = "$count",
            fontSize = 8.5.sp,
            color = if (selected) ink.copy(alpha = 0.62f) else secondary.copy(alpha = 0.72f),
        )
    }
}

@Composable
private fun HomePlaylistRow(
    row: HomeRow,
    expanded: Boolean,
    onOpen: () -> Unit,
    onMore: () -> Unit,
    onRename: () -> Unit,
    onDelete: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val neteaseTint = Color(0xFFE46A63)
    val lxTint = Color(0xFF78C9BD)
    val sourceTint = when (row.source) {
        HomeSource.NETEASE -> neteaseTint
        HomeSource.LX -> lxTint
        HomeSource.LOCAL -> secondary
    }
    val sourceArgb = when (row.source) {
        HomeSource.NETEASE -> 0xFFE46A63
        HomeSource.LX -> 0xFF78C9BD
        HomeSource.LOCAL -> palette.textSecondary
    }
    Column {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .clickable(onClick = onOpen)
                .padding(horizontal = 9.dp, vertical = 8.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            CoverTile(
                coverArtPath = row.online?.coverUrl ?: row.cover?.coverArtPath,
                audioPath = row.cover?.filePath,
                maxPx = 128,
                modifier = Modifier
                    .size(43.dp)
                    .clip(RoundedCornerShape(12.dp))
                    .background(Color(palette.primary).copy(alpha = 0.12f)),
            ) {
                Text(
                    text = row.name.take(1),
                    fontSize = 17.sp,
                    fontWeight = FontWeight.Bold,
                    color = ink,
                )
            }
            Spacer(Modifier.width(9.dp))
            Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Text(
                    text = row.name,
                    fontSize = 12.5.sp,
                    fontWeight = FontWeight.Medium,
                    color = ink,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        text = when (row.source) {
                            HomeSource.NETEASE -> stringResource(R.string.disc_filter_netease)
                            HomeSource.LX -> stringResource(R.string.playlist_source_lx)
                            HomeSource.LOCAL -> stringResource(R.string.playlist_source_local)
                        },
                        fontSize = 8.5.sp,
                        color = Color(badgeTintOn(palette, sourceArgb)),
                        modifier = Modifier
                            .clip(RoundedCornerShape(5.dp))
                            .background(sourceTint.copy(alpha = 0.12f))
                            .border(1.dp, sourceTint.copy(alpha = 0.20f), RoundedCornerShape(5.dp))
                            .padding(horizontal = 4.dp, vertical = 1.dp),
                    )
                    Spacer(Modifier.width(5.dp))
                    Text(
                        text = stringResource(R.string.playlist_count, row.songCount),
                        fontSize = 9.5.sp,
                        color = secondary,
                    )
                }
            }
            if (row.local != null) {
                Box(
                    modifier = Modifier
                        .size(31.dp)
                        .clip(RoundedCornerShape(9.dp))
                        .clickable(onClick = onMore),
                    contentAlignment = Alignment.Center,
                ) {
                    Icon(
                        painter = painterResource(R.drawable.ic_more),
                        contentDescription = stringResource(R.string.playlist_manage),
                        tint = secondary,
                        modifier = Modifier.size(16.dp),
                    )
                }
            } else {
                Icon(
                    painter = painterResource(R.drawable.ic_nav_chevron),
                    contentDescription = null,
                    tint = secondary,
                    modifier = Modifier.size(12.dp),
                )
            }
        }
        if (expanded) {
            Row(
                modifier = Modifier.padding(start = 61.dp, end = 9.dp, bottom = 8.dp),
                horizontalArrangement = Arrangement.spacedBy(7.dp),
            ) {
                HomeMiniAction(text = stringResource(R.string.playlist_rename), onClick = onRename)
                HomeMiniAction(text = stringResource(R.string.Delete), onClick = onDelete)
            }
        }
    }
}

@Composable
private fun HomeMiniAction(text: String, onClick: () -> Unit) {
    val palette = LocalCatClawPalette.current
    Text(
        text = text,
        fontSize = 10.sp,
        color = Color(palette.textSecondary),
        modifier = Modifier
            .clip(RoundedCornerShape(8.dp))
            .background(Color(palette.textPrimary).copy(alpha = 0.07f))
            .clickable(onClick = onClick)
            .padding(horizontal = 9.dp, vertical = 5.dp),
    )
}

@Composable
private fun HomeActionButton(
    iconRes: Int,
    label: String,
    accent: Boolean,
    modifier: Modifier = Modifier,
    onClick: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val tint = if (accent) Color(0xFFE46A63) else Color(palette.textSecondary)
    Row(
        modifier = modifier
            .height(43.dp)
            .glassCard(palette = palette, corner = 14)
            .border(1.dp, tint.copy(alpha = if (accent) 0.25f else 0.10f), RoundedCornerShape(14.dp))
            .clickable(onClick = onClick),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.Center,
    ) {
        Icon(
            painter = painterResource(iconRes),
            contentDescription = null,
            tint = tint,
            modifier = Modifier.size(15.dp),
        )
        Spacer(Modifier.width(6.dp))
        Text(
            text = label,
            fontSize = 11.sp,
            fontWeight = FontWeight.Medium,
            color = Color(palette.textPrimary),
        )
    }
}

@Composable
private fun ImportOption(
    title: String,
    tint: Color,
    iconRes: Int,
    onClick: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .heightIn(min = 46.dp)
            .clip(RoundedCornerShape(13.dp))
            .background(tint.copy(alpha = 0.10f))
            .border(1.dp, tint.copy(alpha = 0.22f), RoundedCornerShape(13.dp))
            .clickable(onClick = onClick)
            .padding(horizontal = 12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Icon(
            painter = painterResource(iconRes),
            contentDescription = null,
            tint = tint,
            modifier = Modifier.size(17.dp),
        )
        Spacer(Modifier.width(9.dp))
        Text(
            text = title,
            fontSize = 12.5.sp,
            color = Color(palette.textPrimary),
            modifier = Modifier.weight(1f),
        )
        Icon(
            painter = painterResource(R.drawable.ic_nav_chevron),
            contentDescription = null,
            tint = Color(palette.textSecondary),
            modifier = Modifier.size(12.dp),
        )
    }
}


/** 深色实底 + 外圈压暗的玻璃弹层；避免默认 Dialog 的透明卡面把下面的歌单行透出来 */
@Composable
private fun GlassDialog(
    onDismiss: () -> Unit,
    content: @Composable ColumnScope.() -> Unit,
) {
    val palette = LocalCatClawPalette.current
    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false),
    ) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(Color.Black.copy(alpha = 0.48f)),
            contentAlignment = Alignment.Center,
        ) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 24.dp)
                    .clip(RoundedCornerShape(22.dp))
                    .background(Color(palette.backgroundStops.last().argb).copy(alpha = 0.96f))
                    .border(
                        1.dp,
                        Color(palette.textPrimary).copy(alpha = 0.14f),
                        RoundedCornerShape(22.dp),
                    )
                    .padding(20.dp),
                content = content,
            )
        }
    }
}
