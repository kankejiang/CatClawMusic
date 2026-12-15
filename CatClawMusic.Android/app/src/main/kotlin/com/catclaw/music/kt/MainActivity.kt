package com.catclaw.music.kt

import android.content.Context
import android.content.Intent
import android.content.res.Configuration
import android.os.Bundle
import android.os.LocaleList
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.lifecycle.lifecycleScope
import com.catclaw.music.kt.data.db.ConnectionDao
import com.catclaw.music.kt.ui.CatClawRoot
import com.catclaw.music.kt.ui.FloatingAssistantLauncher
import com.catclaw.music.kt.ui.FloatingBallOverlay
import com.catclaw.music.kt.ui.FloatingBallOverlayService
import com.catclaw.music.kt.ui.FloatingBallPreferences
import com.catclaw.music.kt.ui.permission.LocalNetworkPermission
import com.catclaw.music.kt.ui.settings.AppLocale
import com.catclaw.music.kt.ui.theme.CatClawTheme
import dagger.hilt.android.AndroidEntryPoint
import javax.inject.Inject
import kotlinx.coroutines.launch

@AndroidEntryPoint
class MainActivity : ComponentActivity() {

    @Inject
    lateinit var connectionDao: ConnectionDao

    /**
     * Android 17 本地网络保护：targetSdk 37 访问局域网必须持有 ACCESS_LOCAL_NETWORK。
     * 注册必须在 Activity STARTED 之前（属性初始化里），结果不在这里处理 ——
     * 各页的 `rememberLocalNetworkPermission` 会在 onResume / 弹窗返回时自行重读状态。
     */
    private val localNetworkPermissionLauncher =
        registerForActivityResult(ActivityResultContracts.RequestPermission()) { }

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
        requestLocalNetworkPermissionIfNeeded()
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

    /**
     * 只在「配过远程音源」（WebDAV / Navidrome / Subsonic / SMB）时自动弹一次「本地网络」授权：
     * 没有远程配置的用户用不到局域网，不打扰。用户拒绝后，远程音源页与网络同步页顶部
     * 的提示条会再次引导（也可从「权限管理」页的「本地网络」行进入）。
     */
    private fun requestLocalNetworkPermissionIfNeeded() {
        if (!LocalNetworkPermission.enforced || LocalNetworkPermission.isGranted(this)) return
        lifecycleScope.launch {
            val hasRemoteProfile = runCatching { connectionDao.all().isNotEmpty() }.getOrDefault(false)
            if (hasRemoteProfile) {
                localNetworkPermissionLauncher.launch(LocalNetworkPermission.PERMISSION)
            }
        }
    }

    companion object {
        const val EXTRA_OPEN_CHAT = "com.catclaw.music.kt.OPEN_CHAT"
        const val EXTRA_START_VOICE = "com.catclaw.music.kt.START_VOICE"
        const val EXTRA_OPEN_LYRICS = "com.catclaw.music.kt.OPEN_LYRICS"
    }
}
