package com.catclaw.music.kt.ui.screen

import com.catclaw.music.kt.data.settings.DiscoverBackground
import androidx.activity.compose.BackHandler
import android.app.Activity
import android.content.res.Configuration
import android.content.Context
import android.content.ContextWrapper
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.size
import androidx.compose.ui.unit.sp
import kotlin.math.roundToInt
import androidx.compose.material3.Icon
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.withStyle
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Switch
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
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.music.kt.R
import com.catclaw.music.kt.core.theme.AppearanceMode
import com.catclaw.music.kt.ui.settings.AppLocale
import com.catclaw.music.kt.ui.settings.BackupRestoreScreen
import com.catclaw.music.kt.ui.settings.DiagnosticLogScreen
import com.catclaw.music.kt.ui.settings.AboutScreen
import com.catclaw.music.kt.ui.settings.PermissionManagementScreen
import com.catclaw.music.kt.ui.settings.AiSettingsScreen
import com.catclaw.music.kt.ui.settings.LocalMusicSettingsScreen
import com.catclaw.music.kt.ui.download.DownloadsScreen
import com.catclaw.music.kt.ui.settings.SettingsViewModel
import com.catclaw.music.kt.data.lyrics.DesktopLyricSettings
import com.catclaw.music.kt.data.settings.CacheSettings
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.highlightOnGlassCard
import com.catclaw.music.kt.ui.theme.BackTile
import com.catclaw.music.kt.ui.theme.GlassChip
import com.catclaw.music.kt.ui.theme.GlassSwitch
import com.catclaw.music.kt.ui.theme.PillLabel
import com.catclaw.music.kt.ui.theme.TouchMin
import com.catclaw.music.kt.ui.theme.EmptyState
import com.catclaw.music.kt.ui.theme.glassCard

/** 设置·桌面歌词子页（从 SettingsScreen.kt 拆出） */
@Composable
internal fun DesktopLyricSettingsScreen(onBack: () -> Unit, viewModel: SettingsViewModel) {
    val palette = LocalCatClawPalette.current
    val context = LocalContext.current
    val secondary = Color(palette.textSecondary)
    val desktopWanted by viewModel.desktopLyricWanted.collectAsStateWithLifecycle()
    val desktopAttached by viewModel.desktopLyricAttached.collectAsStateWithLifecycle()
    val locked by viewModel.desktopLyricLocked.collectAsStateWithLifecycle()
    val fontSp by viewModel.desktopLyricFontSize.collectAsStateWithLifecycle()
    val doubleLine by viewModel.desktopLyricDoubleLine.collectAsStateWithLifecycle()
    val textColor by viewModel.desktopLyricTextColor.collectAsStateWithLifecycle()
    val highlightColor by viewModel.desktopLyricHighlightColor.collectAsStateWithLifecycle()

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 20.dp),
    ) {
        SubHeader(title = stringResource(R.string.PageTitleDesktopLyric), onBack = onBack)

        Section(title = stringResource(R.string.DesktopLyricEnable), color = secondary) {
            SwitchRow(
                title = stringResource(R.string.DesktopLyricEnable),
                subtitle = stringResource(R.string.DesktopLyricDesc),
                // 这里读的是**意图**：窗口没起来时若也显示"关"，用户点一下写成开、界面却仍是关，
                // 开关就成了一个怎么点都不动的控件，而下面那些样式行还被它挡住进不去
                checked = desktopWanted,
                onChecked = { want ->
                    if (!viewModel.setDesktopLyric(want)) {
                        context.startActivity(viewModel.overlayPermissionIntent())
                    }
                },
            )
            if (desktopWanted && !desktopAttached) {
                Row(
                    modifier = Modifier.fillMaxWidth().padding(top = 6.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(
                        text = stringResource(R.string.desktop_lyric_not_attached),
                        fontSize = 12.sp,
                        color = secondary,
                        modifier = Modifier.weight(1f),
                    )
                    PillLabel(
                        text = stringResource(R.string.perm_go_grant),
                        onClick = { context.startActivity(viewModel.overlayPermissionIntent()) },
                        filled = false,
                    )
                }
            }
            if (desktopWanted) {
                SwitchRow(
                    title = stringResource(R.string.DesktopLyricLockPosition),
                    subtitle = stringResource(R.string.DesktopLyricLockPositionDesc),
                    checked = locked,
                    onChecked = { viewModel.setDesktopLyricLocked(it) },
                )
                SliderRow(
                    title = stringResource(R.string.DesktopLyricFontSize),
                    value = fontSp,
                    valueRange = DesktopLyricSettings.MIN_FONT..DesktopLyricSettings.MAX_FONT,
                    steps = (DesktopLyricSettings.MAX_FONT - DesktopLyricSettings.MIN_FONT).toInt() - 1,
                    label = fontSp.toInt().toString(),
                    onValue = { viewModel.setDesktopLyricFontSize(it) },
                )
                SwitchRow(
                    title = stringResource(R.string.DesktopLyricDoubleLine),
                    subtitle = stringResource(R.string.DesktopLyricDoubleLineDesc),
                    checked = doubleLine,
                    onChecked = { viewModel.setDesktopLyricDoubleLine(it) },
                )
                // 这两个颜色悬浮窗一直在读（DesktopLyricController 的 textBase / textFill），
                // 之前设置页没有入口，等于"引擎可配、用户不可配"
                ColorRow(
                    title = stringResource(R.string.DesktopLyricTextColor),
                    current = textColor,
                    onPick = { viewModel.setDesktopLyricTextColor(it) },
                )
                ColorRow(
                    title = stringResource(R.string.DesktopLyricHighlightColor),
                    current = highlightColor,
                    onPick = { viewModel.setDesktopLyricHighlightColor(it) },
                )
                RgbColorBand(
                    title = stringResource(R.string.DesktopLyricTextRgb),
                    color = textColor,
                    onColor = { viewModel.setDesktopLyricTextColor(it) },
                )
                RgbColorBand(
                    title = stringResource(R.string.DesktopLyricHighlightRgb),
                    color = highlightColor,
                    onColor = { viewModel.setDesktopLyricHighlightColor(it) },
                )
            }
        }

        if (desktopWanted) {
            Section(title = stringResource(R.string.DesktopLyricPreview), color = secondary) {
                DesktopLyricPreview(
                    textColor = textColor,
                    highlightColor = highlightColor,
                    doubleLine = doubleLine,
                    fontSp = fontSp,
                )
                Text(
                    text = stringResource(R.string.DesktopLyricPreviewHint),
                    fontSize = 12.sp,
                    color = secondary,
                    modifier = Modifier.padding(top = 6.dp),
                )
            }
        }
    }
}

