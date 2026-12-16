package com.catclaw.music.kt.ui.song

import android.content.Context
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.catclaw.music.kt.data.db.SongDetailRow
import com.catclaw.music.kt.lyrico.write.SongSaveOutcome
import com.catclaw.music.kt.lyrico.write.SongSaver
import com.catclaw.music.kt.lyrico.write.SavePlacement
import com.catclaw.music.kt.lyrico.write.EditableTags
import com.catclaw.music.kt.lyrico.write.StagedCover
import com.catclaw.music.kt.lyrico.write.StagedLyrics
import com.catclaw.music.kt.lyrico.write.StagedMetadata
import com.catclaw.music.kt.lyrico.write.StagedSongEdits
import dagger.hilt.android.lifecycle.HiltViewModel
import dagger.hilt.android.qualifiers.ApplicationContext
import java.io.File
import javax.inject.Inject
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

data class SongEditUiState(
    val songId: Int = -1,
    val pendingMetadata: StagedMetadata? = null,
    val pendingLyrics: StagedLyrics? = null,
    val pendingCover: StagedCover? = null,
    /** 应用内预览副本；保存前只在 cacheDir 里，不上传 NAS */
    val pendingCoverPath: String? = null,
    val saving: Boolean = false,
    val progress: Float = 0f,
    val successMessage: String? = null,
    val errorMessage: String? = null,
    /** 每次成功保存 +1，让详情页重新加载歌词/详情 */
    val savedVersion: Int = 0,
) {
    val hasPending: Boolean
        get() = pendingMetadata != null || pendingLyrics != null || pendingCover != null
}

/**
 * 歌曲详情页的暂存修改与统一保存。
 *
 * 歌词/封面匹配和标签编辑只调用 stage* 更新这里的内存状态；
 * 点右上角「保存」才调用 [SongSaver] 写源文件（网络曲一次下载、一次上传）。
 */
