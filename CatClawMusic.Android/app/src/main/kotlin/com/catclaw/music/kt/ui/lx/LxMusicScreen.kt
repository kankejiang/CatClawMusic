package com.catclaw.music.kt.ui.lx

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.music.kt.R
import com.catclaw.music.kt.lxmusic.LxBoard
import com.catclaw.music.kt.lxmusic.LxMusicRepository
import com.catclaw.music.kt.lxmusic.LxPlaylistGroupResult
import com.catclaw.music.kt.lxmusic.LxPlaylistItem
import com.catclaw.music.kt.lxmusic.LxQuality
import com.catclaw.music.kt.lxmusic.LxSong
import com.catclaw.music.kt.lxmusic.LxSongGroupResult
import com.catclaw.music.kt.lxmusic.LxSongListTag
import com.catclaw.music.kt.lxmusic.LxSourceRegistry
import com.catclaw.music.kt.ui.player.CoverTile
import com.catclaw.music.kt.ui.song.AddToPlaylistDialog
import com.catclaw.music.kt.ui.components.RdLoadMore
import com.catclaw.music.kt.ui.components.RdSectionHeader
import com.catclaw.music.kt.ui.components.RdPlaylistCard
import com.catclaw.music.kt.ui.components.RdRankCard
import com.catclaw.music.kt.ui.components.RdSongRow
import com.catclaw.music.kt.ui.components.RdSegTabs
import com.catclaw.music.kt.ui.components.RdTopBar
import com.catclaw.music.kt.ui.components.RdTag
import com.catclaw.music.kt.ui.components.RdTabsBar
import com.catclaw.music.kt.ui.theme.BackTile
import com.catclaw.music.kt.ui.theme.EmptyState
import com.catclaw.music.kt.ui.theme.GlassChip
import com.catclaw.music.kt.ui.theme.GlassSearchField
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.PillLabel
import com.catclaw.music.kt.ui.theme.glassCard
import com.catclaw.music.kt.ui.theme.highlightOnGlassCard
import kotlinx.coroutines.launch
import androidx.compose.ui.res.stringResource

/**
 * LX 音乐页：搜索 / 排行榜 / 歌单广场。
 *
 * 数据全部来自 lx 内置源；播放地址来自用户音源脚本（P3）。
 * 视觉沿用全 app 的玻璃零件（BackTile / PillLabel / GlassChip / GlassSearchField / EmptyState），
 * 颜色一律走 [LocalCatClawPalette]。
 */
@Composable
fun LxMusicScreen(
    onBack: () -> Unit,
    onOpenScripts: () -> Unit,
    onOpenSettings: () -> Unit,
    /** 从歌单首页的 LX 推荐卡进来时，直接打开对应歌单 */
    initialPlaylist: com.catclaw.music.kt.lxmusic.LxPlaylistItem? = null,
    initialSource: String = "",
    onInitialConsumed: () -> Unit = {},
    viewModel: LxMusicViewModel = hiltViewModel(),
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val accent = Color(highlightOnGlassCard(palette))
    val state by viewModel.state.collectAsStateWithLifecycle()
    var hint by remember { mutableStateOf<String?>(null) }
    var utilTab by remember { mutableIntStateOf(-1) }

    LaunchedEffect(Unit) { viewModel.refreshHot() }
    LaunchedEffect(initialPlaylist?.id, initialSource) {
        val item = initialPlaylist ?: return@LaunchedEffect
        viewModel.openPlaylist(item, initialSource)
        onInitialConsumed()
    }
    LaunchedEffect(state.hint) {
        state.hint?.let {
            hint = it
            viewModel.consumeHint()
        }
    }

    Column(modifier = Modifier.fillMaxSize().statusBarsPadding().padding(horizontal = 16.dp)) {
        if (utilTab < 0) {
            RdTopBar(
                title = stringResource(R.string.lx_entry_title),
                subtitle = stringResource(R.string.lx_header_subtitle),
                onBack = onBack,
                backDescription = stringResource(R.string.lx_back),
            )
        }

        RdTabsBar(
            titles = listOf(
                stringResource(R.string.lx_search),
                stringResource(R.string.lx_board),
                stringResource(R.string.lx_playlist),
                stringResource(R.string.lx_settings),
                stringResource(R.string.lx_scripts),
            ),
            selected = if (utilTab < 0) state.tab else utilTab,
            onSelect = { index ->
                if (index <= 2) {
                    utilTab = -1
                    viewModel.selectTab(index)
                } else {
                    utilTab = index
                }
            },
        )

        if (utilTab < 0) {
            SourceRow(
                current = state.source,
                enabledSources = state.enabledSources,
                onSelect = viewModel::selectSource,
            )
        }

        hint?.let {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(top = 6.dp)
                    .glassCard(palette = palette, corner = 12)
                    .padding(horizontal = 12.dp, vertical = 7.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(text = "♪", fontSize = 12.sp, color = accent)
                Spacer(Modifier.width(8.dp))
                Text(text = it, color = Color(palette.textPrimary), fontSize = 12.sp, maxLines = 2)
            }
        }

        when {
            utilTab == 3 -> LxSettingsScreen(onBack = { utilTab = -1 })
            utilTab == 4 -> LxScriptsScreen(onBack = { utilTab = -1 })
            state.tab == LxMusicViewModel.TAB_BOARD -> BoardContent(state, viewModel)
            state.tab == LxMusicViewModel.TAB_SONGLIST -> SongListContent(state, viewModel)
            else -> SearchContent(state, viewModel)
        }
    }

    state.addSongs?.let {
        AddToPlaylistDialog(
            title = stringResource(R.string.lx_add_to_playlist),
            playlists = state.playlistOptions,
            onPick = viewModel::confirmAddToPlaylist,
            onDismiss = viewModel::cancelAddToPlaylist,
        )
    }
}

