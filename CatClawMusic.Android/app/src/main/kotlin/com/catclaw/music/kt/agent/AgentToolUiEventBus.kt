package com.catclaw.music.kt.agent

import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.asSharedFlow
import javax.inject.Inject
import javax.inject.Singleton

/** UI 卡片里的一行歌词候选。 */
data class LyricsCandidateRow(
    val candidateId: String,
    val source: String,
    val title: String,
    val artist: String,
    val synced: Boolean,
    val wordByWord: Boolean,
    val score: Double,
)

data class CoverCandidateRow(
    val candidateId: String,
    val source: String,
    val title: String,
    val artist: String,
    val album: String,
    val score: Double,
)

data class MetadataDiffRow(val field: String, val oldValue: String, val newValue: String)

data class OnlineCandidateRow(
    val candidateId: String,
    val source: String,
    val title: String,
    val artist: String,
    val formats: String,
)

data class MetadataCandidateRow(
    val index: Int,
    val title: String,
    val artist: String,
    val album: String,
)

/** 媒体工具产生的 UI 事件；卡片只活在当前聊天会话里，不写入 Room。 */
sealed interface MediaAgentEvent {
    val id: String

    data class LyricsCandidates(
        override val id: String,
        val songTitle: String,
        val rows: List<LyricsCandidateRow>,
        val errors: List<String>,
    ) : MediaAgentEvent

    data class CoverCandidates(
        override val id: String,
        val songTitle: String,
        val rows: List<CoverCandidateRow>,
    ) : MediaAgentEvent

    data class MetadataDiff(
        override val id: String,
        val songTitle: String,
        val changeId: String,
        val rows: List<MetadataDiffRow>,
    ) : MediaAgentEvent

    data class OnlineSongs(
        override val id: String,
        val query: String,
        val rows: List<OnlineCandidateRow>,
    ) : MediaAgentEvent

    data class MetadataCandidates(
        override val id: String,
        val query: String,
        val rows: List<MetadataCandidateRow>,
    ) : MediaAgentEvent

    data class WriteResult(
        override val id: String,
        val title: String,
        val message: String,
        val success: Boolean,
    ) : MediaAgentEvent
}

@Singleton
class AgentToolUiEventBus @Inject constructor() {
    private val _events = MutableSharedFlow<MediaAgentEvent>(
        extraBufferCapacity = 16,
    )
    val events: SharedFlow<MediaAgentEvent> = _events.asSharedFlow()

    fun emit(event: MediaAgentEvent) {
        _events.tryEmit(event)
    }
}
