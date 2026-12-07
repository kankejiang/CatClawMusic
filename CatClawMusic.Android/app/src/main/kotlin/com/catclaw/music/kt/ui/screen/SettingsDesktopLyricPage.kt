package com.catclaw.music.kt.ui.screen

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.music.kt.R
import com.catclaw.music.kt.data.lyrics.DesktopLyricSettings
import com.catclaw.music.kt.ui.settings.SettingsViewModel
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.PillLabel
import com.catclaw.music.kt.ui.theme.glassCard
import kotlin.math.roundToInt

private enum class ColorTarget { TEXT, HIGHLIGHT }

/** 设置·桌面歌词子页。 */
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
    var target by remember { mutableStateOf(ColorTarget.TEXT) }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 20.dp),
    ) {
        SubHeader(title = stringResource(R.string.PageTitleDesktopLyric), onBack = onBack)

        LyricPreviewCard(
            textColor = textColor,
            highlightColor = highlightColor,
            doubleLine = doubleLine,
            fontSp = fontSp,
            enabled = desktopWanted,
        )

        Section(title = stringResource(R.string.DesktopLyricDisplaySection), color = secondary) {
            SwitchRow(
                title = stringResource(R.string.DesktopLyricEnable),
                subtitle = stringResource(R.string.DesktopLyricDesc),
                checked = desktopWanted,
                onChecked = { want ->
                    if (!viewModel.setDesktopLyric(want)) {
                        context.startActivity(viewModel.overlayPermissionIntent())
                    }
                },
            )
            if (desktopWanted && !desktopAttached) {
                Row(
                    modifier = Modifier.fillMaxWidth().padding(top = 8.dp),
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

            SentenceModeRow(
                doubleLine = doubleLine,
                onChange = viewModel::setDesktopLyricDoubleLine,
            )

            SliderRow(
                title = stringResource(R.string.DesktopLyricFontSize),
                value = fontSp,
                valueRange = DesktopLyricSettings.MIN_FONT..DesktopLyricSettings.MAX_FONT,
                steps = (DesktopLyricSettings.MAX_FONT - DesktopLyricSettings.MIN_FONT).toInt() - 1,
                label = fontSp.toInt().toString(),
                onValue = viewModel::setDesktopLyricFontSize,
            )

            SwitchRow(
                title = stringResource(R.string.DesktopLyricLockPosition),
                subtitle = stringResource(R.string.DesktopLyricLockPositionDesc),
                checked = locked,
                onChecked = viewModel::setDesktopLyricLocked,
            )
        }

        Section(title = stringResource(R.string.DesktopLyricColor), color = secondary) {
            Row(
                modifier = Modifier.fillMaxWidth().padding(bottom = 10.dp),
                horizontalArrangement = Arrangement.End,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    text = stringResource(R.string.DesktopLyricColorHint),
                    fontSize = 11.sp,
                    color = secondary,
                )
            }

            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                ColorTargetCard(
                    label = stringResource(R.string.DesktopLyricTextTarget),
                    color = textColor,
                    selected = target == ColorTarget.TEXT,
                    modifier = Modifier.weight(1f),
                    onClick = { target = ColorTarget.TEXT },
                )
                ColorTargetCard(
                    label = stringResource(R.string.DesktopLyricHighlightTarget),
                    color = highlightColor,
                    selected = target == ColorTarget.HIGHLIGHT,
                    modifier = Modifier.weight(1f),
                    onClick = { target = ColorTarget.HIGHLIGHT },
                )
            }

            val editingText = target == ColorTarget.TEXT
            val editingColor = if (editingText) textColor else highlightColor
            val hsv = remember(editingColor) {
                FloatArray(3).also { android.graphics.Color.colorToHSV(editingColor, it) }
            }
            val hue = hsv[0]
            val saturation = hsv[1]
            val value = hsv[2]
            val commit: (Float, Float, Float) -> Unit = { h, s, v ->
                val argb = android.graphics.Color.HSVToColor(floatArrayOf(h, s.coerceIn(0f, 1f), v.coerceIn(0f, 1f)))
                if (editingText) viewModel.setDesktopLyricTextColor(argb) else viewModel.setDesktopLyricHighlightColor(argb)
            }

            Row(
                modifier = Modifier.fillMaxWidth().padding(top = 14.dp, bottom = 4.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    text = stringResource(
                        R.string.DesktopLyricAdjusting,
                        if (editingText) stringResource(R.string.DesktopLyricTextTarget)
                        else stringResource(R.string.DesktopLyricHighlightTarget),
                    ),
                    fontSize = 11.sp,
                    color = secondary,
                    modifier = Modifier.weight(1f),
                )
                Text(
                    text = "#%06X".format(editingColor and 0xFFFFFF),
                    fontSize = 11.sp,
                    color = Color(palette.textPrimary),
                )
            }

            ColorBand(
                label = stringResource(R.string.DesktopLyricHue),
                value = hue,
                range = 0f..360f,
                gradient = Brush.horizontalGradient(
                    listOf(
                        Color(0xFFFF3B30), Color(0xFFFF9500), Color(0xFFFFCC00),
                        Color(0xFF34C759), Color(0xFF32ADE6), Color(0xFF007AFF),
                        Color(0xFFAF52DE), Color(0xFFFF2D55), Color(0xFFFF3B30),
                    ),
                ),
                thumbColor = Color(android.graphics.Color.HSVToColor(floatArrayOf(hue, 1f, 1f))),
                onValue = { newHue ->
                    // 白/黑没有有效色相：拖色相时先给一个可见的饱和度和明度。
                    val s = if (saturation < 0.12f) 1f else saturation
                    val v = if (value < 0.12f || value > 0.95f) 0.75f else value
                    commit(newHue, s, v)
                },
            )
            ColorBand(
                label = stringResource(R.string.DesktopLyricLightness),
                value = value * 100f,
                range = 0f..100f,
                gradient = Brush.horizontalGradient(
                    listOf(
                        Color.Black,
                        Color(android.graphics.Color.HSVToColor(floatArrayOf(hue, 1f, 1f))),
                        Color.White,
                    ),
                ),
                thumbColor = Color.White,
                onValue = { newValue ->
                    val s = if (saturation < 0.12f) 1f else saturation
                    commit(hue, s, newValue / 100f)
                },
            )

            PresetColors(
                current = editingColor,
                onPick = { argb ->
                    if (editingText) viewModel.setDesktopLyricTextColor(argb)
                    else viewModel.setDesktopLyricHighlightColor(argb)
                },
            )
        }
    }
}