// ───────────────────────────── 顶部导航 ─────────────────────────────

/** 顶栏右侧的紧凑胶囊：12sp + 7dp 内边距，比全局 44dp 的 PillLabel 更适合并排三件套。 */
@Composable
private fun LxTopAction(text: String, onClick: () -> Unit) {
    PillLabel(text = text, onClick = onClick, filled = false)
}


@Composable
private fun SourceRow(
    current: String,
    enabledSources: List<String>,
    onSelect: (String) -> Unit,
) {
    val sources = LxSourceRegistry.ALL.filter { it.id in enabledSources }
    FlowRow(
        modifier = Modifier.fillMaxWidth().padding(top = 10.dp),
        horizontalArrangement = Arrangement.spacedBy(6.dp),
        verticalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        GlassChip(
            label = stringResource(R.string.lx_source_all),
            selected = current == LxMusicRepository.SOURCE_ALL,
            onClick = { onSelect(LxMusicRepository.SOURCE_ALL) },
        )
        sources.forEach { source ->
            GlassChip(
                label = source.name,
                selected = current == source.id,
                onClick = { onSelect(source.id) },
            )
        }
    }
}

/** 搜索按钮：与 compact 搜索框同高（42dp）的亮玻璃块，替代原来又大又圆的胶囊。 */
@Composable
private fun LxSearchButton(text: String, onClick: () -> Unit) {
    PillLabel(text = text, onClick = onClick, filled = true)
}

@Composable
private fun LxMiniToggle(
    options: List<String>,
    selectedIndex: Int,
    onSelect: (Int) -> Unit,
    modifier: Modifier = Modifier,
) {
    RdSegTabs(options = options, selected = selectedIndex, onSelect = onSelect, modifier = modifier)
}

