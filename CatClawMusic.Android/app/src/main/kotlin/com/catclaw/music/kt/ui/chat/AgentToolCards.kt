package com.catclaw.music.kt.ui.chat

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.catclaw.music.kt.agent.MediaAgentEvent
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.glassCard

/**
 * Agent 工具结果卡片。
 *
 * 只显示紧凑摘要，写入仍由 Agent 在审批后执行；卡片不提供绕过审批的按钮。
 */
@Composable
internal fun AgentToolCardStrip(
    cards: List<MediaAgentEvent>,
    onDismiss: (String) -> Unit,
) {
    Column(
        modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp),
        verticalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        cards.take(2).forEach { card ->
            AgentToolCard(card = card, onDismiss = { onDismiss(card.id) })
        }
    }
}

@Composable
private fun AgentToolCard(card: MediaAgentEvent, onDismiss: () -> Unit) {
    val palette = LocalCatClawPalette.current
    val title = when (card) {
        is MediaAgentEvent.LyricsCandidates -> "歌词候选"
        is MediaAgentEvent.CoverCandidates -> "封面候选"
        is MediaAgentEvent.MetadataDiff -> "准备修改标签"
        is MediaAgentEvent.MetadataCandidates -> "元数据候选"
        is MediaAgentEvent.OnlineSongs -> "在线歌曲"
        is MediaAgentEvent.WriteResult -> if (card.success) "写入成功" else "写入失败"
    }
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .glassCard(palette = palette, corner = 18)
            .padding(horizontal = 12.dp, vertical = 10.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(
                text = title,
                fontSize = 11.sp,
                fontWeight = FontWeight.Bold,
                color = Color(palette.textPrimary),
                modifier = Modifier.weight(1f),
            )
            Text(
                text = "×",
                fontSize = 17.sp,
                color = Color(palette.textSecondary),
                modifier = Modifier
                    .clip(RoundedCornerShape(99.dp))
                    .background(Color.White.copy(alpha = 0.06f))
                    .padding(horizontal = 8.dp, vertical = 1.dp)
                    .clickable(onClick = onDismiss),
            )
        }
        when (card) {
            is MediaAgentEvent.LyricsCandidates -> {
                if (card.rows.isEmpty()) {
                    Text("没有找到歌词候选", fontSize = 11.sp, color = Color(palette.textSecondary))
                } else {
                    card.rows.take(5).forEachIndexed { index, row ->
                        Text(
                            text = "${index + 1}. ${row.source} · ${row.title}${if (row.artist.isBlank()) "" else " - ${row.artist}"}" +
                                if (row.synced) " · 同步" else " · 文本",
                            fontSize = 11.sp,
                            color = Color(palette.textPrimary),
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.padding(top = 5.dp),
                        )
                    }
                    Text(
                        text = "对 Yuki 说「写第 N 个」即可申请写入",
                        fontSize = 10.sp,
                        color = Color(palette.textSecondary),
                        modifier = Modifier.padding(top = 5.dp),
                    )
                }
            }

            is MediaAgentEvent.CoverCandidates -> {
                if (card.rows.isEmpty()) {
                    Text("没有找到封面候选", fontSize = 11.sp, color = Color(palette.textSecondary))
                } else {
                    card.rows.take(5).forEachIndexed { index, row ->
                        Text(
                            text = "${index + 1}. ${row.source} · ${row.title}" +
                                if (row.album.isBlank()) "" else " · ${row.album}",
                            fontSize = 11.sp,
                            color = Color(palette.textPrimary),
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.padding(top = 5.dp),
                        )
                    }
                    Text(
                        text = "对 Yuki 说「写第 N 个封面」",
                        fontSize = 10.sp,
                        color = Color(palette.textSecondary),
                        modifier = Modifier.padding(top = 5.dp),
                    )
                }
            }

            is MediaAgentEvent.MetadataDiff -> {
                card.rows.take(8).forEach { row ->
                    Text(
                        text = "${row.field}：${row.oldValue.ifBlank { "空" }} → ${row.newValue.ifBlank { "空" }}",
                        fontSize = 11.sp,
                        color = Color(palette.textPrimary),
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.padding(top = 4.dp),
                    )
                }
                Text(
                    text = "确认后让 Yuki 执行写入",
                    fontSize = 10.sp,
                    color = Color(palette.textSecondary),
                    modifier = Modifier.padding(top = 5.dp),
                )
            }

            is MediaAgentEvent.MetadataCandidates -> {
                card.rows.take(5).forEach { row ->
                    Text(
                        text = "${row.index + 1}. ${row.title} - ${row.artist}",
                        fontSize = 11.sp,
                        color = Color(palette.textPrimary),
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.padding(top = 4.dp),
                    )
                }
            }
            is MediaAgentEvent.OnlineSongs -> {
                if (card.rows.isEmpty()) {
                    Text("没有找到在线歌曲", fontSize = 11.sp, color = Color(palette.textSecondary))
                } else {
                    card.rows.take(5).forEachIndexed { index, row ->
                        Text(
                            text = "${index + 1}. ${row.source} · ${row.title}" +
                                if (row.artist.isBlank()) "" else " - ${row.artist}",
                            fontSize = 11.sp,
                            color = Color(palette.textPrimary),
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.padding(top = 4.dp),
                        )
                    }
                    Text(
                        text = "对 Yuki 说「播放第 N 首」",
                        fontSize = 10.sp,
                        color = Color(palette.textSecondary),
                        modifier = Modifier.padding(top = 5.dp),
                    )
                }
            }

            is MediaAgentEvent.WriteResult -> {
                Text(
                    text = card.message,
                    fontSize = 11.sp,
                    color = if (card.success) Color(0xFF7DFFC4) else Color(0xFFFF8A80),
                    maxLines = 3,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.padding(top = 5.dp),
                )
            }
        }
    }
}
