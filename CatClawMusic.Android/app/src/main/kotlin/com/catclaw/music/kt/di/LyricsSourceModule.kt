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
    }
}