@Composable
private fun SearchContent(state: LxMusicViewModel.UiState, viewModel: LxMusicViewModel) {
    val palette = LocalCatClawPalette.current
    val secondary = Color(palette.textSecondary)
    var query by rememberSaveable { mutableStateOf(state.query) }
    LaunchedEffect(state.query) {
        if (state.query != query) query = state.query
    }

    Row(
        modifier = Modifier.fillMaxWidth().padding(top = 12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        GlassSearchField(
            query = query,
            onChange = {
                query = it
                viewModel.onQueryChanged(it)
            },
            placeholder = stringResource(R.string.lx_search_placeholder),
            modifier = Modifier.weight(1f),
            onSearch = { viewModel.search(query) },
            compact = true,
        )
        Spacer(Modifier.width(8.dp))
        LxSearchButton(
            text = stringResource(R.string.lx_search),
            onClick = { viewModel.search(query) },
        )
    }

    LxMiniToggle(
        options = listOf(stringResource(R.string.lx_music), stringResource(R.string.lx_playlist)),
        selectedIndex = if (state.searchType == LxMusicViewModel.SearchType.MUSIC) 0 else 1,
        onSelect = { index ->
            viewModel.selectSearchType(
                if (index == 0) LxMusicViewModel.SearchType.MUSIC else LxMusicViewModel.SearchType.SONGLIST,
            )
        },
        modifier = Modifier.padding(top = 8.dp),
    )

    // 输入联想了就盖在结果区上方（lx 的 tipSearch）
    if (state.tips.isNotEmpty() && query.isNotBlank()) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(top = 8.dp)
                .glassCard(palette = palette, corner = 18)
                .padding(vertical = 4.dp),
        ) {
            state.tips.forEach { tip ->
                Text(
                    text = tip,
                    fontSize = 14.sp,
                    color = Color(palette.textPrimary),
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier
                        .fillMaxWidth()
                        .clickable {
                            query = tip
                            viewModel.search(tip)
                        }
                        .padding(horizontal = 14.dp, vertical = 10.dp),
                )
            }
        }
    }

    val isEmptyQuery = state.query.isBlank() && state.groups.isEmpty() && state.playlistGroups.isEmpty()
    when {
        state.loading -> SkeletonList(count = 8)
        state.error != null && state.groups.isEmpty() && state.playlistGroups.isEmpty() -> EmptyState(
            hint = state.error.orEmpty(),
            iconRes = R.drawable.ic_search,
            modifier = Modifier.padding(top = 24.dp),
        )

        isEmptyQuery -> BlankSearchContent(state, viewModel) { word ->
            query = word
            viewModel.search(word)
        }

        else -> {
            if (state.searchType == LxMusicViewModel.SearchType.SONGLIST) {
                LazyColumn(
                        modifier = Modifier.fillMaxSize(),
                        contentPadding = androidx.compose.foundation.layout.PaddingValues(bottom = 24.dp),
                    ) {
                    state.playlistGroups.forEach { group ->
                        item(key = "pl-header-${group.source}") {
                            GroupHeader(source = group.source, suffix = stringResource(R.string.lx_playlist_count, group.items.size))
                        }
                        items(
                            count = (group.items.size + 1) / 2,
                            key = { "${group.source}-row-$it" },
                        ) { rowIndex ->
                            Row(
                                modifier = Modifier.fillMaxWidth().padding(vertical = 5.dp),
                                horizontalArrangement = Arrangement.spacedBy(12.dp),
                            ) {
                                group.items.getOrNull(rowIndex * 2)?.let { item ->
                                    RdPlaylistCard(
                                        coverUrl = item.coverUrl,
                                        name = item.name,
                                        meta = playlistMeta(item),
                                        onClick = { viewModel.openPlaylist(item, group.source) },
                                        modifier = Modifier.weight(1f),
                                        fillWidth = true,
                                    )
                                } ?: Spacer(Modifier.weight(1f))
                                group.items.getOrNull(rowIndex * 2 + 1)?.let { item ->
                                    RdPlaylistCard(
                                        coverUrl = item.coverUrl,
                                        name = item.name,
                                        meta = playlistMeta(item),
                                        onClick = { viewModel.openPlaylist(item, group.source) },
                                        modifier = Modifier.weight(1f),
                                        fillWidth = true,
                                    )
                                } ?: Spacer(Modifier.weight(1f))
                            }
                        }
                    }
                    item {
                        LoadMoreRow(
                            hasMore = state.hasMore,
                            loading = state.loadingMore,
                            onLoadMore = viewModel::loadMore,
                            endText = stringResource(R.string.lx_no_more_playlists),
                            secondary = secondary,
                        )
                    }
                }
            } else {
                LazyColumn(
                        modifier = Modifier.fillMaxSize(),
                        contentPadding = androidx.compose.foundation.layout.PaddingValues(bottom = 24.dp),
                    ) {
                    state.groups.forEach { group ->
                        item(key = "header-${group.source}") { GroupHeader(group) }
                        items(group.songs, key = { it.remoteId }) { song ->
                            LxSongRow(
                                song = song,
                                state = state,
                                viewModel = viewModel,
                                onPlay = { viewModel.play(song, group.songs) },
                            )
                        }
                    }
                    item {
                        LoadMoreRow(
                            hasMore = state.hasMore,
                            loading = state.loadingMore,
                            onLoadMore = viewModel::loadMore,
                            endText = stringResource(R.string.lx_no_more_results),
                            secondary = secondary,
                        )
                    }
                }
            }
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun BlankSearchContent(
    state: LxMusicViewModel.UiState,
    viewModel: LxMusicViewModel,
    onWord: (String) -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val secondary = Color(palette.textSecondary)
    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = androidx.compose.foundation.layout.PaddingValues(bottom = 24.dp),
    ) {
        if (state.showHistorySearch && state.history.isNotEmpty()) {
            item {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    SectionTitle(stringResource(R.string.lx_search_history))
                    Spacer(Modifier.weight(1f))
                    GlassChip(
                        label = stringResource(R.string.lx_clear),
                        selected = false,
                        onClick = viewModel::clearHistory,
                        compact = true,
                    )
                }
            }
            item {
                FlowRow(
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                    verticalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    state.history.forEach { word ->
                        GlassChip(
                            label = word,
                            selected = false,
                            onClick = { onWord(word) },
                            compact = true,
                        )
                    }
                }
            }
        }
        if (state.showHotSearch && state.hot.isNotEmpty()) {
            item {
                SectionTitle(stringResource(R.string.lx_hot_search))
            }
            item {
                FlowRow(
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                    verticalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    state.hot.forEach { word ->
                        GlassChip(
                            label = word,
                            selected = false,
                            onClick = { onWord(word) },
                            compact = true,
                        )
                    }
                }
            }
        }
        if ((!state.showHistorySearch || state.history.isEmpty()) && (!state.showHotSearch || state.hot.isEmpty())) {
            item {
                EmptyState(
                    hint = stringResource(R.string.lx_search_input_hint),
                    iconRes = R.drawable.ic_search,
                    modifier = Modifier.padding(top = 24.dp),
                )
            }
        }
        item {
            Text(
                text = stringResource(R.string.lx_play_hint),
                fontSize = 11.sp,
                color = secondary.copy(alpha = 0.75f),
                modifier = Modifier.padding(top = 20.dp),
            )
        }
    }
}

