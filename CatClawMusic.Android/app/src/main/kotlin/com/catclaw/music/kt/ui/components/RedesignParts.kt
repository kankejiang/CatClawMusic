package com.catclaw.music.kt.ui.components

import androidx.compose.foundation.background
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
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
import com.catclaw.music.kt.ui.player.CoverTile
import com.catclaw.music.kt.ui.theme.GlassChip
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.highlightOnGlassCard

/**
 * 网易云 / LX 共用的新版设计组件（对齐 `.trae/specs/ui-redesign/demo.html`）。
 *
 * 约定：歌曲行、歌单卡、榜单卡、歌手卡只在这里实现一次；
 * 两个数据源通过参数 / slot 挂自己的角标（音源、音质、VIP、下载等），不再各页面各画一套。
 */

// ───────────────────────── 顶部 tab ─────────────────────────

@Composable
fun RdTabsBar(titles: List<String>, selected: Int, onSelect: (Int) -> Unit) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .horizontalScroll(rememberScrollState())
            .padding(horizontal = 14.dp),
        horizontalArrangement = Arrangement.spacedBy(4.dp),
    ) {
        titles.forEachIndexed { index, title ->
            val active = index == selected
            Column(
                modifier = Modifier
                    .clip(RoundedCornerShape(10.dp))
                    .clickable { onSelect(index) }
                    .padding(horizontal = 14.dp, vertical = 8.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                Text(
                    text = title,
                    fontSize = 14.sp,
                    fontWeight = if (active) FontWeight.Bold else FontWeight.Medium,
                    color = if (active) primary else secondary,
                    maxLines = 1,
                )
                Spacer(Modifier.height(5.dp))
                Box(
                    modifier = Modifier
                        .width(if (active) 18.dp else 0.dp)
                        .height(3.dp)
                        .clip(RoundedCornerShape(2.dp))
                        .background(if (active) primary else Color.Transparent),
                )
            }
        }
    }
}

// ───────────────────────── 分组头 ─────────────────────────

@Composable
fun RdSectionHeader(title: String, action: String? = null, onAction: (() -> Unit)? = null) {
    val palette = LocalCatClawPalette.current
    Row(
        modifier = Modifier.fillMaxWidth().padding(start = 18.dp, end = 18.dp, top = 20.dp, bottom = 10.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            text = title,
            fontSize = 17.sp,
            fontWeight = FontWeight.Bold,
            color = Color(palette.textPrimary),
            modifier = Modifier.weight(1f),
        )
        if (action != null) {
            Text(
                text = action,
                fontSize = 11.5.sp,
                color = Color(palette.textSecondary),
                modifier = Modifier
                    .clip(RoundedCornerShape(999.dp))
                    .then(if (onAction != null) Modifier.clickable(onClick = onAction) else Modifier)
                    .padding(horizontal = 6.dp, vertical = 2.dp),
            )
        }
    }
}

// ───────────────────────── 歌曲行 ─────────────────────────

/**
 * 通用歌曲行。
 * @param badgeText  标题后面的小角标（VIP / Hi-Res / 音源等），null 不显示
 * @param leading    左侧额外内容（序号、播放中图标等）
 * @param trailing   右侧额外内容（下载、更多菜单等）；默认显示播放箭头
 */
@Composable
@OptIn(ExperimentalFoundationApi::class)
fun RdSongRow(
    title: String,
    subtitle: String,
    coverUrl: String?,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    onLongClick: (() -> Unit)? = null,
    badgeText: String? = null,
    titleBadge: (@Composable () -> Unit)? = null,
    leading: (@Composable () -> Unit)? = null,
    trailing: (@Composable () -> Unit)? = null,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    Row(
        modifier = modifier
            .fillMaxWidth()
            .then(
                if (onLongClick != null) {
                    Modifier.combinedClickable(onClick = onClick, onLongClick = onLongClick)
                } else {
                    Modifier.clickable(onClick = onClick)
                },
            )
            .padding(vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        leading?.let {
            Box(modifier = Modifier.padding(end = 10.dp), contentAlignment = Alignment.Center) { it() }
        }
        CoverTile(
            coverArtPath = coverUrl,
            audioPath = null,
            maxPx = 96,
            modifier = Modifier
                .size(46.dp)
                .clip(RoundedCornerShape(8.dp))
                .background(Color(palette.primary).copy(alpha = 0.12f)),
        ) {
            Text(title.take(1), fontSize = 16.sp, fontWeight = FontWeight.Bold, color = primary)
        }
        Spacer(Modifier.width(12.dp))
        Column(modifier = Modifier.weight(1f)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    text = title,
                    fontSize = 14.5.sp,
                    fontWeight = FontWeight.SemiBold,
                    color = primary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f, fill = false),
                )
                if (titleBadge != null) {
                    titleBadge()
                } else if (!badgeText.isNullOrBlank()) {
                    Spacer(Modifier.width(6.dp))
                    RdTag(text = badgeText)
                }
            }
            Text(
                text = subtitle,
                fontSize = 11.sp,
                color = secondary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
        if (trailing != null) {
            trailing()
        } else {
            Text("▶", fontSize = 11.sp, color = secondary.copy(alpha = 0.65f))
        }
    }
}

