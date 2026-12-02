package com.catclaw.music.kt.data.di

import com.catclaw.music.kt.data.netease.NeteaseEapi
import com.catclaw.music.kt.data.netease.NeteaseEapiChannel
import dagger.Binds
import dagger.Module
import dagger.hilt.InstallIn
import dagger.hilt.components.SingletonComponent

/**
 * eapi 通道的绑定。接口 + @Inject 实现不会自动连起来，
 * 缺这条绑定报错会出现在 app 的 Hilt 聚合期，离真正缺绑定的地方很远。
 *
 * 在线歌词的 `OnlineLyricsSource` 绑定放在 app 的 `LyricsSourceModule`：
 * 那边要按来源分派（网易云 / LX），data 模块看不到 LX。
 */
@Module
@InstallIn(SingletonComponent::class)
abstract class NeteaseModule {

    @Binds
    abstract fun bindNeteaseEapi(impl: NeteaseEapi): NeteaseEapiChannel
}