// ───────────────────────────── 排行榜 ─────────────────────────────

@Composable
private fun BoardContent(state: LxMusicViewModel.UiState, viewModel: LxMusicViewModel) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val board: LxBoard? = state.board
    if (board != null) {
        SongPaneHeader(
            title = board.name,
            subtitle = stringResource(R.string.lx_total_songs, state.boardSongs.size),
            accent = Color(highlightOnGlassCard(palette)),
            titleColor = primary,
            onBack = viewModel::closeBoard,
            onPlayAll = if (state.boardSongs.isEmpty()) null else ({ viewModel.playAll(state.boardSongs) }),
            onImport = viewModel::importCurrent,
        )
        if (state.tabLoading) SkeletonList(count = 8)
        else LazyColumn(
                        modifier = Modifier.fillMaxSize(),
                        contentPadding = androidx.compose.foundation.layout.PaddingValues(bottom = 24.dp),
                    ) {
            items(state.boardSongs, key = { it.remoteId }) { song ->
                LxSongRow(
                    song = song,
                    state = state,
                    viewModel = viewModel,
                    onPlay = { viewModel.play(song, state.boardSongs) },
                )
            }
            item {
                LoadMoreRow(
                    hasMore = state.boardHasMore,
                    loading = state.boardLoadingMore,
                    onLoadMore = viewModel::loadMoreBoardSongs,
                    endText = stringResource(R.string.lx_no_more_songs),
                    secondary = secondary,
                )
            }
        }
        return
    }
    when {
        state.tabLoading -> SkeletonList(count = 10)
        state.boards.isEmpty() -> EmptyState(
            hint = stringResource(R.string.lx_board_empty),
            iconRes = R.drawable.ic_nav_folder,
            modifier = Modifier.padding(top = 24.dp),
        )
        else -> LazyColumn(
                        modifier = Modifier.fillMaxSize(),
                        contentPadding = androidx.compose.foundation.layout.PaddingValues(bottom = 24.dp),
                    ) {
            item { SectionTitle("榜单") }
            items(count = (state.boards.size + 1) / 2, key = { "board-row-" + it }) { rowIndex ->
                Row(
                    modifier = Modifier.fillMaxWidth().padding(vertical = 5.dp),
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    state.boards.getOrNull(rowIndex * 2)?.let { board ->
                        RdRankCard(
                            name = board.name,
                            meta = stringResource(R.string.lx_board),
                            onClick = { viewModel.openBoard(board) },
                            modifier = Modifier.weight(1f),
                            fillWidth = true,
                        )
                    } ?: Spacer(Modifier.weight(1f))
                    state.boards.getOrNull(rowIndex * 2 + 1)?.let { board ->
                        RdRankCard(
                            name = board.name,
                            meta = stringResource(R.string.lx_board),
                            onClick = { viewModel.openBoard(board) },
                            modifier = Modifier.weight(1f),
                            fillWidth = true,
                        )
                    } ?: Spacer(Modifier.weight(1f))
                }
            }
        }
    }
}


