package com.catclaw.music.kt

import android.content.Context
import android.content.Intent
import android.content.res.Configuration
import android.os.Bundle
import android.os.LocaleList
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import com.catclaw.music.kt.ui.CatClawRoot
import com.catclaw.music.kt.ui.FloatingAssistantLauncher
import com.catclaw.music.kt.ui.FloatingBallOverlay
import com.catclaw.music.kt.ui.FloatingBallOverlayService
import com.catclaw.music.kt.ui.FloatingBallPreferences
import com.catclaw.music.kt.ui.settings.AppLocale
import com.catclaw.music.kt.ui.theme.CatClawTheme
import dagger.hilt.android.AndroidEntryPoint

@AndroidEntryPoint
class MainActivity : ComponentActivity() {

    /**
     * 应用内语言的落地方式：自己按存的 tag 重建 base context 的 Configuration ——
     * 本 Activity 不是 AppCompatActivity（主题是框架 Theme.DeviceDefault），而 MIUI 这类定制 ROM
     * 甚至没有 locale_manager 服务，不能把生效与否押在框架那条路上。
     */
    override fun attachBaseContext(newBase: Context) {
        val tag = AppLocale.current(newBase)
        if (tag.isEmpty()) {
            super.attachBaseContext(newBase)
            return
        }
        val configuration = Configuration(newBase.resources.configuration)
        configuration.setLocales(LocaleList.forLanguageTags(tag))
        super.attachBaseContext(newBase.createConfigurationContext(configuration))
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        // 【临时】批量处理器验证探针，验证完删除

        enableEdgeToEdge()

        setContent {
            CatClawTheme {
                CatClawRoot()
            }
        }

        FloatingBallPreferences.attach(this)
        FloatingBallOverlay.attach(this)
        FloatingBallOverlayService.sync(this)
        consumeChatIntent(intent)
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        consumeChatIntent(intent)
    }

    override fun onResume() {
        super.onResume()
        FloatingBallOverlay.attach(this)
        FloatingBallOverlay.onAppForeground()
        FloatingBallOverlayService.sync(this)
    }

    override fun onPause() {
        FloatingBallOverlay.onAppBackground()
        super.onPause()
    }

    private fun consumeChatIntent(intent: Intent?) {
        if (intent?.getBooleanExtra(EXTRA_OPEN_CHAT, false) == true) {
            val startVoice = intent.getBooleanExtra(EXTRA_START_VOICE, false)
            intent.removeExtra(EXTRA_OPEN_CHAT)
            intent.removeExtra(EXTRA_START_VOICE)
            FloatingAssistantLauncher.requestChatFromOverlay()
            if (startVoice) FloatingAssistantLauncher.requestExternalVoice()
        }
        if (intent?.getBooleanExtra(EXTRA_OPEN_LYRICS, false) == true) {
            intent.removeExtra(EXTRA_OPEN_LYRICS)
            FloatingAssistantLauncher.requestLyrics()
        }
    }

    companion object {
        const val EXTRA_OPEN_CHAT = "com.catclaw.music.kt.OPEN_CHAT"
        const val EXTRA_START_VOICE = "com.catclaw.music.kt.START_VOICE"
        const val EXTRA_OPEN_LYRICS = "com.catclaw.music.kt.OPEN_LYRICS"
    }
}
