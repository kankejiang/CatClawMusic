package com.catclaw.music.kt.ui.netease

import androidx.compose.foundation.background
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
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.remember
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.catclaw.music.kt.R
import com.catclaw.music.kt.data.netease.NeteaseArtist
import com.catclaw.music.kt.data.netease.OnlinePlaylist
import com.catclaw.music.kt.data.netease.OnlineSong
import com.catclaw.music.kt.ui.components.RdArtistCard
import com.catclaw.music.kt.ui.components.RdPlaylistCard
import com.catclaw.music.kt.ui.components.RdRankCard
import com.catclaw.music.kt.ui.components.RdSectionHeader
import com.catclaw.music.kt.ui.components.RdSongRow
import com.catclaw.music.kt.ui.components.RdTabsBar
import com.catclaw.music.kt.ui.components.formatRdCount
import com.catclaw.music.kt.ui.player.CoverTile
import com.catclaw.music.kt.ui.theme.EmptyState
import com.catclaw.music.kt.ui.theme.GlassChip
import com.catclaw.music.kt.ui.theme.GlassSearchField
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.glassCard
import com.catclaw.music.kt.ui.theme.highlightOnGlassCard

/**
 * 网易云 Hub 新版页面组件（推荐 / 搜索 / 歌单 / 我的 四个顶部 tab 共用）。
 *
 * 设计对照：`.trae/specs/ui-redesign/demo.html` 的「网易云 · 推荐 / 搜索 / 我的」。
 * 数据全部来自 [NeteaseMusicViewModel]：本文件只负责排版，不自己发请求。
 * 约定：推荐歌手等列表一律由接口数据渲染，不允许在 UI 里写死艺人。
 */

// ───────────────────────── 顶部 tab ─────────────────────────

@Composable
internal fun HubTabsBar(selected: Int, onSelect: (Int) -> Unit) {
    RdTabsBar(
        titles = listOf(
            stringResource(R.string.netease_hub_recommend),
            stringResource(R.string.netease_tab_toplists),
            stringResource(R.string.netease_tab_artists),
            stringResource(R.string.netease_hub_search),
            stringResource(R.string.netease_hub_playlists),
            stringResource(R.string.netease_hub_mine),
        ),
        selected = selected,
        onSelect = onSelect,
    )
}


// ───────────────────────── 推荐 tab ─────────────────────────

@Composable
internal fun RecommendTab(
    home: NeteaseMusicViewModel.Home,
    daily: List<OnlineSong>,
    artists: List<NeteaseArtist>,
    loggedIn: Boolean,
    onOpenDaily: () -> Unit,
    onPrivateFm: () -> Unit,
    onOpenLiked: () -> Unit,
    onOpenSquare: () -> Unit,
    onOpenPlaylist: (OnlinePlaylist) -> Unit,
    onPlayDaily: (Int) -> Unit,
    onOpenArtist: (NeteaseArtist) -> Unit,
) {
    val palette = LocalCatClawPalette.current
    if (home.loading && home.recommend.isEmpty()) {
        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
            Text(stringResource(R.string.netease_loading), fontSize = 12.sp, color = Color(palette.textSecondary))
        }
        return
    }
    if (home.error && home.recommend.isEmpty() && home.toplists.isEmpty() && daily.isEmpty()) {
        Box(Modifier.fillMaxSize().padding(top = 24.dp), contentAlignment = Alignment.TopCenter) {
            EmptyState(
                hint = stringResource(R.string.netease_empty_recommend),
                iconRes = R.drawable.ic_nav_folder,
                palette = palette,
            )
        }
        return
    }
    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(bottom = 24.dp),
    ) {
        item { HeroRow(loggedIn, onOpenDaily, onPrivateFm, onOpenLiked, onOpenSquare) }
        if (daily.isNotEmpty()) {
            item { HubSectionHeader(stringResource(R.string.netease_section_for_you)) }
            item {
                Row(
                    modifier = Modifier
                        .horizontalScroll(rememberScrollState())
                        .padding(horizontal = 18.dp),
                    horizontalArrangement = Arrangement.spacedBy(18.dp),
                ) {
                    daily.chunked(3).take(2).forEach { chunk ->
                        Column(modifier = Modifier.width(340.dp)) {
                            chunk.forEach { song -> HubSongRow(song) { onPlayDaily(daily.indexOf(song)) } }
                        }
                    }
                }
            }
        }
        if (home.recommend.isNotEmpty()) {
            item {
                HubSectionHeader(
                    title = stringResource(R.string.netease_section_recommend_playlists),
                    action = stringResource(R.string.netease_more),
                    onAction = onOpenSquare,
                )
            }
            item {
                LazyRow(
                    modifier = Modifier.fillMaxWidth(),
                    contentPadding = PaddingValues(horizontal = 18.dp),
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    items(home.recommend, key = { "rec-" + it.id }) { playlist ->
                        HubPlaylistCard(playlist) { onOpenPlaylist(playlist) }
                    }
                }
            }
        }
        if (home.toplists.isNotEmpty()) {
            item { HubSectionHeader(stringResource(R.string.netease_section_toplists)) }
            item {
                LazyRow(
                    modifier = Modifier.fillMaxWidth(),
                    contentPadding = PaddingValues(horizontal = 18.dp),
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    items(home.toplists, key = { "top-" + it.id }) { playlist ->
                        HubToplistCard(playlist) { onOpenPlaylist(playlist) }
                    }
                }
            }
        }
        if (artists.isNotEmpty()) {
            item { HubSectionHeader(stringResource(R.string.netease_section_artists)) }
            item {
                LazyRow(
                    modifier = Modifier.fillMaxWidth(),
                    contentPadding = PaddingValues(horizontal = 18.dp),
                    horizontalArrangement = Arrangement.spacedBy(14.dp),
                ) {
                    items(artists.take(12), key = { "ar-" + it.id }) { artist ->
                        HubArtistCard(artist) { onOpenArtist(artist) }
                    }
                }
            }
        }
    }
}