@Composable
private fun SentenceModeRow(doubleLine: Boolean, onChange: (Boolean) -> Unit) {
    val palette = LocalCatClawPalette.current
    val sub = Color(palette.textSecondary)
    Column(modifier = Modifier.fillMaxWidth().padding(vertical = 4.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = stringResource(R.string.DesktopLyricSentenceCount),
                    style = MaterialTheme.typography.bodyLarge,
                    color = Color(palette.textPrimary),
                )
                Text(
                    text = stringResource(R.string.DesktopLyricDoubleLineDesc),
                    fontSize = 11.sp,
                    lineHeight = 15.sp,
                    color = sub,
                    modifier = Modifier.padding(top = 2.dp),
                )
            }
            Row(
                modifier = Modifier
                    .clip(RoundedCornerShape(14.dp))
                    .background(Color.White.copy(alpha = 0.055f))
                    .border(1.dp, Color.White.copy(alpha = 0.08f), RoundedCornerShape(14.dp))
                    .padding(3.dp),
                horizontalArrangement = Arrangement.spacedBy(3.dp),
            ) {
                ModeButton(
                    text = stringResource(R.string.DesktopLyricSentenceSingle),
                    selected = !doubleLine,
                    onClick = { onChange(false) },
                )
                ModeButton(
                    text = stringResource(R.string.DesktopLyricSentenceDouble),
                    selected = doubleLine,
                    onClick = { onChange(true) },
                )
            }
        }
    }
}

@Composable
private fun ModeButton(text: String, selected: Boolean, onClick: () -> Unit) {
    val palette = LocalCatClawPalette.current
    Text(
        text = text,
        fontSize = 11.sp,
        fontWeight = FontWeight.Bold,
        color = if (selected) Color.White else Color(palette.textSecondary),
        modifier = Modifier
            .clip(RoundedCornerShape(11.dp))
            .background(if (selected) Color.White.copy(alpha = 0.13f) else Color.Transparent)
            .clickable(onClick = onClick)
            .padding(horizontal = 11.dp, vertical = 7.dp),
    )
}