// ───────────────────────────── 歌单广场 ─────────────────────────────

@Composable
private fun SongListContent(state: LxMusicViewModel.UiState, viewModel: LxMusicViewModel) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val playlist = state.playlist
    if (playlist != null) {
        SongPaneHeader(
            title = playlist.name,
            subtitle = listOf(playlist.author, playlist.playCount).filter { it.isNotBlank() }.joinToString(" · ")
                .ifBlank { stringResource(R.string.lx_total_songs, state.playlistSongs.size) },
            accent = Color(highlightOnGlassCard(palette)),
            titleColor = primary,
            onBack = viewModel::closePlaylist,
            onPlayAll = if (state.playlistSongs.isEmpty()) null else ({ viewModel.playAll(state.playlistSongs) }),
            onImport = viewModel::importCurrent,
        )
        if (state.tabLoading) SkeletonList(count = 8)
        else LazyColumn(
                        modifier = Modifier.fillMaxSize(),
                        contentPadding = androidx.compose.foundation.layout.PaddingValues(bottom = 24.dp),
                    ) {
            items(state.playlistSongs, key = { it.remoteId }) { song ->
                LxSongRow(
                    song = song,
                    state = state,
                    viewModel = viewModel,
                    onPlay = { viewModel.play(song, state.playlistSongs) },
                )
            }
            item {
                LoadMoreRow(
                    hasMore = state.playlistHasMore,
                    loading = state.playlistLoadingMore,
                    onLoadMore = viewModel::loadMorePlaylistSongs,
                    endText = stringResource(R.string.lx_no_more_songs),
                    secondary = secondary,
                )
            }
        }
        return
    }

    when {
        state.tabLoading -> SkeletonGrid()
        state.songLists.isEmpty() -> EmptyState(
            hint = stringResource(R.string.lx_playlist_empty),
            iconRes = R.drawable.ic_playlist,
            modifier = Modifier.padding(top = 24.dp),
        )
        else -> Column(modifier = Modifier.fillMaxSize()) {
            if (state.songListSorts.isNotEmpty()) {
                LxMiniToggle(
                    options = state.songListSorts.map { it.name },
                    selectedIndex = state.songListSorts.indexOfFirst { it.id == state.sortId }.coerceAtLeast(0),
                    onSelect = { index ->
                        val sort = state.songListSorts.getOrNull(index) ?: return@LxMiniToggle
                        viewModel.loadSongLists(state.songListTagId, sort.id)
                    },
                    modifier = Modifier.padding(top = 12.dp),
                )
            }
            LazyRow(
                modifier = Modifier.padding(top = 8.dp),
                horizontalArrangement = Arrangement.spacedBy(6.dp),
                contentPadding = androidx.compose.foundation.layout.PaddingValues(end = 8.dp),
            ) {
                item {
                    GlassChip(
                        label = stringResource(R.string.lx_source_all),
                        selected = state.songListTagId.isBlank(),
                        onClick = { viewModel.loadSongLists("") },
                        compact = true,
                    )
                }
                items(state.songListTags, key = { "tag-${it.id}" }) { tag: LxSongListTag ->
                    GlassChip(
                        label = tag.name,
                        selected = state.songListTagId == tag.id,
                        onClick = { viewModel.loadSongLists(tag.id) },
                        compact = true,
                    )
                }
            }
            Spacer(Modifier.height(6.dp))
            LazyVerticalGrid(
                columns = GridCells.Fixed(2),
                modifier = Modifier.fillMaxSize(),
                horizontalArrangement = Arrangement.spacedBy(12.dp),
                verticalArrangement = Arrangement.spacedBy(16.dp),
                contentPadding = androidx.compose.foundation.layout.PaddingValues(bottom = 24.dp),
            ) {
                items(state.songLists, key = { it.id }) { item ->
                    PlaylistCard(item) { viewModel.openPlaylist(item) }
                }
                item(span = { androidx.compose.foundation.lazy.grid.GridItemSpan(maxLineSpan) }) {
                    LoadMoreRow(
                        hasMore = state.songListHasMore,
                        loading = state.songListLoadingMore,
                        onLoadMore = viewModel::loadMoreSongLists,
                        endText = stringResource(R.string.lx_no_more_playlists),
                        secondary = secondary,
                    )
                }
            }
        }
    }
    // 供编译器保留 primary/secondary 引用（小屏/空态用色）
    @Suppress("UNUSED_VARIABLE")
    val unused = primary to secondary
}


