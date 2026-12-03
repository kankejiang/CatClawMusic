package com.catclaw.music.kt.di

import com.catclaw.music.kt.core.model.Song
import com.catclaw.music.kt.data.lyrics.OnlineLyricsSource
import com.catclaw.music.kt.data.netease.NeteaseOnlineLyrics
import com.catclaw.music.kt.online.LxOnlineLyrics
import dagger.Module
import dagger.Provides
import dagger.hilt.InstallIn
import dagger.hilt.components.SingletonComponent
import javax.inject.Singleton

/**
 * 在线歌词按来源分派：
 * - `netease:` → 现有网易云歌词（行为不变）
 * - `lx:` → Lyrico 优先 + lx 歌词兜底
 */
@Module
@InstallIn(SingletonComponent::class)
object LyricsSourceModule {

    @Provides
    @Singleton
    fun provideOnlineLyrics(
        netease: NeteaseOnlineLyrics,
        lx: LxOnlineLyrics,
    ): OnlineLyricsSource = object : OnlineLyricsSource {
        override suspend fun lyricsFor(song: Song): String? =
            if (song.remoteId?.startsWith("lx:") == true) lx.lyricsFor(song) else netease.lyricsFor(song)

        /**
         * 三流（原文/译文/罗马音）必须转给具体实现：默认实现只把 [lyricsFor] 的合并文本当原文，
         * 歌词页就拿不到 line.translation/roma，「译/音」按钮不会出现。
         */
        override suspend fun lyricStreamsFor(song: Song): OnlineLyricsSource.LyricsStreams? =
            if (song.remoteId?.startsWith("lx:") == true) {
                lx.lyricStreamsFor(song)
            } else {
                netease.lyricStreamsFor(song)
            }

        /** 本地曲的译文/罗马音靠网易云按歌名+歌手联网补齐（无网返回 null，保持本地歌词） */
        override suspend fun searchStreams(title: String, artist: String): OnlineLyricsSource.LyricsStreams? =
            netease.searchStreams(title, artist)
    }
}
