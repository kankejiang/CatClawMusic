package com.catclaw.music.kt.lyrico.write

import com.catclaw.music.kt.lyrico.lyrics.LyricoLyricsFormat

/**
 * 详情页暂存的修改：匹配/编辑阶段不碰源文件，点右上角「保存」时一次性落盘。
 *
 * 网络曲只会下载、上传各一次；本地曲只在保存时才真正改写文件。
 */
enum class SavePlacement {
    /** 写进音频标签（MP3/FLAC/MP4 及 WAV/AIFF 的 ID3v2 块）；元数据标签始终走这里 */
    EMBEDDED,

    /** 歌词/封面写成同目录同名侧车文件，不改动音频文件 */
    EXTERNAL,

    /** 内嵌与外挂各写一份；只有文件写全成功才更新曲库 */
    BOTH,
}

data class StagedLyrics(
    /** 已经按选择格式编码好的内嵌歌词文本 */
    val text: String,
    /** 详情页歌词预览用的纯文本行 */
    val previewLines: List<String>,
    val format: LyricoLyricsFormat,
)

data class StagedCover(
    val bytes: ByteArray,
    val mime: String,
)

/**
 * 元数据编辑页的「原始值 → 修改后值」。保存时按字段差值合并到文件现有标签上，
 * 未在编辑页出现的字段（例如原来就有的封面/歌词/其他标签）不会被清空。
 */
data class StagedMetadata(
    val original: EditableTags,
    val edited: EditableTags,
)

data class StagedSongEdits(
    val metadata: StagedMetadata? = null,
    val lyrics: StagedLyrics? = null,
    val cover: StagedCover? = null,
) {
    val isEmpty: Boolean
        get() = metadata == null && lyrics == null && cover == null
}

sealed interface SongSaveOutcome {
    data class Success(val message: String) : SongSaveOutcome
    data class Failed(val message: String) : SongSaveOutcome
}
