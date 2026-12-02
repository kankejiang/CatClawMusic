package com.catclaw.music.kt.ui.netease

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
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
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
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
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.catclaw.music.kt.R
import com.catclaw.music.kt.data.netease.NeteaseAlbum
import com.catclaw.music.kt.data.netease.NeteaseArtist
import com.catclaw.music.kt.data.netease.OnlineSong
import com.catclaw.music.kt.ui.player.CoverTile
import com.catclaw.music.kt.ui.theme.EmptyState
import com.catclaw.music.kt.ui.theme.GlassChip
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.glassCard
import com.catclaw.music.kt.ui.theme.highlightOnGlassCard

/**
 * 网易云「歌手详情」页（对照官方歌手页）：大图头部 + 数据 + 音乐/专辑 tab + 更多艺人。
 *
 * 数据全部来自 [NeteaseMusicViewModel.ArtistDetailState]（artistTopSongs / artistAlbums / topArtists），
 * 不写死任何艺人信息；官方页里的「关注 / 支持 / 活动 / 乐迷 / 周边 / MV」依赖的接口客户端还没有，
 * 这一版先不做，避免出现能点但没内容的按钮。
 */
@Composable
internal fun ArtistDetailPage(
    state: NeteaseMusicViewModel.ArtistDetailState,
    onBack: () -> Unit,
    onSelectTab: (Int) -> Unit,
    onPlayTop: (Int) -> Unit,
    onPlayAll: (Boolean) -> Unit,
    onOpenAlbum: (NeteaseAlbum) -> Unit,
    onOpenArtist: (NeteaseArtist) -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val accent = Color(highlightOnGlassCard(palette))
    val artist = state.artist
    var bioExpanded by remember { mutableStateOf(false) }
    var showAllSongs by remember { mutableStateOf(false) }
    val visibleSongs = if (showAllSongs) state.songs else state.songs.take(10)

    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(bottom = 28.dp),
    ) {
        item {
            Box(modifier = Modifier.fillMaxWidth().height(360.dp)) {
                CoverTile(
                    coverArtPath = artist?.picUrl,
                    audioPath = null,
                    maxPx = 768,
                    modifier = Modifier.fillMaxSize(),
                ) {
                    Box(
                        modifier = Modifier
                            .fillMaxSize()
                            .background(Brush.linearGradient(listOf(Color(0xFF3A2C6E), Color(0xFF7B4BFF)))),
                    )
                }
                Box(
                    modifier = Modifier
                        .fillMaxSize()
                        .background(
                            Brush.verticalGradient(
                                0f to Color.Black.copy(alpha = 0.62f),
                                0.2f to Color.Black.copy(alpha = 0.18f),
                                0.5f to Color.Transparent,
                                0.8f to Color(0xFF0B0C12).copy(alpha = 0.6f),
                                1f to Color(0xFF0B0C12),
                            ),
                        ),
                )
                Box(
                    modifier = Modifier
                        .padding(16.dp)
                        .size(38.dp)
                        .clip(RoundedCornerShape(999.dp))
                        .background(Color.Black.copy(alpha = 0.38f))
                        .border(1.dp, Color.White.copy(alpha = 0.28f), RoundedCornerShape(999.dp))
                        .clickable(onClick = onBack),
                    contentAlignment = Alignment.Center,
                ) {
                    Text("‹", fontSize = 22.sp, color = Color.White)
                }
                Column(
                    modifier = Modifier.align(Alignment.BottomStart).fillMaxWidth().padding(horizontal = 20.dp, vertical = 18.dp),
                ) {
                    Text(
                        text = artist?.name.orEmpty(),
                        fontSize = 30.sp,
                        fontWeight = FontWeight.Bold,
                        color = Color.White,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                    Text(
                        text = buildString {
                            append(stringResource(R.string.netease_artist_sub, state.songs.size, state.albums.size))
                            if (state.fansCount > 0) {
                                append(" · ")
                                append(stringResource(R.string.netease_artist_fans, formatFans(state.fansCount)))
                            }
                        },
                        fontSize = 12.sp,
                        color = Color.White.copy(alpha = 0.72f),
                        modifier = Modifier.padding(top = 6.dp),
                    )
                }
            }
        }
        item {
            Row(
                modifier = Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 14.dp),
                horizontalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                GlassChip(
                    label = "▶  " + stringResource(R.string.netease_artist_play_hot),
                    selected = true,
                    onClick = { onPlayAll(false) },
                )
                GlassChip(
                    label = stringResource(R.string.netease_artist_shuffle),
                    selected = false,
                    onClick = { onPlayAll(true) },
                )
            }
        }
        item {
            ArtistTabs(selected = state.tab, onSelect = onSelectTab, primary = primary, secondary = secondary)
        }
        when (state.tab) {
            0 -> {
                if (state.songs.isEmpty()) {
                    item {
                        ArtistEmpty(
                            hint = stringResource(R.string.netease_artist_no_songs),
                            loading = state.loading,
                        )
                    }
                } else {
                    item {
                        Row(
                            modifier = Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 12.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Text("▶", fontSize = 14.sp, color = accent)
                            Spacer(Modifier.width(8.dp))
                            Column(modifier = Modifier.weight(1f)) {
                                Text(
                                    text = stringResource(R.string.netease_artist_hot_songs),
                                    fontSize = 17.sp,
                                    fontWeight = FontWeight.Bold,
                                    color = primary,
                                )
                                Text(
                                    text = stringResource(R.string.netease_artist_songs_count, state.songs.size),
                                    fontSize = 11.sp,
                                    color = secondary,
                                )
                            }
                        }
                    }
                    itemsIndexed(visibleSongs, key = { _, song -> "as-" + song.id }) { index, song ->
                        ArtistSongRow(index = index, song = song, onClick = { onPlayTop(index) })
                    }
                    if (!showAllSongs && state.songs.size > visibleSongs.size) {
                        item {
                            Box(
                                modifier = Modifier.fillMaxWidth().padding(vertical = 12.dp),
                                contentAlignment = Alignment.Center,
                            ) {
                                GlassChip(
                                    label = stringResource(R.string.netease_view_all_songs, state.songs.size),
                                    selected = false,
                                    onClick = { showAllSongs = true },
                                )
                            }
                        }
                    }
                }
            }
            else -> {
                if (state.albums.isEmpty()) {
                    item {
                        ArtistEmpty(
                            hint = stringResource(R.string.netease_artist_no_albums),
                            loading = state.loading,
                        )
                    }
                } else {
                    val rows = state.albums.chunked(2)
                    items(count = rows.size, key = { "albrow-" + it }) { rowIndex ->
                        Row(
                            modifier = Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 6.dp),
                            horizontalArrangement = Arrangement.spacedBy(12.dp),
                        ) {
                            rows[rowIndex].forEach { album ->
                                AlbumCard(album = album, modifier = Modifier.weight(1f)) { onOpenAlbum(album) }
                            }
                            if (rows[rowIndex].size == 1) Spacer(Modifier.weight(1f))
                        }
                    }
                }
            }
        }
        if (!state.bio.isNullOrBlank()) {
            item {
                Text(
                    text = stringResource(R.string.netease_artist_bio),
                    fontSize = 17.sp,
                    fontWeight = FontWeight.Bold,
                    color = primary,
                    modifier = Modifier.padding(start = 20.dp, top = 26.dp, bottom = 10.dp),
                )
            }
            item {
                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 20.dp)
                        .glassCard(palette = palette, corner = 16)
                        .padding(16.dp),
                ) {
                    Text(
                        text = state.bio.orEmpty(),
                        fontSize = 12.5.sp,
                        color = primary.copy(alpha = 0.86f),
                        lineHeight = 20.sp,
                        maxLines = if (bioExpanded) Int.MAX_VALUE else 4,
                        overflow = TextOverflow.Ellipsis,
                    )
                    Text(
                        text = stringResource(
                            if (bioExpanded) R.string.netease_artist_collapse else R.string.netease_artist_expand,
                        ),
                        fontSize = 11.5.sp,
                        color = accent,
                        modifier = Modifier
                            .padding(top = 10.dp)
                            .clip(RoundedCornerShape(999.dp))
                            .clickable { bioExpanded = !bioExpanded }
                            .padding(vertical = 3.dp, horizontal = 2.dp),
                    )
                }
            }
        }
        if (state.similar.isNotEmpty()) {
            item {
                Text(
                    text = stringResource(R.string.netease_artist_more),
                    fontSize = 17.sp,
                    fontWeight = FontWeight.Bold,
                    color = primary,
                    modifier = Modifier.padding(start = 20.dp, top = 26.dp, bottom = 12.dp),
                )
            }
            item {
                LazyRow(
                    contentPadding = PaddingValues(horizontal = 20.dp),
                    horizontalArrangement = Arrangement.spacedBy(14.dp),
                ) {
                    items(state.similar, key = { "similar-" + it.id }) { other ->
                        Column(
                            modifier = Modifier.width(74.dp).clickable { onOpenArtist(other) },
                            horizontalAlignment = Alignment.CenterHorizontally,
                        ) {
                            CoverTile(
                                coverArtPath = other.picUrl,
                                audioPath = null,
                                maxPx = 160,
                                modifier = Modifier
                                    .size(70.dp)
                                    .clip(CircleShape)
                                    .background(Color(palette.primary).copy(alpha = 0.12f)),
                            ) {
                                Text(
                                    other.name.take(1),
                                    fontSize = 22.sp,
                                    fontWeight = FontWeight.Bold,
                                    color = primary,
                                )
                            }
                            Text(
                                text = other.name,
                                fontSize = 11.5.sp,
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
    }
}

@Composable
private fun ArtistTabs(selected: Int, onSelect: (Int) -> Unit, primary: Color, secondary: Color) {
    val titles = listOf(R.string.netease_artist_tab_music, R.string.netease_artist_tab_albums)
    Row(
        modifier = Modifier.fillMaxWidth().padding(horizontal = 20.dp),
        horizontalArrangement = Arrangement.spacedBy(26.dp),
    ) {
        titles.forEachIndexed { index, res ->
            val active = index == selected
            Column(
                modifier = Modifier.clickable { onSelect(index) }.padding(vertical = 8.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                Text(
                    text = stringResource(res),
                    fontSize = 15.sp,
                    fontWeight = if (active) FontWeight.Bold else FontWeight.Medium,
                    color = if (active) primary else secondary,
                )
                Spacer(Modifier.height(6.dp))
                Box(
                    modifier = Modifier
                        .width(if (active) 20.dp else 0.dp)
                        .height(3.dp)
                        .clip(RoundedCornerShape(2.dp))
                        .background(primary),
                )
            }
        }
    }
}

@Composable
private fun ArtistSongRow(index: Int, song: OnlineSong, onClick: () -> Unit) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clickable(onClick = onClick)
            .padding(horizontal = 20.dp, vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            text = (index + 1).toString(),
            fontSize = 12.sp,
            color = secondary,
            modifier = Modifier.width(24.dp),
        )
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
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    text = song.title,
                    fontSize = 14.5.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = primary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f, fill = false),
                )
                if (song.vip) {
                    Spacer(Modifier.width(6.dp))
                    Text(
                        text = "VIP",
                        fontSize = 8.5.sp,
                        fontWeight = FontWeight.Bold,
                        color = Color(0xFFFFB27A),
                        modifier = Modifier
                            .clip(RoundedCornerShape(4.dp))
                            .background(Color(0xFFFFB27A).copy(alpha = 0.14f))
                            .padding(horizontal = 4.dp, vertical = 1.dp),
                    )
                }
            }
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

@Composable
private fun AlbumCard(album: NeteaseAlbum, modifier: Modifier = Modifier, onClick: () -> Unit) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    Column(modifier = modifier.clip(RoundedCornerShape(12.dp)).clickable(onClick = onClick)) {
        CoverTile(
            coverArtPath = album.picUrl,
            audioPath = null,
            maxPx = 256,
            modifier = Modifier
                .fillMaxWidth()
                .aspectRatio(1f)
                .clip(RoundedCornerShape(12.dp))
                .background(Color(palette.primary).copy(alpha = 0.12f)),
        ) {
            Text(album.name.take(1), fontSize = 24.sp, fontWeight = FontWeight.Bold, color = primary)
        }
        Text(
            text = album.name,
            fontSize = 12.5.sp,
            fontWeight = FontWeight.SemiBold,
            color = primary,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(top = 7.dp),
        )
        Text(
            text = listOfNotNull(album.publishYear, stringResource(R.string.netease_song_count, album.songCount))
                .joinToString(" · "),
            fontSize = 10.5.sp,
            color = secondary,
            maxLines = 1,
        )
    }
}

@Composable
private fun ArtistEmpty(hint: String, loading: Boolean) {
    val palette = LocalCatClawPalette.current
    Box(modifier = Modifier.fillMaxWidth().height(160.dp), contentAlignment = Alignment.Center) {
        Text(
            text = if (loading) stringResource(R.string.netease_loading) else hint,
            fontSize = 12.sp,
            color = Color(palette.textSecondary),
        )
    }
}

private fun formatFans(count: Long): String = when {
    count >= 100_000_000 -> String.format("%.1f亿", count / 100_000_000.0)
    count >= 10_000 -> String.format("%.1f万", count / 10_000.0)
    else -> count.toString()
}