@HiltViewModel
class SongEditViewModel @Inject constructor(
    @ApplicationContext private val context: Context,
    private val songSaver: SongSaver,
) : ViewModel() {

    private val _state = MutableStateFlow(SongEditUiState())
    val state: StateFlow<SongEditUiState> = _state.asStateFlow()

    fun reset(songId: Int) {
        if (_state.value.songId == songId) return
        _state.value = SongEditUiState(songId = songId)
    }

    fun stageMetadata(value: StagedMetadata) = _state.update { state ->
        val previous = state.pendingMetadata
        val merged = if (previous == null) {
            value.takeIf { it.original != it.edited }
        } else {
            val edited = EditableTags(
                title = pick(previous.original.title, previous.edited.title, value.original.title, value.edited.title),
                artist = pick(previous.original.artist, previous.edited.artist, value.original.artist, value.edited.artist),
                album = pick(previous.original.album, previous.edited.album, value.original.album, value.edited.album),
                albumArtist = pick(previous.original.albumArtist, previous.edited.albumArtist, value.original.albumArtist, value.edited.albumArtist),
                genre = pick(previous.original.genre, previous.edited.genre, value.original.genre, value.edited.genre),
                date = pick(previous.original.date, previous.edited.date, value.original.date, value.edited.date),
                trackNumber = pick(previous.original.trackNumber, previous.edited.trackNumber, value.original.trackNumber, value.edited.trackNumber),
                discNumber = pick(previous.original.discNumber, previous.edited.discNumber, value.original.discNumber, value.edited.discNumber),
                composer = pick(previous.original.composer, previous.edited.composer, value.original.composer, value.edited.composer),
                lyricist = pick(previous.original.lyricist, previous.edited.lyricist, value.original.lyricist, value.edited.lyricist),
                comment = pick(previous.original.comment, previous.edited.comment, value.original.comment, value.edited.comment),
            )
            val mergedValue = StagedMetadata(original = value.original, edited = edited)
            mergedValue.takeIf { it.original != it.edited }
        }
        state.copy(pendingMetadata = merged)
    }

    /**
     * 再次进入编辑页时，上一轮暂存但尚未保存的字段不能因为新一轮 base 不同而丢掉。
     * 新页面改过的字段优先，其余沿用上一轮暂存值。
     */
    private fun pick(
        prevBase: String,
        prevEdited: String,
        nextBase: String,
        nextEdited: String,
    ): String = when {
        nextEdited != nextBase -> nextEdited
        prevEdited != prevBase -> prevEdited
        else -> nextEdited
    }

    fun stageLyrics(value: StagedLyrics) = _state.update {
        it.copy(pendingLyrics = value)
    }

    fun stageCover(value: StagedCover) {
        _state.update { it.copy(pendingCover = value) }
        viewModelScope.launch {
            val path = withContext(Dispatchers.IO) { writeCoverPreview(value) }
            if (_state.value.pendingCover === value) {
                _state.update { it.copy(pendingCoverPath = path) }
            }
        }
    }

    fun save(filePath: String, placement: SavePlacement = SavePlacement.EMBEDDED) {
        val s = _state.value
        if (s.saving || !s.hasPending || s.songId <= 0) return
        val edits = StagedSongEdits(
            metadata = s.pendingMetadata,
            lyrics = s.pendingLyrics,
            cover = s.pendingCover,
        )
        _state.update { it.copy(saving = true, progress = 0f, successMessage = null, errorMessage = null) }
        viewModelScope.launch {
            val outcome = runCatching {
                songSaver.save(s.songId, filePath, edits, placement) { p ->
                    _state.update { if (it.saving) it.copy(progress = p.coerceIn(0f, 1f)) else it }
                }
            }.getOrElse {
                SongSaveOutcome.Failed(it.message ?: it.javaClass.simpleName)
            }
            _state.update {
                when (outcome) {
                    is SongSaveOutcome.Success -> it.copy(
                        saving = false,
                        progress = 1f,
                        pendingMetadata = null,
                        pendingLyrics = null,
                        pendingCover = null,
                        pendingCoverPath = null,
                        savedVersion = it.savedVersion + 1,
                        successMessage = outcome.message,
                    )
                    is SongSaveOutcome.Failed -> it.copy(
                        saving = false,
                        errorMessage = outcome.message,
                    )
                }
            }
        }
    }

    fun dismissSuccess() = _state.update { it.copy(successMessage = null) }

    fun dismissError() = _state.update { it.copy(errorMessage = null) }

    private fun writeCoverPreview(cover: StagedCover): String? = runCatching {
        val dir = File(context.cacheDir, "song_edit").apply { if (!exists()) mkdirs() }
        val ext = when (cover.mime) {
            "image/png" -> "png"
            "image/webp" -> "webp"
            "image/gif" -> "gif"
            else -> "jpg"
        }
        val target = File(dir, "cover_${_state.value.songId}.$ext")
        dir.listFiles()?.forEach { f ->
            if (f.name.startsWith("cover_${_state.value.songId}.") && f != target) {
                runCatching { f.delete() }
            }
        }
        target.writeBytes(cover.bytes)
        target.absolutePath
    }.getOrNull()
}

/**
 * 详情页显示暂存后的数据；不改数据库，也不碰源文件。
 * 保存成功后 [SongEditUiState.pending*] 被清空，页面自然回到数据库/文件真值。
 */
fun SongDetailRow.applyPendingEdits(metadata: StagedMetadata?, coverPath: String?): SongDetailRow {
    var row = this
    if (metadata != null) {
        val e = metadata.edited
        row = row.copy(
            title = e.title,
            artist = e.artist,
            album = e.album,
            genre = e.genre,
            year = e.date.trim().take(4).toIntOrNull() ?: row.year,
            trackNumber = e.trackNumber.trim().toIntOrNull() ?: row.trackNumber,
        )
    }
    if (!coverPath.isNullOrBlank()) row = row.copy(coverArtPath = coverPath)
    return row
}
