package com.catclaw.music.kt.data.settings

import android.content.Context
import dagger.hilt.android.qualifiers.ApplicationContext
import javax.inject.Inject
import javax.inject.Singleton

/**
 * 「重置所有设置」= 把这些 SharedPreferences 文件整份清空，对应 MAUI `GeneralSettingsViewModel.ResetSettingsAsync`
 * 里的 `Preferences.Clear()` + 语言退回"跟随系统"。
 *
 * 名单必须与代码里真实用过的存储文件名一致——`SettingsResetTest` 会**扫源码**钉住这条：
 * 新加一个 prefs 文件却忘了登记，重置后就会留下一半旧设置，那比完全不清更难查。
 *
 * 注意：各设置类是 `@Singleton`，内存里的那份值不会跟着文件消失。
 * 所以页面把话说明白：要全部生效得重启应用（MAUI 同一约束，它没说出来而已）。
 */
@Singleton
class SettingsReset @Inject constructor(
    @ApplicationContext private val context: Context,
) {

    /** @return 被清空的存储文件名，页面用它报"重置了 N 项" */
    fun resetNow(): List<String> {
        STORES.forEach { name ->
            context.getSharedPreferences(name, Context.MODE_PRIVATE).edit().clear().apply()
        }
        return STORES
    }

    companion object {
        /**
         * appearance / lyrics / desktop_lyric / equalizer 各是一个功能的文件；
         * `catclaw_state` 是公共文件（LLM 配置、缓存上限、本地扫描设置、诊断日志、播放状态都在里面），
         * 清一份等于清五处——这与 MAUI 的 `Preferences.Clear()` 语义一致（它也只有一份）。
         */
        val STORES = listOf(
            "appearance",
            "lyrics",
            "desktop_lyric",
            "equalizer",
            "catclaw_state",
            "catclaw_usage",
            "catclaw_music_sources",
            "catclaw_download_tasks",
            "app_locale",
            // 网易云 eapi 的桌面客户端设备指纹。它不是"用户设置"，但重置后重新生成即可，
            // 功能不受影响（账号态在天关网那边，本端还没有登录态）。
            "netease_eapi",
            // 网易云登录 cookie / 账号名。重置所有设置应当一并登出。
            "netease_session",
            // 网易云播放音质偏好（无损/Hi-Res/臻音/320k/128k）
            "netease_quality",
            // 网易云游客令牌（MUSIC_A）的设备指纹。重置后重新注册即可，功能不受影响。
            "netease_anon",
            "netease_fm",
        "unified_search",
        "song_recognition",
        // 聊天页用户自定义头像（聊天头像 URI）
        "chat_avatar",
        // 聊天页＋面板的权限 / 计划模式 / 确认方式
        "chat_plus_policy",
        // 语音通话的合成方式：Edge 在线 / Android 系统 TTS
        "voice_tts",
        "agent_plan",
    )
    }
}