@Composable
private fun LyricPreviewCard(
    textColor: Int,
    highlightColor: Int,
    doubleLine: Boolean,
    fontSp: Float,
    enabled: Boolean,
) {
    val palette = LocalCatClawPalette.current
    val sub = Color(palette.textSecondary)
    val sample = "星空下拥抱着快凋零的温存"
    val cut = (sample.length * 0.42f).toInt().coerceIn(1, sample.length - 1)
    val line = buildAnnotatedString {
        withStyle(SpanStyle(color = Color(textColor), fontWeight = FontWeight.Bold)) {
            append(sample.take(cut))
        }
        withStyle(SpanStyle(color = Color(highlightColor), fontWeight = FontWeight.Bold)) {
            append(sample.drop(cut))
        }
    }
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(bottom = 12.dp)
            .glassCard(palette = palette, corner = 26)
            .padding(16.dp)
            .alpha(if (enabled) 1f else 0.42f),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Box(
                modifier = Modifier
                    .size(5.dp)
                    .clip(CircleShape)
                    .background(Color(0xFF7DFFC4)),
            )
            Text(
                text = stringResource(R.string.DesktopLyricLivePreview),
                fontSize = 10.sp,
                fontWeight = FontWeight.Bold,
                letterSpacing = 1.sp,
                color = Color.White.copy(alpha = 0.52f),
                modifier = Modifier.padding(start = 7.dp).weight(1f),
            )
            Text(
                text = stringResource(R.string.DesktopLyricPreviewTag),
                fontSize = 10.sp,
                color = Color.White.copy(alpha = 0.62f),
                modifier = Modifier
                    .border(1.dp, Color.White.copy(alpha = 0.12f), RoundedCornerShape(99.dp))
                    .padding(horizontal = 8.dp, vertical = 4.dp),
            )
        }
        Text(
            text = line,
            fontSize = fontSp.coerceIn(16f, 24f).sp,
            lineHeight = (fontSp * 1.45f).coerceIn(23f, 35f).sp,
            textAlign = TextAlign.Center,
            modifier = Modifier.fillMaxWidth().padding(top = 18.dp),
        )
        if (doubleLine) {
            Text(
                text = "爱只能在回忆里完整",
                color = Color(textColor).copy(alpha = 0.58f),
                fontSize = (fontSp * 0.72f).coerceIn(13f, 18f).sp,
                fontWeight = FontWeight.Bold,
                textAlign = TextAlign.Center,
                modifier = Modifier.fillMaxWidth().padding(top = 3.dp),
            )
        }
        Text(
            text = if (doubleLine) {
                stringResource(R.string.DesktopLyricPreviewDoubleHint)
            } else {
                stringResource(R.string.DesktopLyricPreviewSingleHint)
            },
            fontSize = 10.5.sp,
            color = sub,
            textAlign = TextAlign.Center,
            modifier = Modifier.fillMaxWidth().padding(top = 8.dp),
        )
    }
}

@Composable
private fun ColorTargetCard(
    label: String,
    color: Int,
    selected: Boolean,
    modifier: Modifier = Modifier,
    onClick: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val shape = RoundedCornerShape(16.dp)
    Row(
        modifier = modifier
            .clip(shape)
            .background(if (selected) Color(palette.primary).copy(alpha = 0.09f) else Color.White.copy(alpha = 0.035f))
            .border(if (selected) 1.dp else 1.dp, if (selected) Color(palette.primary).copy(alpha = 0.55f) else Color.White.copy(alpha = 0.08f), shape)
            .clickable(onClick = onClick)
            .padding(horizontal = 11.dp, vertical = 11.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            modifier = Modifier
                .size(22.dp)
                .clip(CircleShape)
                .background(Color(color))
                .border(2.dp, Color.White.copy(alpha = 0.62f), CircleShape),
        )
        Column(modifier = Modifier.padding(start = 9.dp)) {
            Text(text = label, fontSize = 12.sp, fontWeight = FontWeight.SemiBold, color = Color(palette.textPrimary))
            Text(
                text = "#%06X".format(color and 0xFFFFFF),
                fontSize = 9.5.sp,
                color = Color(palette.textSecondary),
                modifier = Modifier.padding(top = 2.dp),
            )
        }
    }
}

@Composable
private fun ColorBand(
    label: String,
    value: Float,
    range: ClosedFloatingPointRange<Float>,
    gradient: Brush,
    thumbColor: Color,
    onValue: (Float) -> Unit,
) {
    val palette = LocalCatClawPalette.current
    Row(
        modifier = Modifier.fillMaxWidth().padding(vertical = 2.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            text = label,
            fontSize = 10.sp,
            maxLines = 1,
            color = Color(palette.textSecondary),
            modifier = Modifier.width(44.dp),
        )
        Box(modifier = Modifier.weight(1f)) {
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .height(10.dp)
                    .align(Alignment.CenterStart)
                    .clip(RoundedCornerShape(5.dp))
                    .background(gradient)
                    .border(1.dp, Color.White.copy(alpha = 0.10f), RoundedCornerShape(5.dp)),
            )
            Slider(
                value = value.coerceIn(range.start, range.endInclusive),
                onValueChange = onValue,
                valueRange = range,
                modifier = Modifier.fillMaxWidth(),
                colors = SliderDefaults.colors(
                    thumbColor = thumbColor,
                    activeTrackColor = Color.Transparent,
                    inactiveTrackColor = Color.Transparent,
                ),
            )
        }
    }
}

@Composable
private fun PresetColors(current: Int, onPick: (Int) -> Unit) {
    val palette = LocalCatClawPalette.current
    Row(
        modifier = Modifier.fillMaxWidth().padding(top = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(9.dp),
    ) {
        Text(
            text = stringResource(R.string.DesktopLyricHighContrast),
            fontSize = 10.sp,
            color = Color(palette.textSecondary),
        )
        DesktopLyricSettings.COLOR_SWATCHES.forEach { argb ->
            Box(
                modifier = Modifier
                    .size(23.dp)
                    .clip(CircleShape)
                    .background(Color(argb))
                    .border(
                        width = if (argb == current) 2.dp else 1.dp,
                        color = if (argb == current) Color.White else Color.White.copy(alpha = 0.18f),
                        shape = CircleShape,
                    )
                    .clickable(onClick = { onPick(argb) }),
            )
        }
    }
}