@Composable
private fun HeroRow(
    loggedIn: Boolean,
    onOpenDaily: () -> Unit,
    onPrivateFm: () -> Unit,
    onOpenLiked: () -> Unit,
    onOpenSquare: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val accent = Color(highlightOnGlassCard(palette))
    val primary = Color(palette.primary)
    val cards = buildList {
        add(Triple(R.string.netease_hero_daily, R.string.netease_hero_daily_sub, listOf(primary, accent)) to onOpenDaily)
        add(Triple(R.string.netease_hero_fm, R.string.netease_hero_fm_sub, listOf(accent, Color(0xFF7BE3C4))) to onPrivateFm)
        if (loggedIn) {
            add(Triple(R.string.netease_hero_liked, R.string.netease_hero_liked_sub, listOf(Color(0xFF9B8CFF), accent)) to onOpenLiked)
        }
        add(Triple(R.string.netease_hero_square, R.string.netease_hero_square_sub, listOf(Color(0xFF2F6B5A), Color(0xFF6FD3FF))) to onOpenSquare)
    }
    LazyRow(
        modifier = Modifier.fillMaxWidth().padding(top = 14.dp),
        contentPadding = PaddingValues(horizontal = 18.dp),
        horizontalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        items(cards.size) { index ->
            val (meta, onClick) = cards[index]
            val title = stringResource(meta.first)
            Column(
                modifier = Modifier
                    .width(136.dp)
                    .clip(RoundedCornerShape(14.dp))
                    .clickable(onClick = onClick),
            ) {
                Box(
                    modifier = Modifier
                        .height(176.dp)
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(14.dp))
                        .background(Brush.linearGradient(meta.third)),
                ) {
                    Text(
                        text = title.take(2),
                        fontSize = 26.sp,
                        fontWeight = FontWeight.Bold,
                        color = Color.White.copy(alpha = 0.30f),
                        modifier = Modifier.padding(start = 10.dp, top = 10.dp),
                    )
                    Column(modifier = Modifier.align(Alignment.BottomStart).padding(start = 10.dp, bottom = 9.dp)) {
                        Text(title, fontSize = 15.sp, fontWeight = FontWeight.Bold, color = Color.White)
                        Text(
                            text = stringResource(meta.second),
                            fontSize = 10.sp,
                            color = Color.White.copy(alpha = 0.68f),
                            maxLines = 1,
                        )
                    }
                    Text(
                        text = "▶",
                        fontSize = 13.sp,
                        color = Color.White,
                        modifier = Modifier.align(Alignment.BottomEnd).padding(end = 10.dp, bottom = 9.dp),
                    )
                }
            }
        }
    }
}

