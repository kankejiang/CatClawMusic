package com.catclaw.music.kt.lxmusic.di

import android.content.Context
import androidx.room.Room
import com.catclaw.music.kt.lxmusic.LxMusicRepository
import com.catclaw.music.kt.lxmusic.LxSettingsStore
import com.catclaw.music.kt.lxmusic.runtime.LxEngine
import com.catclaw.music.kt.lxmusic.runtime.LxHost
import com.catclaw.music.kt.lxmusic.runtime.LxHostApi
import com.catclaw.music.kt.lxmusic.store.LxSongMetaDatabase
import com.catclaw.music.kt.lxmusic.store.LxSongMetaStore
import dagger.Module
import dagger.Provides
import dagger.hilt.InstallIn
import dagger.hilt.android.qualifiers.ApplicationContext
import dagger.hilt.components.SingletonComponent
import javax.inject.Singleton

@Module
@InstallIn(SingletonComponent::class)
object LxMusicModule {

    @Provides
    @Singleton
    fun provideLxHost(): LxHostApi = LxHost()

    @Provides
    @Singleton
    fun provideLxEngine(host: LxHostApi, @ApplicationContext context: Context): LxEngine =
        LxEngine(host) {
            // 产物由 tools/lx-bundle/build.mjs 生成并提交在 assets 里
            context.assets.open("lx/lx-core.js").bufferedReader().use { it.readText() }
        }

    @Provides
    @Singleton
    fun provideLxSettingsStore(@ApplicationContext context: Context): LxSettingsStore =
        LxSettingsStore(context)

    @Provides
    @Singleton
    fun provideLxSearchHistoryStore(@ApplicationContext context: Context): com.catclaw.music.kt.lxmusic.LxSearchHistoryStore =
        com.catclaw.music.kt.lxmusic.LxSearchHistoryStore(context)

    @Provides
    @Singleton
    fun provideLxSongMetaDatabase(@ApplicationContext context: Context): LxSongMetaDatabase =
        Room.databaseBuilder(context, LxSongMetaDatabase::class.java, "lx.db")
            .addMigrations(LxSongMetaDatabase.MIGRATION_1_2)
            .build()

    @Provides
    @Singleton
    fun provideLxSongMetaStore(database: LxSongMetaDatabase): LxSongMetaStore =
        LxSongMetaStore(database.metaDao())

    @Provides
    @Singleton
    fun provideLxPlaylistLinkStore(database: LxSongMetaDatabase): com.catclaw.music.kt.lxmusic.store.LxPlaylistLinkStore =
        com.catclaw.music.kt.lxmusic.store.LxPlaylistLinkStore(database.playlistLinkDao())

    @Provides
    @Singleton
    fun provideLxMusicRepository(
        engine: LxEngine,
        metaStore: LxSongMetaStore,
        settings: LxSettingsStore,
        userScripts: com.catclaw.music.kt.lxmusic.scripts.LxUserScriptManager,
    ): LxMusicRepository = LxMusicRepository(engine, metaStore, settings, userScripts)
}
