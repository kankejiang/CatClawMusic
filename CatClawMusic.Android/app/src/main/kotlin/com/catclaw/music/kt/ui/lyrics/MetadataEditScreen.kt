package com.catclaw.music.kt.ui.lyrics

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.music.kt.R
import com.catclaw.music.kt.lyrico.ui.LyricsMatchTarget
import com.catclaw.music.kt.lyrico.ui.MetadataEditViewModel
import com.catclaw.music.kt.lyrico.write.StagedMetadata
import com.catclaw.music.kt.ui.theme.BackTile
import com.catclaw.music.kt.ui.theme.GlassSearchField
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.PillLabel
import com.catclaw.music.kt.ui.theme.glassCard
import com.catclaw.music.kt.ui.theme.highlightOnGlassCard

/**
 * 元数据编辑页：编辑字段并交回详情页暂存；点详情页右上角「保存」后才写源文件。
 *
 * 入口在歌曲详情页。远程曲目/只读文件会明确提示不可写，而不是让用户点了没反应。
 */
@Composable
fun MetadataEditScreen(
    target: LyricsMatchTarget,
    onBack: () -> Unit,
    /** 应用编辑后的字段差值：只暂存到详情页，保存时才落盘/上传 */
    onApply: (StagedMetadata) -> Unit,
    // 详情页已有的库内属性：同步时用来保留未编辑字段
    currentGenre: String? = null,
    currentYear: Int = 0,
    currentTrack: Int = 0,
    viewModel: MetadataEditViewModel = hiltViewModel(),
) {
    val palette = LocalCatClawPalette.current
    val state by viewModel.state.collectAsStateWithLifecycle()
    val ink = Color(palette.textPrimary)
    val dim = Color(palette.textSecondary)
    val accent = Color(highlightOnGlassCard(palette))

    LaunchedEffect(target.songId) {
        viewModel.prepare(target)
        viewModel.updateCurrentAttributes(currentGenre, currentYear, currentTrack)
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .statusBarsPadding()
            // 覆盖层底部压着「迷你播放栏 + 底部导航」，不预留会被挡住
            // （真机验收时点内容实际点到了播放栏上）
            // 底栏在这层之上是隐藏的（外壳按整页覆盖收起），只需避让系统导航条
            .navigationBarsPadding()
            .padding(bottom = 8.dp)

            .padding(horizontal = 16.dp),
    ) {
        Spacer(Modifier.height(12.dp))
        Row(verticalAlignment = Alignment.CenterVertically) {
            BackTile(onBack = onBack, description = stringResource(R.string.GoBack))
            Spacer(Modifier.width(12.dp))
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = stringResource(R.string.tag_edit_title),
                    fontSize = 20.sp,
                    fontWeight = FontWeight.Bold,
                    color = ink,
                )
                Text(text = target.title, fontSize = 12.sp, color = dim, maxLines = 1)
            }
            if (state.dirty) {
                PillLabel(
                    text = stringResource(R.string.tag_edit_apply),
                    onClick = {
                        state.original?.let { original ->
                            onApply(StagedMetadata(original = original, edited = state.edited))
                            onBack()
                        }
                    },
                    filled = true,
                    enabled = !state.saving && state.supported,
                )
            }
        }

        Spacer(Modifier.height(10.dp))
        Row(
            horizontalArrangement = Arrangement.spacedBy(10.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            PillLabel(
                text = stringResource(R.string.tag_edit_action_search),
                onClick = viewModel::openSearch,
                filled = false,
                enabled = !state.saving,
            )
        }

        state.message?.let { msg ->
            Spacer(Modifier.height(8.dp))
            Text(
                text = msg,
                fontSize = 12.sp,
                color = accent,
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(12.dp))
                    .background(ink.copy(alpha = 0.08f))
                    .padding(horizontal = 12.dp, vertical = 8.dp),
            )
            LaunchedEffect(msg) {
                kotlinx.coroutines.delay(2600)
                viewModel.consumeMessage()
            }
        }

        Spacer(Modifier.height(10.dp))
        if (!state.supported) {
            Text(
                text = stringResource(R.string.tag_edit_unsupported),
                fontSize = 13.sp,
                color = dim,
                modifier = Modifier.fillMaxWidth().padding(vertical = 24.dp),
            )
            return@Column
        }
        if (state.loading) {
            Text(text = stringResource(R.string.tag_edit_loading), fontSize = 13.sp, color = dim)
            return@Column
        }

        val edited = state.edited
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .weight(1f)
                .verticalScroll(rememberScrollState()),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            EditField(
                label = stringResource(R.string.tag_edit_field_title),
                value = edited.title,
                onChange = { v -> viewModel.update { it.copy(title = v) } },
            )
            EditField(
                label = stringResource(R.string.tag_edit_field_artist),
                value = edited.artist,
                onChange = { v -> viewModel.update { it.copy(artist = v) } },
            )
            EditField(
                label = stringResource(R.string.tag_edit_field_album),
                value = edited.album,
                onChange = { v -> viewModel.update { it.copy(album = v) } },
            )
            EditField(
                label = stringResource(R.string.tag_edit_field_album_artist),
                value = edited.albumArtist,
                onChange = { v -> viewModel.update { it.copy(albumArtist = v) } },
            )
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                Box3({ Modifier.weight(1f) }) {
                    EditField(
                        label = stringResource(R.string.tag_edit_field_track),
                        value = edited.trackNumber,
                        onChange = { v -> viewModel.update { it.copy(trackNumber = v) } },
                    )
                }
                Box3({ Modifier.weight(1f) }) {
                    EditField(
                        label = stringResource(R.string.tag_edit_field_disc),
                        value = edited.discNumber,
                        onChange = { v -> viewModel.update { it.copy(discNumber = v) } },
                    )
                }
            }
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                Box3({ Modifier.weight(1f) }) {
                    EditField(
                        label = stringResource(R.string.tag_edit_field_genre),
                        value = edited.genre,
                        onChange = { v -> viewModel.update { it.copy(genre = v) } },
                    )
                }
                Box3({ Modifier.weight(1f) }) {
                    EditField(
                        label = stringResource(R.string.tag_edit_field_date),
                        value = edited.date,
                        onChange = { v -> viewModel.update { it.copy(date = v) } },
                    )
                }
            }
            EditField(
                label = stringResource(R.string.tag_edit_field_composer),
                value = edited.composer,
                onChange = { v -> viewModel.update { it.copy(composer = v) } },
            )
            EditField(
                label = stringResource(R.string.tag_edit_field_lyricist),
                value = edited.lyricist,
                onChange = { v -> viewModel.update { it.copy(lyricist = v) } },
            )
            EditField(
                label = stringResource(R.string.tag_edit_field_comment),
                value = edited.comment,
                onChange = { v -> viewModel.update { it.copy(comment = v) } },
            )
            Text(
                text = stringResource(
                    if (state.remote) R.string.tag_edit_hint_remote else R.string.tag_edit_hint,
                ),
                fontSize = 11.sp,
                color = dim,
                modifier = Modifier.padding(top = 4.dp, bottom = 12.dp),
            )
        }

        if (state.searchOpen) {
            OnlineSearchDialog(
                query = state.searchQuery,
                searching = state.searching,
                searched = state.searchAttempted,
                results = state.searchResults,
                onQuery = viewModel::updateSearchQuery,
                onSearch = viewModel::runSearch,
                onClose = viewModel::closeSearch,
                onPick = viewModel::applySearchResult,
            )
        }
    }
}

