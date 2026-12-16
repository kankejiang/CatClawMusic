package com.catclaw.music.kt.ui.song

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.catclaw.music.kt.R
import com.catclaw.music.kt.lyrico.write.SavePlacement
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.PillLabel
import com.catclaw.music.kt.ui.theme.highlightOnGlassCard

/**
 * 保存前问一句：歌词/封面写内嵌、外挂，还是两边都写。
 *
 * 之前网络曲被一刀切改成只写外挂；选了「内嵌」就只更新音频文件并把曲库路径清空，
 * 选了「外挂」就不下载音频（除非还改了元数据），「同时」则两边都落一份。
 */
@Composable
internal fun SavePlacementDialog(
    onPick: (SavePlacement) -> Unit,
    onDismiss: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val accent = Color(highlightOnGlassCard(palette))
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = Color(palette.backgroundStops.last().argb),
        title = {
            Text(
                text = stringResource(R.string.song_detail_save_where_title),
                color = ink,
                fontWeight = FontWeight.SemiBold,
            )
        },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(9.dp)) {
                Text(
                    text = stringResource(R.string.song_detail_save_where_hint),
                    color = Color(palette.textSecondary),
                    fontSize = 12.sp,
                    lineHeight = 18.sp,
                )
                PlacementOption(
                    title = stringResource(R.string.song_detail_save_embedded_title),
                    desc = stringResource(R.string.song_detail_save_embedded_desc),
                    accent = accent,
                    primary = ink,
                    secondary = Color(palette.textSecondary),
                    onClick = { onPick(SavePlacement.EMBEDDED) },
                )
                PlacementOption(
                    title = stringResource(R.string.song_detail_save_external_title),
                    desc = stringResource(R.string.song_detail_save_external_desc),
                    accent = accent,
                    primary = ink,
                    secondary = Color(palette.textSecondary),
                    onClick = { onPick(SavePlacement.EXTERNAL) },
                )
                PlacementOption(
                    title = stringResource(R.string.song_detail_save_both_title),
                    desc = stringResource(R.string.song_detail_save_both_desc),
                    accent = accent,
                    primary = ink,
                    secondary = Color(palette.textSecondary),
                    onClick = { onPick(SavePlacement.BOTH) },
                )
            }
        },
        confirmButton = {
            PillLabel(
                text = stringResource(R.string.song_detail_save_where_cancel),
                onClick = onDismiss,
                filled = false,
            )
        },
    )
}

@Composable
private fun PlacementOption(
    title: String,
    desc: String,
    accent: Color,
    primary: Color,
    secondary: Color,
    onClick: () -> Unit,
) {
    val shape = RoundedCornerShape(15.dp)
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .clip(shape)
            .background(primary.copy(alpha = 0.06f))
            .border(1.dp, primary.copy(alpha = 0.13f), shape)
            .clickable(onClick = onClick)
            .padding(horizontal = 14.dp, vertical = 11.dp),
    ) {
        Text(
            text = title,
            color = accent,
            fontSize = 13.sp,
            fontWeight = FontWeight.SemiBold,
        )
        Spacer(Modifier.height(3.dp))
        Text(
            text = desc,
            color = secondary,
            fontSize = 11.sp,
            lineHeight = 16.sp,
        )
    }
}