/** 小角标（VIP / 音源 / 音质） */
@Composable
fun RdTag(text: String, color: Color = Color(0xFFFFB27A), modifier: Modifier = Modifier) {
    Text(
        text = text,
        fontSize = 8.5.sp,
        fontWeight = FontWeight.Bold,
        color = color,
        maxLines = 1,
        modifier = modifier
            .clip(RoundedCornerShape(4.dp))
            .background(color.copy(alpha = 0.14f))
            .padding(horizontal = 4.dp, vertical = 1.dp),
    )
}

// ───────────────────────── 卡片 ─────────────────────────

@Composable
fun RdPlaylistCard(
    coverUrl: String?,
    name: String,
    meta: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    width: Int = 118,
    cornerBadge: String? = null,
    fillWidth: Boolean = false,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    Column(
        modifier = (if (fillWidth) modifier.fillMaxWidth() else modifier.width(width.dp))
            .clip(RoundedCornerShape(12.dp))
            .clickable(onClick = onClick),
    ) {
        Box {
            CoverTile(
                coverArtPath = coverUrl,
                audioPath = null,
                maxPx = 256,
                modifier = Modifier
                    .fillMaxWidth()
                    .aspectRatio(1f)
                    .clip(RoundedCornerShape(10.dp))
                    .background(Color(palette.primary).copy(alpha = 0.12f)),
            ) {
                Text(name.take(1), fontSize = 24.sp, fontWeight = FontWeight.Bold, color = primary)
            }
            if (!cornerBadge.isNullOrBlank()) {
                Text(
                    text = cornerBadge,
                    fontSize = 8.5.sp,
                    color = Color.White.copy(alpha = 0.9f),
                    modifier = Modifier.align(Alignment.TopStart).padding(6.dp),
                )
            }
        }
        Text(
            text = name,
            fontSize = 12.sp,
            fontWeight = FontWeight.SemiBold,
            color = primary,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(top = 7.dp),
        )
        Text(
            text = meta,
            fontSize = 10.sp,
            color = secondary,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
        )
    }
}

/** 榜单卡：渐变底 + 居中榜单名 */
@Composable
fun RdRankCard(
    name: String,
    onClick: () -> Unit,
    meta: String? = null,
    modifier: Modifier = Modifier,
    gradient: List<Color> = listOf(Color(0xFF3A2C6E), Color(0xFF7B4BFF), Color(0xFFFF7EB0)),
    fillWidth: Boolean = false,
) {
    val palette = LocalCatClawPalette.current
    Column(
        modifier = (if (fillWidth) modifier.fillMaxWidth() else modifier.width(118.dp))
            .clip(RoundedCornerShape(12.dp))
            .clickable(onClick = onClick),
    ) {
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .height(118.dp)
                .clip(RoundedCornerShape(10.dp))
                .background(Brush.linearGradient(gradient)),
            contentAlignment = Alignment.Center,
        ) {
            Text(
                text = name,
                fontSize = 17.sp,
                fontWeight = FontWeight.Bold,
                color = Color.White,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.padding(horizontal = 8.dp),
            )
        }
        Text(
            text = meta ?: name,
            fontSize = 12.sp,
            fontWeight = FontWeight.SemiBold,
            color = Color(palette.textPrimary),
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(top = 7.dp),
        )
    }
}