@Composable
private fun HubSongRow(song: OnlineSong, onPlay: () -> Unit) {
    RdSongRow(
        title = song.title,
        subtitle = song.artist,
        coverUrl = song.coverUrl,
        badgeText = if (song.vip) "VIP" else null,
        onClick = onPlay,
    )
}


@Composable
private fun HubPlaylistCard(playlist: OnlinePlaylist, onClick: () -> Unit) {
    RdPlaylistCard(
        coverUrl = playlist.coverUrl,
        name = playlist.name,
        meta = stringResource(R.string.netease_song_count, playlist.songCount),
        cornerBadge = playlist.playCount?.let { formatRdCount(it) },
        onClick = onClick,
    )
}


@Composable
private fun HubToplistCard(playlist: OnlinePlaylist, onClick: () -> Unit) {
    RdRankCard(name = playlist.name, meta = playlist.name, onClick = onClick)
}


@Composable
private fun HubArtistCard(artist: NeteaseArtist, onClick: () -> Unit) {
    RdArtistCard(name = artist.name, picUrl = artist.picUrl, onClick = onClick)
}


@Composable
private fun ProfileStatCell(
    value: String,
    label: String,
    modifier: Modifier = Modifier,
    onClick: (() -> Unit)? = null,
) {
    val palette = LocalCatClawPalette.current
    Column(
        modifier = modifier
            .clip(RoundedCornerShape(16.dp))
            .glassCard(palette = palette, corner = 16)
            .then(if (onClick != null) Modifier.clickable(onClick = onClick) else Modifier)
            .padding(horizontal = 14.dp, vertical = 12.dp),
    ) {
        Text(
            text = value,
            fontSize = 21.sp,
            fontWeight = FontWeight.Bold,
            color = Color(palette.textPrimary),
        )
        Text(
            text = label,
            fontSize = 11.sp,
            color = Color(palette.textSecondary),
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(top = 3.dp),
        )
    }
}

// ───────────────────────── 搜索 tab 空态 ─────────────────────────

@Composable
internal fun HubSearchTab(
    query: String,
    onQueryChange: (String) -> Unit,
    hotWords: List<String>,
    onSearchWord: (String) -> Unit,
    onOpenArtists: () -> Unit,
    onOpenSquare: () -> Unit,
    results: @Composable () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    Column(modifier = Modifier.fillMaxSize()) {
        GlassSearchField(
            query = query,
            onChange = onQueryChange,
            placeholder = stringResource(R.string.netease_search_hint),
            modifier = Modifier.fillMaxWidth().padding(horizontal = 18.dp, vertical = 10.dp),
            compact = true,
        )
        if (query.isBlank()) {
            HubSearchLanding(
                hotWords = hotWords,
                onSearch = onSearchWord,
                onOpenArtists = onOpenArtists,
                onOpenSquare = onOpenSquare,
            )
        } else {
            results()
        }
    }
}

@Composable
internal fun HubSearchLanding(
    hotWords: List<String>,
    onSearch: (String) -> Unit,
    onOpenArtists: () -> Unit,
    onOpenSquare: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    LazyColumn(modifier = Modifier.fillMaxSize(), contentPadding = PaddingValues(horizontal = 18.dp, vertical = 8.dp)) {
        item {
            Row(
                modifier = Modifier.fillMaxWidth().padding(top = 8.dp),
                horizontalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                SearchQuickTile(
                    icon = "♪",
                    label = stringResource(R.string.netease_search_quick_artists),
                    modifier = Modifier.weight(1f),
                    onClick = onOpenArtists,
                )
                SearchQuickTile(
                    icon = "≡",
                    label = stringResource(R.string.netease_search_quick_genre),
                    modifier = Modifier.weight(1f),
                    onClick = onOpenSquare,
                )
            }
        }
        item {
            Text(
                text = stringResource(R.string.netease_section_hot_search),
                fontSize = 17.sp,
                fontWeight = FontWeight.Bold,
                color = Color(palette.textPrimary),
                modifier = Modifier.padding(top = 20.dp, bottom = 10.dp),
            )
        }
        item {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                hotWords.chunked(2).forEach { pair ->
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        pair.forEach { word ->
                            GlassChip(label = word, selected = false, onClick = { onSearch(word) })
                        }
                    }
                }
                if (hotWords.isEmpty()) {
                    Text(
                        text = stringResource(R.string.netease_hot_search_hint),
                        fontSize = 12.sp,
                        color = Color(palette.textSecondary),
                    )
                }
            }
        }
    }
}

