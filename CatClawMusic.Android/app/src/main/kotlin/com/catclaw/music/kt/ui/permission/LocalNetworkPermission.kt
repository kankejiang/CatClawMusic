package com.catclaw.music.kt.ui.permission

import android.Manifest
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.catclaw.music.kt.R
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.PillLabel

/**
 * Android 17（API 37）的「本地网络保护」。
 *
 * 官方规则：targetSdk >= 37 的应用访问局域网地址必须有 `ACCESS_LOCAL_NETWORK` 运行时权限，
 * 缺失时系统在 AppOps 层把该 uid 的 op 置为 `ignore` 并在协议栈深处**静默丢包** ——
 * 表现是 TCP 连接一直 SYN-SENT、10 秒后 `SocketTimeoutException`，日志里没有任何「权限」字样。
 * 且只影响局域网地址：公网与回环（127.0.0.1）不受影响 —— 所以很容易被误判成 NAS / 路由问题。
 *
 * 该权限属于 `NEARBY_DEVICES` 权限组；用户已授予同组其它权限时系统可能不再弹窗。
 * 门禁：Manifest 必须先 **声明**，运行时再 `requestPermissions` —— 未声明时 `pm grant`
 * 也会被 PermissionService 拒绝（`isn't requested by package`）。
 */
object LocalNetworkPermission {

    /** 与 `AndroidManifest.xml` 中的 `<uses-permission>` 保持一致。 */
    const val PERMISSION: String = Manifest.permission.ACCESS_LOCAL_NETWORK

    /**
     * Android 17 起才强制执行；Android 16 及以下仍是旧的 INTERNET 隐式授予（Android 16 的
     * 选择启用试验已废弃），所以旧系统上不请求、直接当作已授予。
     */
    val enforced: Boolean get() = Build.VERSION.SDK_INT >= Build.VERSION_CODES.CINNAMON_BUN

    /**
     * 用 `PackageManager.checkPermission`，**不要**用 `ContextCompat.checkSelfPermission`。
     *
     * 实测（Android 17 / HyperOS）：在「已声明、用户尚未授予」以及「在设置里被撤销」的状态下，
     * `checkSelfPermission` / `Activity.checkPermission` 会错误地返回 GRANTED —— 而 AppOps 仍是
     * uid ignore、连接照样超时（PackageManager 与 AppOps 状态分裂）。用它会永远不弹授权框：
     * `requestPermissions` 立刻回 `granted=true` 且没有弹窗。
     * `PackageManager.checkPermission`（以及 `requestedPermissionsFlags`）在这两种状态下都正确
     * 返回 DENIED / 未授予，所以以它为准。
     */
    fun isGranted(context: Context): Boolean =
        !enforced ||
            context.packageManager.checkPermission(PERMISSION, context.packageName) == PackageManager.PERMISSION_GRANTED

    /** 「去授权」被系统拒绝多次后弹窗不再出现时的兜底：跳到本应用的系统设置页。 */
    fun settingsIntent(context: Context): Intent = Intent(
        Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
        Uri.parse("package:" + context.packageName),
    ).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)

}

/** 给界面用的本地网络权限状态（`rememberLocalNetworkPermission()` 的产品）。 */
data class LocalNetworkPermissionState(
    val enforced: Boolean,
    val granted: Boolean,
    val requestPermission: () -> Unit,
    val openSettings: () -> Unit,
) {
    /** 需要提示 / 引导授权：仅 Android 17+ 且尚未授予时。 */
    val needsPermission: Boolean get() = enforced && !granted
}

/**
 * 订阅本地网络权限状态：
 * - 返回前台（ON_RESUME）时重读 —— 用户可能刚从系统设置里把权限打开；
 * - 系统弹窗的结果也直接反映到状态里。
 */
@Composable
fun rememberLocalNetworkPermission(): LocalNetworkPermissionState {
    val context = LocalContext.current
    var granted by remember { mutableStateOf(LocalNetworkPermission.isGranted(context)) }
    val launcher = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { grantedNow ->
        // 不信回调里的布尔值：状态分裂时系统会不弹窗、直接回 granted=true。
        granted = LocalNetworkPermission.isGranted(context)
        if (grantedNow && !granted) {
            // 「说授予了但实际没生效」→ 只能去系统设置手动允许（HyperOS：权限管理 → 附近设备 → 始终允许）
            runCatching { context.startActivity(LocalNetworkPermission.settingsIntent(context)) }
        }
    }
    val lifecycleOwner = LocalLifecycleOwner.current
    DisposableEffect(lifecycleOwner) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) granted = LocalNetworkPermission.isGranted(context)
        }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }
    return LocalNetworkPermissionState(
        enforced = LocalNetworkPermission.enforced,
        granted = granted,
        requestPermission = { launcher.launch(LocalNetworkPermission.PERMISSION) },
        openSettings = { runCatching { context.startActivity(LocalNetworkPermission.settingsIntent(context)) } },
    )
}

/**
 * 远程音源 / 网络同步页顶部的提示条：Android 17+ 尚未授予本地网络权限时出现。
 * 文案解释「为什么连不上 NAS」，并给「去授权」与「系统设置」两个出口。
 */
@Composable
fun LocalNetworkPermissionBanner(
    state: LocalNetworkPermissionState,
    modifier: Modifier = Modifier,
) {
    if (!state.needsPermission) return
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val shape = RoundedCornerShape(16.dp)
    Column(
        modifier = modifier
            .fillMaxWidth()
            .clip(shape)
            .background(Color(palette.primary).copy(alpha = 0.14f))
            .border(1.dp, Color(palette.primary).copy(alpha = 0.30f), shape)
            .padding(horizontal = 14.dp, vertical = 12.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Text(
            text = stringResource(R.string.local_network_perm_title),
            fontSize = 13.sp,
            fontWeight = FontWeight.SemiBold,
            color = ink,
        )
        Text(
            text = stringResource(R.string.local_network_perm_desc),
            fontSize = 12.sp,
            color = Color(palette.textSecondary),
            lineHeight = 18.sp,
        )
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            PillLabel(
                text = stringResource(R.string.local_network_perm_grant),
                onClick = state.requestPermission,
                filled = true,
            )
            PillLabel(
                text = stringResource(R.string.local_network_perm_settings),
                onClick = state.openSettings,
                filled = false,
            )
        }
    }
}