@Composable
fun RdArtistCard(name: String, picUrl: String?, onClick: () -> Unit, modifier: Modifier = Modifier, meta: String? = null) {
    val palette = LocalCatClawPalette.current
    Column(
        modifier = modifier.width(74.dp).clip(RoundedCornerShape(12.dp)).clickable(onClick = onClick),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        CoverTile(
            coverArtPath = picUrl,
            audioPath = null,
            maxPx = 192,
            modifier = Modifier
                .size(70.dp)
                .clip(CircleShape)
                .background(Color(palette.primary).copy(alpha = 0.12f)),
        ) {
            Text(name.take(1), fontSize = 22.sp, fontWeight = FontWeight.Bold, color = Color(palette.textPrimary))
        }
        Text(
            text = name,
            fontSize = 11.5.sp,
            fontWeight = FontWeight.SemiBold,
            color = Color(palette.textPrimary),
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(top = 6.dp),
        )
        if (!meta.isNullOrBlank()) {
            Text(
                text = meta,
                fontSize = 9.5.sp,
                color = Color(palette.textSecondary),
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
    }
}

// ───────────────────────── 加载更多 ─────────────────────────

@Composable
fun RdLoadMore(loading: Boolean, hasMore: Boolean, onLoadMore: () -> Unit) {
    val palette = LocalCatClawPalette.current
    Box(
        modifier = Modifier.fillMaxWidth().padding(vertical = 14.dp),
        contentAlignment = Alignment.Center,
    ) {
        when {
            loading -> Text(
                text = stringResource(R.string.netease_loading),
                fontSize = 12.sp,
                color = Color(palette.textSecondary),
            )
            hasMore -> GlassChip(
                label = stringResource(R.string.netease_more),
                selected = false,
                onClick = onLoadMore,
            )
            else -> Spacer(Modifier.height(1.dp))
        }
    }
}

/** 播放量格式化：1.2亿 / 3456万 / 1234 */
fun formatRdCount(count: Long): String = when {
    count >= 100_000_000 -> String.format("%.1f亿", count / 100_000_000.0)
    count >= 10_000 -> String.format("%.0f万", count / 10_000.0)
    else -> count.toString()
}

/** 供横滑行使用的内边距 */
val RdRowPadding = PaddingValues(horizontal = 18.dp)

/** 胶囊分段 tab（音乐/歌单、单曲/歌单等）：选中项反白 */
@Composable
fun RdSegTabs(
    options: List<String>,
    selected: Int,
    onSelect: (Int) -> Unit,
    modifier: Modifier = Modifier,
) {
    val palette = LocalCatClawPalette.current
    Row(
        modifier = modifier
            .clip(RoundedCornerShape(999.dp))
            .background(Color(palette.textPrimary).copy(alpha = 0.07f))
            .padding(3.dp),
        horizontalArrangement = Arrangement.spacedBy(3.dp),
    ) {
        options.forEachIndexed { index, label ->
            val active = index == selected
            Text(
                text = label,
                fontSize = 12.sp,
                fontWeight = if (active) FontWeight.SemiBold else FontWeight.Normal,
                color = if (active) Color(0xFF101114) else Color(palette.textSecondary),
                maxLines = 1,
                modifier = Modifier
                    .clip(RoundedCornerShape(999.dp))
                    .background(if (active) Color(palette.textPrimary) else Color.Transparent)
                    .clickable { onSelect(index) }
                    .padding(horizontal = 16.dp, vertical = 6.dp),
            )
        }
    }
}

/** 音源角标（LX：酷我 / 酷狗 / QQ / 网易 / 咪咕），用于歌曲行、歌单卡 */
@Composable
fun RdSourceTag(source: String, modifier: Modifier = Modifier) {
    Text(
        text = source,
        fontSize = 8.sp,
        fontWeight = FontWeight.SemiBold,
        color = Color(LocalCatClawPalette.current.textSecondary),
        maxLines = 1,
        modifier = modifier
            .clip(RoundedCornerShape(4.dp))
            .background(Color(LocalCatClawPalette.current.textPrimary).copy(alpha = 0.08f))
            .padding(horizontal = 4.dp, vertical = 1.dp),
    )
}

/** 统一顶栏：圆角返回 + 标题/副标题 + 右侧动作区（网易云 Hub / LX 共用） */
@Composable
fun RdTopBar(
    title: String,
    onBack: () -> Unit,
    subtitle: String? = null,
    modifier: Modifier = Modifier,
    actions: (@Composable () -> Unit)? = null,
    backDescription: String = stringResource(R.string.GoBack),
) {
    val palette = LocalCatClawPalette.current
    Row(
        modifier = modifier.fillMaxWidth().padding(top = 6.dp, bottom = 2.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        com.catclaw.music.kt.ui.theme.BackTile(
            onBack = onBack,
            description = backDescription,
        )
        Column(modifier = Modifier.padding(start = 12.dp).weight(1f)) {
            Text(
                text = title,
                fontSize = 22.sp,
                fontWeight = FontWeight.Bold,
                color = Color(palette.textPrimary),
            )
            if (!subtitle.isNullOrBlank()) {
                Text(
                    text = subtitle,
                    fontSize = 11.sp,
                    color = Color(palette.textSecondary).copy(alpha = 0.9f),
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
        actions?.invoke()
    }
}