@Composable
private fun SearchQuickTile(icon: String, label: String, modifier: Modifier = Modifier, onClick: () -> Unit) {
    val palette = LocalCatClawPalette.current
    Row(
        modifier = modifier
            .clip(RoundedCornerShape(14.dp))
            .glassCard(palette = palette, corner = 14)
            .clickable(onClick = onClick)
            .padding(horizontal = 14.dp, vertical = 12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(icon, fontSize = 16.sp, color = Color(highlightOnGlassCard(palette)))
        Spacer(Modifier.width(10.dp))
        Text(
            text = label,
            fontSize = 13.5.sp,
            fontWeight = FontWeight.SemiBold,
            color = Color(palette.textPrimary),
        )
    }
}

// ───────────────────────── 搜索结果（歌曲 / 歌手 / 歌单） ─────────────────────────

@Composable
internal fun HubSearchResults(
    search: NeteaseMusicViewModel.Search,
    likedIds: Set<String>,
    onPlay: (Int) -> Unit,
    onOpenPlaylist: (OnlinePlaylist) -> Unit,
    onOpenArtist: (NeteaseArtist) -> Unit,
    onLoadMore: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    var showAllSongs by remember { mutableStateOf(false) }
    val visibleSongs = if (showAllSongs) search.songs else search.songs.take(5)
    if (search.loading) {
        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
            Text(stringResource(R.string.netease_loading), fontSize = 12.sp, color = secondary)
        }
        return
    }
    if (search.songs.isEmpty() && search.playlists.isEmpty() && search.artists.isEmpty()) {
        Box(
            modifier = Modifier.fillMaxSize().padding(horizontal = 18.dp, vertical = 24.dp),
            contentAlignment = Alignment.TopCenter,
        ) {
            EmptyState(
                hint = stringResource(R.string.netease_search_empty),
                iconRes = R.drawable.ic_search,
                palette = palette,
            )
        }
        return
    }
    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(bottom = 24.dp),
    ) {
        if (search.songs.isNotEmpty()) {
            item { SearchGroupHeader(stringResource(R.string.netease_search_group_songs), search.songs.size) }
            itemsIndexed(visibleSongs, key = { _, song -> "ss-" + song.id }) { index, song ->
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clickable { onPlay(index) }
                        .padding(horizontal = 18.dp, vertical = 6.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    CoverTile(
                        coverArtPath = song.coverUrl,
                        audioPath = null,
                        maxPx = 96,
                        modifier = Modifier
                            .size(46.dp)
                            .clip(RoundedCornerShape(8.dp))
                            .background(Color(palette.primary).copy(alpha = 0.12f)),
                    ) {
                        Text(song.title.take(1), fontSize = 16.sp, fontWeight = FontWeight.Bold, color = primary)
                    }
                    Spacer(Modifier.width(12.dp))
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            text = song.title,
                            fontSize = 14.5.sp,
                            fontWeight = FontWeight.SemiBold,
                            color = primary,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                        Text(
                            text = song.artist,
                            fontSize = 11.sp,
                            color = secondary,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                    }
                    Text("▶", fontSize = 11.sp, color = secondary.copy(alpha = 0.65f))
                }
            }
            if (!showAllSongs && search.songs.size > visibleSongs.size) {
                item {
                    Box(
                        modifier = Modifier.fillMaxWidth().padding(vertical = 8.dp),
                        contentAlignment = Alignment.Center,
                    ) {
                        GlassChip(
                            label = stringResource(R.string.netease_view_all_songs, search.songs.size),
                            selected = false,
                            onClick = { showAllSongs = true },
                        )
                    }
                }
            }
        }
        if (search.artists.isNotEmpty()) {
            item { SearchGroupHeader(stringResource(R.string.netease_search_group_artists), search.artists.size) }
            item {
                LazyRow(
                    contentPadding = PaddingValues(horizontal = 18.dp),
                    horizontalArrangement = Arrangement.spacedBy(14.dp),
                ) {
                    items(search.artists.size) { index ->
                        val artist = search.artists[index]
                        Column(
                            modifier = Modifier.width(72.dp).clickable { onOpenArtist(artist) },
                            horizontalAlignment = Alignment.CenterHorizontally,
                        ) {
                            CoverTile(
                                coverArtPath = artist.picUrl,
                                audioPath = null,
                                maxPx = 160,
                                modifier = Modifier
                                    .size(66.dp)
                                    .clip(CircleShape)
                                    .background(Color(palette.primary).copy(alpha = 0.12f)),
                            ) {
                                Text(artist.name.take(1), fontSize = 20.sp, fontWeight = FontWeight.Bold, color = primary)
                            }
                            Text(
                                text = artist.name,
                                fontSize = 11.sp,
                                color = primary,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                                modifier = Modifier.padding(top = 6.dp),
                            )
                        }
                    }
                }
            }
        }
        if (search.playlists.isNotEmpty()) {
            item { SearchGroupHeader(stringResource(R.string.netease_search_group_playlists), search.playlists.size) }
            val rows = search.playlists.chunked(2)
            items(count = rows.size, key = { "sp-row-" + it }) { rowIndex ->
                Row(
                    modifier = Modifier.fillMaxWidth().padding(horizontal = 18.dp, vertical = 6.dp),
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    rows[rowIndex].forEach { playlist ->
                        Column(
                            modifier = Modifier
                                .weight(1f)
                                .clip(RoundedCornerShape(12.dp))
                                .clickable { onOpenPlaylist(playlist) },
                        ) {
                            CoverTile(
                                coverArtPath = playlist.coverUrl,
                                audioPath = null,
                                maxPx = 256,
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .aspectRatio(1f)
                                    .clip(RoundedCornerShape(10.dp))
                                    .background(Color(palette.primary).copy(alpha = 0.12f)),
                            ) {
                                Text(playlist.name.take(1), fontSize = 22.sp, fontWeight = FontWeight.Bold, color = primary)
                            }
                            Text(
                                text = playlist.name,
                                fontSize = 12.sp,
                                fontWeight = FontWeight.SemiBold,
                                color = primary,
                                maxLines = 2,
                                overflow = TextOverflow.Ellipsis,
                                modifier = Modifier.padding(top = 6.dp),
                            )
                            Text(
                                text = stringResource(R.string.netease_song_count, playlist.songCount),
                                fontSize = 10.sp,
                                color = secondary,
                            )
                        }
                    }
                    if (rows[rowIndex].size == 1) Spacer(Modifier.weight(1f))
                }
            }
        }
        if (search.hasMore) {
            item {
                Box(
                    modifier = Modifier.fillMaxWidth().padding(vertical = 14.dp),
                    contentAlignment = Alignment.Center,
                ) {
                    if (search.loadingMore) {
                        Text(stringResource(R.string.netease_loading), fontSize = 12.sp, color = secondary)
                    } else {
                        GlassChip(
                            label = stringResource(R.string.netease_more),
                            selected = false,
                            onClick = onLoadMore,
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun SearchGroupHeader(title: String, count: Int) {
    val palette = LocalCatClawPalette.current
    Row(
        modifier = Modifier.fillMaxWidth().padding(start = 18.dp, end = 18.dp, top = 18.dp, bottom = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            text = title,
            fontSize = 16.sp,
            fontWeight = FontWeight.Bold,
            color = Color(palette.textPrimary),
            modifier = Modifier.weight(1f),
        )
        Text(
            text = stringResource(R.string.netease_song_count, count),
            fontSize = 10.5.sp,
            color = Color(palette.textSecondary),
        )
    }
}

// ───────────────────────── 我的 tab ─────────────────────────

/** UI 层的账号模型：只含展示字段，避免 UI 直接依赖 NeteaseApiClient（ArchitectureGates 会卡）。 */
internal data class HubAccount(val nickname: String, val avatarUrl: String?)

@Composable
internal fun HubProfileTab(
    account: HubAccount?,
    profile: NeteaseMusicViewModel.ProfileInfo?,
    myPlaylists: List<OnlinePlaylist>,
    likedSongs: List<OnlineSong>,
    weeklySongs: List<OnlineSong>,
    weeklyPlayTotal: Int,
    onLogin: () -> Unit,
    onLogout: () -> Unit,
    onOpenLiked: () -> Unit,
    onOpenPlaylist: (OnlinePlaylist) -> Unit,
    onOpenWeeklyRank: () -> Unit,
    onCreatePlaylist: () -> Unit,
    onImportPlaylist: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val accent = Color(highlightOnGlassCard(palette))

    if (account == null) {
        LazyColumn(modifier = Modifier.fillMaxSize(), contentPadding = PaddingValues(horizontal = 18.dp, vertical = 10.dp)) {
            item {
                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .glassCard(palette = palette, corner = 20)
                        .padding(20.dp),
                    horizontalAlignment = Alignment.CenterHorizontally,
                ) {
                    Box(
                        modifier = Modifier
                            .size(72.dp)
                            .clip(CircleShape)
                            .background(Color(palette.primary).copy(alpha = 0.16f)),
                        contentAlignment = Alignment.Center,
                    ) {
                        Text("♪", fontSize = 30.sp, color = primary)
                    }
                    Text(
                        text = stringResource(R.string.netease_profile_guest_hint),
                        fontSize = 12.sp,
                        color = secondary,
                        modifier = Modifier.padding(top = 14.dp),
                    )
                    GlassChip(
                        label = stringResource(R.string.netease_login_now),
                        selected = true,
                        onClick = onLogin,
                        modifier = Modifier.padding(top = 16.dp),
                    )
                }
            }
        }
        return
    }

    val created = myPlaylists.filter { it.description != "收藏的歌单" }
    val collected = myPlaylists.filter { it.description == "收藏的歌单" }
    var filter by remember { mutableStateOf(0) }
    val visible = when (filter) {
        1 -> created
        2 -> collected
        else -> myPlaylists
    }
    val collectedCover = collected.firstOrNull()
    val latestLikedCover = likedSongs.firstOrNull()

    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(bottom = 28.dp),
    ) {
        // 官方个人主页式头部：背景图 + 头像 + 昵称/VIP + 关注/粉丝/Lv/累计听歌
        item {
            Box(modifier = Modifier.fillMaxWidth()) {
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(250.dp)
                        .background(
                            Brush.verticalGradient(listOf(Color(0xFF2C3350), Color(0xFF151824), Color(0xFF0B0C12))),
                        ),
                )
                if (profile?.backgroundUrl != null) {
                    CoverTile(
                        coverArtPath = profile.backgroundUrl,
                        audioPath = null,
                        maxPx = 1080,
                        modifier = Modifier.fillMaxWidth().height(250.dp),
                    ) {
                        Box(Modifier.fillMaxSize())
                    }
                    Box(
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(250.dp)
                            .background(
                                Brush.verticalGradient(
                                    0f to Color.Black.copy(alpha = 0.45f),
                                    0.55f to Color(0xFF0B0C12).copy(alpha = 0.35f),
                                    1f to Color(0xFF0B0C12),
                                ),
                            ),
                    )
                }
                Column(
                    modifier = Modifier.fillMaxWidth().padding(top = 18.dp, bottom = 14.dp),
                    horizontalAlignment = Alignment.CenterHorizontally,
                ) {
                    CoverTile(
                        coverArtPath = profile?.avatarUrl ?: account.avatarUrl,
                        audioPath = null,
                        maxPx = 320,
                        modifier = Modifier
                            .size(92.dp)
                            .clip(CircleShape)
                            .background(Color(palette.primary).copy(alpha = 0.16f)),
                    ) {
                        Text(account.nickname.take(1), fontSize = 32.sp, fontWeight = FontWeight.Bold, color = primary)
                    }
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        modifier = Modifier.padding(top = 12.dp),
                    ) {
                        Text(
                            text = profile?.nickname ?: account.nickname,
                            fontSize = 22.sp,
                            fontWeight = FontWeight.Bold,
                            color = Color.White,
                        )
                        if ((profile?.vipType ?: 0) > 0) {
                            Spacer(Modifier.width(6.dp))
                            Text(
                                text = stringResource(R.string.netease_profile_vip),
                                fontSize = 9.sp,
                                fontWeight = FontWeight.Bold,
                                color = Color(0xFF1B1B1B),
                                modifier = Modifier
                                    .clip(RoundedCornerShape(999.dp))
                                    .background(accent)
                                    .padding(horizontal = 6.dp, vertical = 2.dp),
                            )
                        }
                    }
                    if (!profile?.signature.isNullOrBlank()) {
                        Text(
                            text = profile.signature.orEmpty(),
                            fontSize = 11.sp,
                            color = Color.White.copy(alpha = 0.72f),
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.padding(top = 6.dp, start = 28.dp, end = 28.dp),
                        )
                    }
                    Row(
                        modifier = Modifier.fillMaxWidth().padding(horizontal = 18.dp, vertical = 12.dp),
                        horizontalArrangement = Arrangement.SpaceEvenly,
                    ) {
                        ProfileStatText(stringResource(R.string.netease_profile_follow), profile?.follows ?: 0)
                        ProfileStatText(stringResource(R.string.netease_profile_fans), profile?.followeds ?: 0)
                        ProfileStatText(
                            stringResource(R.string.netease_profile_lv, profile?.level ?: 0),
                            null,
                        )
                        ProfileStatText(
                            stringResource(R.string.netease_profile_listen_total, profile?.listenSongs ?: 0),
                            null,
                        )
                    }
                }
            }
        }
        // 官方那排横向卡片：听歌排行 / 最新红心 / 最新收藏 / 本周收听
        item {
            LazyRow(
                contentPadding = PaddingValues(horizontal = 18.dp),
                horizontalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                item {
                    ProfileActionCard(
                        coverUrl = weeklySongs.firstOrNull()?.coverUrl,
                        badge = stringResource(R.string.netease_profile_rank_weekly),
                        onClick = onOpenWeeklyRank,
                    )
                }
                item {
                    ProfileActionCard(
                        coverUrl = latestLikedCover?.coverUrl,
                        badge = stringResource(R.string.netease_profile_newest_liked),
                        onClick = onOpenLiked,
                    )
                }
                item {
                    ProfileActionCard(
                        coverUrl = collectedCover?.coverUrl,
                        badge = stringResource(R.string.netease_profile_newest_collected),
                        onClick = { collectedCover?.let(onOpenPlaylist) },
                    )
                }
                item {
                    ProfileListenCard(total = weeklyPlayTotal)
                }
            }
        }
        // 音乐 tab（官方还有播客/笔记，本 app 按需求不做）
        item {
            Row(
                modifier = Modifier.fillMaxWidth().padding(start = 18.dp, end = 18.dp, top = 20.dp, bottom = 4.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    text = stringResource(R.string.netease_artist_tab_music),
                    fontSize = 17.sp,
                    fontWeight = FontWeight.Bold,
                    color = primary,
                    modifier = Modifier.weight(1f),
                )
                GlassChip(
                    label = stringResource(R.string.netease_profile_logout),
                    selected = false,
                    onClick = onLogout,
                )
            }
        }
        item {
            Row(
                modifier = Modifier.fillMaxWidth().padding(horizontal = 18.dp, vertical = 8.dp),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                GlassChip(
                    label = stringResource(R.string.netease_profile_filter_all),
                    selected = filter == 0,
                    onClick = { filter = 0 },
                )
                GlassChip(
                    label = stringResource(R.string.netease_profile_filter_created) + created.size,
                    selected = filter == 1,
                    onClick = { filter = 1 },
                )
                GlassChip(
                    label = stringResource(R.string.netease_profile_filter_collected) + collected.size,
                    selected = filter == 2,
                    onClick = { filter = 2 },
                )
            }
        }
        item {
            Column(modifier = Modifier.fillMaxWidth().padding(horizontal = 18.dp, vertical = 6.dp)) {
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(14.dp))
                        .clickable(onClick = onCreatePlaylist)
                        .padding(horizontal = 12.dp, vertical = 12.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text("＋", fontSize = 18.sp, color = Color(highlightOnGlassCard(palette)))
                    Spacer(Modifier.width(12.dp))
                    Text(
                        text = stringResource(R.string.netease_profile_new_playlist),
                        fontSize = 14.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = primary,
                        modifier = Modifier.weight(1f),
                    )
                    Text("›", fontSize = 18.sp, color = secondary)
                }
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(14.dp))
                        .clickable(onClick = onImportPlaylist)
                        .padding(horizontal = 12.dp, vertical = 12.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text("⇩", fontSize = 18.sp, color = Color(highlightOnGlassCard(palette)))
                    Spacer(Modifier.width(12.dp))
                    Text(
                        text = stringResource(R.string.netease_profile_import),
                        fontSize = 14.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = primary,
                        modifier = Modifier.weight(1f),
                    )
                    Text("›", fontSize = 18.sp, color = secondary)
                }
            }
        }
        items(visible, key = { "mine-" + it.id }) { playlist ->
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(14.dp))
                    .clickable { onOpenPlaylist(playlist) }
                    .padding(horizontal = 18.dp, vertical = 7.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                CoverTile(
                    coverArtPath = playlist.coverUrl,
                    audioPath = null,
                    maxPx = 128,
                    modifier = Modifier
                        .size(54.dp)
                        .clip(RoundedCornerShape(10.dp))
                        .background(Color(palette.primary).copy(alpha = 0.12f)),
                ) {
                    Text(playlist.name.take(1), fontSize = 18.sp, fontWeight = FontWeight.Bold, color = primary)
                }
                Spacer(Modifier.width(12.dp))
                Column(modifier = Modifier.weight(1f)) {
                    Text(
                        text = playlist.name,
                        fontSize = 14.5.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = primary,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                    val songCountText = stringResource(R.string.netease_song_count, playlist.songCount)
                    val playText = playlist.playCount?.let { " · " + formatPlayCount(it) + " 次播放" }.orEmpty()
                    val descText = playlist.description?.let { " · " + it }.orEmpty()
                    Text(
                        text = songCountText + playText + descText,
                        fontSize = 11.sp,
                        color = secondary,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
                Text("›", fontSize = 18.sp, color = secondary)
            }
        }
    }
}

@Composable
private fun ProfileStatText(value: String, count: Int?) {
    Column(horizontalAlignment = Alignment.CenterHorizontally) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            if (count != null) {
                Text(
                    text = count.toString(),
                    fontSize = 15.sp,
                    fontWeight = FontWeight.Bold,
                    color = Color.White,
                )
                Spacer(Modifier.width(4.dp))
            }
            Text(text = value, fontSize = 11.sp, color = Color.White.copy(alpha = 0.66f))
        }
    }
}