/** 联网搜索歌曲信息：输入歌名/歌手 → 选一条结果填入标题/歌手/专辑/专辑艺人 */
@Composable
private fun OnlineSearchDialog(
    query: String,
    searching: Boolean,
    searched: Boolean,
    results: List<com.catclaw.music.kt.data.netease.OnlineSong>,
    onQuery: (String) -> Unit,
    onSearch: () -> Unit,
    onClose: () -> Unit,
    onPick: (com.catclaw.music.kt.data.netease.OnlineSong) -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val dim = Color(palette.textSecondary)
    androidx.compose.ui.window.Dialog(
        onDismissRequest = onClose,
        properties = androidx.compose.ui.window.DialogProperties(
            dismissOnBackPress = true,
            dismissOnClickOutside = true,
            usePlatformDefaultWidth = false,
            decorFitsSystemWindows = false,
        ),
    ) {
        androidx.compose.foundation.layout.Box(
            modifier = Modifier
                .fillMaxSize()
                .background(Color.Black.copy(alpha = 0.55f))
                .clickable(
                    interactionSource = androidx.compose.foundation.interaction.MutableInteractionSource(),
                    indication = null,
                    onClick = onClose,
                ),
            contentAlignment = Alignment.Center,
        ) {
        Column(
            modifier = Modifier
                .fillMaxWidth(0.92f)
                .statusBarsPadding()
                .navigationBarsPadding()
                .imePadding()
                // 玻璃卡本身是半透明：先垫一层页面底色，避免编辑页文字透出来叠字
                .background(
                    Color(palette.backgroundStops.last().argb).copy(alpha = 0.94f),
                    RoundedCornerShape(26.dp),
                )
                .glassCard(palette)
                .clickable(
                    interactionSource = androidx.compose.foundation.interaction.MutableInteractionSource(),
                    indication = null,
                    onClick = {},
                )
                .padding(18.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    text = stringResource(R.string.tag_edit_search_title),
                    fontSize = 17.sp,
                    fontWeight = FontWeight.Bold,
                    color = ink,
                    modifier = Modifier.weight(1f),
                )
                PillLabel(
                    text = stringResource(R.string.song_menu_close),
                    onClick = onClose,
                    filled = false,
                )
            }
            Row(
                horizontalArrangement = Arrangement.spacedBy(10.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                androidx.compose.foundation.layout.Box(modifier = Modifier.weight(1f)) {
                    GlassSearchField(
                        query = query,
                        onChange = onQuery,
                        placeholder = stringResource(R.string.tag_edit_search_placeholder),
                        modifier = Modifier.fillMaxWidth(),
                    )
                }
                PillLabel(
                    text = stringResource(R.string.tag_edit_search_go),
                    onClick = onSearch,
                    filled = true,
                    enabled = !searching && query.isNotBlank(),
                )
            }
            if (searching) {
                Text(
                    text = stringResource(R.string.tag_edit_search_go) + "…",
                    fontSize = 12.sp,
                    color = dim,
                )
            } else if (searched && results.isEmpty()) {
                Text(
                    text = stringResource(R.string.tag_edit_search_empty),
                    fontSize = 12.sp,
                    color = dim,
                )
            }
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .heightIn(max = 360.dp)
                    .verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                results.forEach { song ->
                    Column(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(14.dp))
                            .background(ink.copy(alpha = 0.08f))
                            .clickable { onPick(song) }
                            .padding(horizontal = 12.dp, vertical = 10.dp),
                    ) {
                        Text(text = song.title, fontSize = 14.sp, fontWeight = FontWeight.SemiBold, color = ink, maxLines = 1)
                        Text(
                            text = listOf(song.artist, song.album).filter { it.isNotBlank() }.joinToString(" · "),
                            fontSize = 11.sp,
                            color = dim,
                            maxLines = 1,
                        )
                    }
                }
            }
        }
        }
    }
}

/** 局部布局小工具：让一行里的两个字段各自拿到 weight */
@Composable
private fun Box3(modifier: () -> Modifier, content: @Composable () -> Unit) {
    androidx.compose.foundation.layout.Box(modifier = modifier().fillMaxWidth()) { content() }
}

@Composable
private fun EditField(label: String, value: String, onChange: (String) -> Unit) {
    val palette = LocalCatClawPalette.current
    Column(modifier = Modifier.fillMaxWidth()) {
        Text(
            text = label,
            fontSize = 11.sp,
            color = Color(palette.textSecondary),
            modifier = Modifier.padding(start = 4.dp, bottom = 4.dp),
        )
        GlassSearchField(
            query = value,
            onChange = onChange,
            placeholder = label,
            modifier = Modifier.fillMaxWidth(),
        )
    }
}
