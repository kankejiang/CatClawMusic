package com.catclaw.music.kt.ui.lx

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.music.kt.R
import com.catclaw.music.kt.lxmusic.LxQuality
import com.catclaw.music.kt.lxmusic.LxSourceRegistry
import com.catclaw.music.kt.ui.components.RdTopBar
import com.catclaw.music.kt.ui.theme.BackTile
import com.catclaw.music.kt.ui.theme.GlassChip
import com.catclaw.music.kt.ui.theme.GlassSwitch
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.glassCard

/**
 * LX 音乐设置：源、音质、搜索页与列表展示项。
 *
 * 所有值都存在 `LxSettingsStore`（SharedPreferences），与 LX 页/取链逻辑同一个来源，
 * 改完立即生效、无需重启。
 */
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun LxSettingsScreen(
    onBack: () -> Unit,
    viewModel: LxSettingsViewModel = hiltViewModel(),
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val enabledSources by viewModel.settings.enabledSources.collectAsStateWithLifecycle()
    val defaultSource by viewModel.settings.defaultSource.collectAsStateWithLifecycle()
    val quality by viewModel.settings.quality.collectAsStateWithLifecycle()
    val showHotSearch by viewModel.settings.showHotSearch.collectAsStateWithLifecycle()
    val showHistorySearch by viewModel.settings.showHistorySearch.collectAsStateWithLifecycle()
    val showSource by viewModel.settings.showSource.collectAsStateWithLifecycle()
    val showAlbum by viewModel.settings.showAlbum.collectAsStateWithLifecycle()
    val showInterval by viewModel.settings.showInterval.collectAsStateWithLifecycle()

    Column(modifier = Modifier.fillMaxSize().statusBarsPadding().padding(horizontal = 16.dp)) {
        RdTopBar(
            title = stringResource(R.string.lx_settings_title),
            subtitle = stringResource(R.string.lx_settings_subtitle),
            onBack = onBack,
            backDescription = stringResource(R.string.lx_back),
        )

        Column(
            modifier = Modifier
                .fillMaxWidth()
                .verticalScroll(rememberScrollState())
                .padding(bottom = 24.dp),
        ) {
            // ── 音源 ──
            SettingsCard {
                SectionTitle(stringResource(R.string.lx_default_source))
                Text(
                    text = stringResource(R.string.lx_all_sources_hint),
                    fontSize = 11.sp,
                    color = secondary,
                )
                Spacer(Modifier.height(8.dp))
                FlowRow(
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    LxSourceRegistry.ALL.filter { it.id in enabledSources }.forEach { source ->
                        GlassChip(
                            label = source.name,
                            selected = defaultSource == source.id,
                            onClick = { viewModel.setDefaultSource(source.id) },
                        )
                    }
                }
            }

            Spacer(Modifier.height(12.dp))
            SettingsCard {
                SectionTitle(stringResource(R.string.lx_enabled_sources))
                LxSourceRegistry.ALL.forEach { source ->
                    GlassSwitch(
                        label = source.name,
                        checked = source.id in enabledSources,
                        onChange = { checked -> viewModel.toggleSource(source.id, checked) },
                    )
                }
            }

            Spacer(Modifier.height(12.dp))
            SettingsCard {
                SectionTitle(stringResource(R.string.lx_play_quality))
                Text(
                    text = stringResource(R.string.lx_quality_hint),
                    fontSize = 11.sp,
                    color = secondary,
                )
                Spacer(Modifier.height(6.dp))
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    LxQuality.ORDER.forEach { item ->
                        GlassChip(
                            label = when (item) {
                                LxQuality.FLAC24BIT -> "24bit"
                                LxQuality.FLAC -> stringResource(R.string.lx_quality_lossless)
                                LxQuality.K320 -> "320k"
                                else -> "128k"
                            },
                            selected = quality == item,
                            onClick = { viewModel.setQuality(item) },
                        )
                    }
                }
            }

            Spacer(Modifier.height(12.dp))
            SettingsCard {
                SectionTitle(stringResource(R.string.lx_search_page))
                GlassSwitch(
                    label = stringResource(R.string.lx_show_search_history),
                    checked = showHistorySearch,
                    onChange = viewModel::setShowHistorySearch,
                )
                GlassSwitch(
                    label = stringResource(R.string.lx_show_hot_search),
                    checked = showHotSearch,
                    onChange = viewModel::setShowHotSearch,
                )
                Spacer(Modifier.height(8.dp))
                GlassChip(
                    label = stringResource(R.string.lx_clear_search_history),
                    selected = false,
                    onClick = viewModel::clearHistory,
                    compact = true,
                )
            }

            Spacer(Modifier.height(12.dp))
            SettingsCard {
                SectionTitle(stringResource(R.string.lx_list_display))
                GlassSwitch(
                    label = stringResource(R.string.lx_show_source),
                    checked = showSource,
                    onChange = viewModel::setListShowSource,
                )
                GlassSwitch(
                    label = stringResource(R.string.lx_show_album),
                    checked = showAlbum,
                    onChange = viewModel::setListShowAlbum,
                )
                GlassSwitch(
                    label = stringResource(R.string.lx_show_duration),
                    checked = showInterval,
                    onChange = viewModel::setListShowInterval,
                )
            }
        }
    }
}

@Composable
private fun SettingsCard(content: @Composable () -> Unit) {
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .glassCard(corner = 20)
            .padding(horizontal = 14.dp, vertical = 12.dp),
    ) {
        content()
    }
}

@Composable
private fun SectionTitle(title: String) {
    Text(
        text = title,
        fontSize = 14.sp,
        fontWeight = FontWeight.SemiBold,
        color = Color(LocalCatClawPalette.current.textPrimary),
        modifier = Modifier.padding(bottom = 4.dp),
    )
}