@Composable
private fun ProfileActionCard(coverUrl: String?, badge: String, onClick: () -> Unit) {
    val palette = LocalCatClawPalette.current
    Box(
        modifier = Modifier
            .width(118.dp)
            .height(118.dp)
            .clip(RoundedCornerShape(14.dp))
            .clickable(onClick = onClick),
    ) {
        CoverTile(
            coverArtPath = coverUrl,
            audioPath = null,
            maxPx = 256,
            modifier = Modifier.fillMaxSize(),
        ) {
            Box(
                Modifier
                    .fillMaxSize()
                    .background(
                        Brush.linearGradient(listOf(Color(0xFF3A2C6E), Color(0xFF7B4BFF))),
                    ),
            )
        }
        Box(
            modifier = Modifier
                .align(Alignment.BottomStart)
                .fillMaxWidth()
                .background(
                    Brush.verticalGradient(
                        listOf(Color.Transparent, Color.Black.copy(alpha = 0.72f)),
                    ),
                )
                .padding(horizontal = 9.dp, vertical = 8.dp),
        ) {
            Text(
                text = badge,
                fontSize = 11.sp,
                fontWeight = FontWeight.SemiBold,
                color = Color.White,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
    }
}

@Composable
private fun ProfileListenCard(total: Int) {
    val palette = LocalCatClawPalette.current
    Column(
        modifier = Modifier
            .width(118.dp)
            .height(118.dp)
            .clip(RoundedCornerShape(14.dp))
            .background(Color(palette.primary).copy(alpha = 0.10f))
            .padding(12.dp),
        verticalArrangement = Arrangement.Center,
    ) {
        Text(
            text = stringResource(R.string.netease_profile_rank_weekly),
            fontSize = 11.sp,
            color = Color(palette.textSecondary),
        )
        Text(
            text = total.toString(),
            fontSize = 26.sp,
            fontWeight = FontWeight.Bold,
            color = Color(palette.textPrimary),
            modifier = Modifier.padding(top = 4.dp),
        )
        Text(
            text = stringResource(R.string.netease_profile_listen_week, total),
            fontSize = 9.5.sp,
            color = Color(palette.textSecondary),
        )
    }
}

// ───────────────────────── 小工具 ─────────────────────────

@Composable
private fun HubSectionHeader(title: String, action: String? = null, onAction: (() -> Unit)? = null) {
    RdSectionHeader(title = title, action = action, onAction = onAction)
}


private fun formatPlayCount(count: Long): String = when {
    count >= 100_000_000 -> String.format("%.1f亿", count / 100_000_000.0)
    count >= 10_000 -> String.format("%.0f万", count / 10_000.0)
    else -> count.toString()
}