@Composable
private fun playlistMeta(item: LxPlaylistItem): String = listOf(
    item.playCount,
    item.songCount.takeIf { it.isNotBlank() }?.let { stringResource(R.string.lx_song_count_text, it) },
    item.author,
)
    .filterNotNull()
    .filter { it.isNotBlank() }
    .joinToString(" · ")

@Composable
private fun PlaylistCard(item: LxPlaylistItem, onClick: () -> Unit) {
    RdPlaylistCard(
        coverUrl = item.coverUrl,
        name = item.name,
        meta = playlistMeta(item),
        onClick = onClick,
        fillWidth = true,
    )
}


// ───────────────────────────── 歌曲行 ─────────────────────────────

@Composable
private fun LxSongRow(
    song: LxSong,
    state: LxMusicViewModel.UiState,
    viewModel: LxMusicViewModel,
    onPlay: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val secondary = Color(palette.textSecondary)
    val scope = rememberCoroutineScope()
    val clipboard = LocalClipboardManager.current
    var cover by remember(song.remoteId) { mutableStateOf(song.img) }
    var menuOpen by remember(song.remoteId) { mutableStateOf(false) }

    LaunchedEffect(song.remoteId) {
        if (cover.isNullOrBlank()) cover = viewModel.coverFor(song)
    }

    val sourceName = LxSourceRegistry.byId(song.source)?.name ?: song.source
    val noLinkHint = stringResource(R.string.lx_detail_no_link)
    val copiedHint = stringResource(R.string.lx_link_copied)
    val subtitle = buildList {
        if (song.singer.isNotBlank()) add(song.singer)
        if (state.showAlbum && song.albumName.isNotBlank()) add(song.albumName)
        if (state.showSource) add(sourceName)
    }.joinToString(" · ")

    RdSongRow(
        title = song.name,
        subtitle = subtitle,
        coverUrl = cover,
        onClick = onPlay,
        titleBadge = { QualityBadge(song) },
        trailing = {
            Row(verticalAlignment = Alignment.CenterVertically) {
                if (state.showInterval && song.interval.isNotBlank()) {
                    Text(
                        text = song.interval,
                        fontSize = 11.sp,
                        color = secondary.copy(alpha = 0.75f),
                        modifier = Modifier.padding(end = 2.dp),
                    )
                }
                Box(
                    modifier = Modifier
                        .size(32.dp)
                        .clip(RoundedCornerShape(10.dp))
                        .clickable { menuOpen = true },
                    contentAlignment = Alignment.Center,
                ) {
                    Text("⋯", fontSize = 18.sp, fontWeight = FontWeight.Bold, color = secondary)
                    DropdownMenu(expanded = menuOpen, onDismissRequest = { menuOpen = false }) {
                        DropdownMenuItem(
                            text = { Text(stringResource(R.string.lx_next_play)) },
                            onClick = { menuOpen = false; viewModel.playNext(song) },
                        )
                        DropdownMenuItem(
                            text = { Text(stringResource(R.string.lx_add_to_playlist)) },
                            onClick = { menuOpen = false; viewModel.beginAddToPlaylist(song) },
                        )
                        DropdownMenuItem(
                            text = { Text(stringResource(R.string.lx_download)) },
                            onClick = { menuOpen = false; viewModel.download(song) },
                        )
                        DropdownMenuItem(
                            text = { Text(stringResource(R.string.lx_copy_link)) },
                            onClick = {
                                menuOpen = false
                                scope.launch {
                                    val url = viewModel.detailUrl(song)
                                    if (url.isNullOrBlank()) {
                                        viewModel.setHint(noLinkHint)
                                    } else {
                                        clipboard.setText(AnnotatedString(url))
                                        viewModel.setHint(copiedHint)
                                    }
                                }
                            },
                        )
                    }
                }
            }
        },
    )
}