/** RGB 三通道调色带：拖动任意通道即时改正文/高亮色。 */
@Composable
private fun RgbColorBand(title: String, color: Int, onColor: (Int) -> Unit) {
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val sub = Color(palette.textSecondary)
    val r = (color shr 16) and 0xFF
    val g = (color shr 8) and 0xFF
    val b = color and 0xFF
    Column(modifier = Modifier.fillMaxWidth().padding(vertical = 6.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(text = title, color = ink, style = MaterialTheme.typography.bodyLarge, modifier = Modifier.weight(1f))
            Box(
                modifier = Modifier
                    .size(14.dp)
                    .clip(CircleShape)
                    .background(Color(color))
                    .border(1.dp, ink.copy(alpha = 0.3f), CircleShape),
            )
            Text(
                text = "#%06X".format(color and 0xFFFFFF),
                color = sub,
                fontSize = 11.sp,
                modifier = Modifier.padding(start = 6.dp),
            )
        }
        RgbChannel("R", r, Color(0xFFFF0000)) { v -> onColor(argb(v, g, b)) }
        RgbChannel("G", g, Color(0xFF00C853)) { v -> onColor(argb(r, v, b)) }
        RgbChannel("B", b, Color(0xFF2962FF)) { v -> onColor(argb(r, g, v)) }
    }
}

@Composable
private fun RgbChannel(label: String, value: Int, tint: Color, onValue: (Int) -> Unit) {
    val palette = LocalCatClawPalette.current
    Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.fillMaxWidth()) {
        Text(text = label, color = Color(palette.textSecondary), fontSize = 11.sp, modifier = Modifier.width(18.dp))
        Box(modifier = Modifier.weight(1f)) {
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .height(10.dp)
                    .align(Alignment.Center)
                    .clip(RoundedCornerShape(5.dp))
                    .background(Brush.horizontalGradient(listOf(Color.Black, tint))),
            )
            Slider(
                value = value.toFloat(),
                onValueChange = { onValue(it.roundToInt().coerceIn(0, 255)) },
                valueRange = 0f..255f,
                modifier = Modifier.fillMaxWidth(),
                colors = SliderDefaults.colors(
                    thumbColor = Color(palette.primary),
                    activeTrackColor = Color.Transparent,
                    inactiveTrackColor = Color.Transparent,
                ),
            )
        }
        Text(
            text = value.toString(),
            color = Color(palette.textSecondary),
            fontSize = 11.sp,
            modifier = Modifier.width(30.dp),
            textAlign = TextAlign.End,
        )
    }
}

private fun argb(r: Int, g: Int, b: Int): Int =
    0xFF000000.toInt() or (r.coerceIn(0, 255) shl 16) or (g.coerceIn(0, 255) shl 8) or b.coerceIn(0, 255)

/** 设置页里按当前字体/颜色/单双句实时预览，不创建悬浮窗。 */
@Composable
private fun DesktopLyricPreview(
    textColor: Int,
    highlightColor: Int,
    doubleLine: Boolean,
    fontSp: Float,
) {
    val sample = "夜色刚好落在你的肩上"
    val cut = (sample.length * 0.55f).toInt().coerceIn(1, sample.length - 1)
    val line = buildAnnotatedString {
        withStyle(SpanStyle(color = Color(textColor), fontWeight = FontWeight.Bold)) {
            append(sample.take(cut))
        }
        withStyle(SpanStyle(color = Color(highlightColor), fontWeight = FontWeight.Bold)) {
            append(sample.drop(cut))
        }
    }
    Column(
        modifier = Modifier.fillMaxWidth().padding(vertical = 8.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Text(
            text = line,
            fontSize = fontSp.coerceIn(14f, 26f).sp,
            fontWeight = FontWeight.Bold,
            textAlign = TextAlign.Center,
            modifier = Modifier.fillMaxWidth(),
        )
        if (doubleLine) {
            Text(
                text = "下一句歌词会显示在这里",
                color = Color(textColor),
                fontSize = fontSp.coerceIn(14f, 26f).sp,
                fontWeight = FontWeight.Bold,
                textAlign = TextAlign.Center,
                modifier = Modifier.fillMaxWidth().padding(top = 2.dp),
            )
        }
    }
}