@Composable
private fun QualityBadge(song: LxSong) {
    val quality = LxQuality.badgeQuality(song.qualities) ?: return
    val label = when (quality) {
        LxQuality.FLAC24BIT -> "24bit"
        LxQuality.FLAC -> stringResource(R.string.lx_quality_lossless)
        LxQuality.K320 -> "320K"
        else -> return
    }
    RdTag(
        text = label,
        color = Color(highlightOnGlassCard(LocalCatClawPalette.current)),
        modifier = Modifier.padding(start = 6.dp),
    )
}

@Composable
private fun GroupHeader(group: LxSongGroupResult) {
    GroupHeader(source = group.source, suffix = stringResource(R.string.lx_song_count, group.songs.size))
}

@Composable
private fun GroupHeader(source: String, suffix: String) {
    val name = LxSourceRegistry.byId(source)?.name ?: source
    RdSectionHeader(title = name, action = suffix, onAction = null)
}

@Composable
private fun SectionTitle(title: String) {
    RdSectionHeader(title = title)
}

@Composable
private fun SongPaneHeader(
    title: String,
    subtitle: String,
    accent: Color,
    titleColor: Color,
    onBack: () -> Unit,
    onPlayAll: (() -> Unit)?,
    onImport: () -> Unit,
) {
    RdTopBar(
        title = title,
        subtitle = subtitle,
        onBack = onBack,
        backDescription = stringResource(R.string.lx_back),
        actions = {
            if (onPlayAll != null) {
                Spacer(Modifier.width(8.dp))
                LxTopAction(text = stringResource(R.string.lx_play_all), onClick = onPlayAll)
            }
            Spacer(Modifier.width(8.dp))
            LxTopAction(text = stringResource(R.string.lx_import_to_playlist), onClick = onImport)
        },
    )
}

@Composable
private fun LoadMoreRow(
    hasMore: Boolean,
    loading: Boolean,
    onLoadMore: () -> Unit,
    endText: String,
    secondary: Color,
) {
    if (hasMore || loading) {
        RdLoadMore(loading = loading, hasMore = hasMore, onLoadMore = onLoadMore)
    } else {
        Box(
            modifier = Modifier.fillMaxWidth().padding(vertical = 14.dp),
            contentAlignment = Alignment.Center,
        ) {
            Text(text = endText, fontSize = 11.5.sp, color = secondary)
        }
    }
}

@Composable
private fun SkeletonList(count: Int) {
    val ink = Color(LocalCatClawPalette.current.textPrimary)
    Column(modifier = Modifier.fillMaxSize().padding(top = 8.dp)) {
        repeat(count) {
            Row(
                modifier = Modifier.fillMaxWidth().padding(vertical = 7.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                Box(
                    modifier = Modifier
                        .size(48.dp)
                        .clip(RoundedCornerShape(14.dp))
                        .background(ink.copy(alpha = 0.07f)),
                )
                Column(modifier = Modifier.weight(1f)) {
                    Box(
                        modifier = Modifier
                            .fillMaxWidth(0.62f)
                            .height(13.dp)
                            .clip(RoundedCornerShape(4.dp))
                            .background(ink.copy(alpha = 0.09f)),
                    )
                    Spacer(Modifier.height(7.dp))
                    Box(
                        modifier = Modifier
                            .fillMaxWidth(0.4f)
                            .height(10.dp)
                            .clip(RoundedCornerShape(4.dp))
                            .background(ink.copy(alpha = 0.06f)),
                    )
                }
            }
        }
    }
}

@Composable
private fun SkeletonGrid() {
    val ink = Color(LocalCatClawPalette.current.textPrimary)
    Column(modifier = Modifier.fillMaxSize().padding(top = 8.dp)) {
        repeat(2) { row ->
            Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                repeat(2) {
                    Column(modifier = Modifier.weight(1f)) {
                        Box(
                            modifier = Modifier
                                .fillMaxWidth()
                                .aspectRatio(1f)
                                .clip(RoundedCornerShape(18.dp))
                                .background(ink.copy(alpha = 0.07f)),
                        )
                        Spacer(Modifier.height(6.dp))
                        Box(
                            modifier = Modifier
                                .fillMaxWidth(0.8f)
                                .height(11.dp)
                                .clip(RoundedCornerShape(4.dp))
                                .background(ink.copy(alpha = 0.08f)),
                        )
                    }
                }
            }
            Spacer(Modifier.height(16.dp))
        }
    }
}
