package com.catclaw.music.kt.ui

import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.catclaw.music.kt.data.lyrics.OverlayPermission
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.glassCard

/**
 * 应用外悬浮球开关。AI 设置里用 card 版，聊天页快捷面板里用 compact 行。
 * 开关打开前必须走系统「显示在其他应用上层」授权；拒绝则保持关闭。
 */
@Composable
internal fun SystemFloatingBallSettingRow(
    modifier: Modifier = Modifier,
    card: Boolean = false,
) {
    val context = LocalContext.current
    val palette = LocalCatClawPalette.current
    val ink = Color(palette.textPrimary)
    val sub = Color(palette.textSecondary)
    val accent = Color(palette.primaryLight)
    val enabled by FloatingBallPreferences.systemEnabled.collectAsStateWithLifecycle()
    var permissionGranted by remember { mutableStateOf(OverlayPermission.granted(context)) }
    var awaitingPermission by remember { mutableStateOf(false) }

    fun enable() {
        FloatingBallPreferences.setSystemEnabled(context, true)
        FloatingBallOverlay.refresh(context)
        FloatingBallOverlayService.sync(context)
    }

    fun disable() {
        FloatingBallPreferences.setSystemEnabled(context, false)
        FloatingBallOverlay.hide()
        FloatingBallOverlayService.sync(context)
    }

    val launcher = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) {
        val granted = OverlayPermission.granted(context)
        permissionGranted = granted
        awaitingPermission = false
        if (granted) {
            enable()
            Toast.makeText(context, "已开启应用外悬浮球", Toast.LENGTH_SHORT).show()
        } else {
            disable()
            Toast.makeText(context, "需要悬浮窗权限才能显示在其他应用上层", Toast.LENGTH_SHORT).show()
        }
    }

    val lifecycleOwner = LocalLifecycleOwner.current
    DisposableEffect(lifecycleOwner) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) {
                val granted = OverlayPermission.granted(context)
                permissionGranted = granted
                if (awaitingPermission) {
                    awaitingPermission = false
                    if (granted) {
                        enable()
                    } else {
                        disable()
                        Toast.makeText(context, "需要悬浮窗权限才能显示在其他应用上层", Toast.LENGTH_SHORT).show()
                    }
                } else if (!granted && FloatingBallPreferences.systemEnabled.value) {
                    // 用户在系统设置里撤销了权限：把开关和窗口一起收掉，避免看起来是开着的。
                    disable()
                }
            }
        }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }

    LaunchedEffect(Unit) {
        FloatingBallPreferences.attach(context)
        FloatingBallOverlay.attach(context)
        permissionGranted = OverlayPermission.granted(context)
        if (!permissionGranted && FloatingBallPreferences.systemEnabled.value) {
            disable()
        } else {
            FloatingBallOverlayService.sync(context)
        }
    }

    val active = enabled && permissionGranted
    val requestToggle: (Boolean) -> Unit = { want ->
        if (!want) {
            disable()
        } else if (OverlayPermission.granted(context)) {
            permissionGranted = true
            enable()
            Toast.makeText(context, "已开启应用外悬浮球，退出应用后显示", Toast.LENGTH_SHORT).show()
        } else {
            awaitingPermission = true
            runCatching { launcher.launch(OverlayPermission.requestIntent(context)) }
                .onFailure {
                    awaitingPermission = false
                    Toast.makeText(context, "无法打开悬浮窗权限设置", Toast.LENGTH_SHORT).show()
                }
        }
    }

    val status = when {
        !permissionGranted -> "需要悬浮窗权限"
        active -> "已开启 · 退出应用后显示"
        else -> "在其他应用上层显示小助手"
    }

    val content: @Composable () -> Unit = {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .toggleable(value = active, onValueChange = requestToggle)
                .padding(vertical = if (card) 4.dp else 8.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            OverlayGlyph(accent)
            Spacer(Modifier.width(11.dp))
            Column(modifier = Modifier.weight(1f)) {
                Text("应用外悬浮球", fontSize = 14.sp, fontWeight = FontWeight.Medium, color = ink)
                Spacer(Modifier.height(2.dp))
                Text(status, fontSize = 10.5.sp, color = if (active) accent.copy(alpha = 0.8f) else sub.copy(alpha = 0.62f))
            }
            Switch(
                checked = active,
                onCheckedChange = null,
                colors = SwitchDefaults.colors(
                    checkedThumbColor = Color.White,
                    checkedTrackColor = accent.copy(alpha = 0.85f),
                    uncheckedThumbColor = ink.copy(alpha = 0.75f),
                    uncheckedTrackColor = Color.White.copy(alpha = 0.12f),
                    uncheckedBorderColor = Color.White.copy(alpha = 0.18f),
                ),
            )
        }
    }

    if (!card) {
        content()
    } else {
        Column(
            modifier = modifier
                .fillMaxWidth()
                .glassCard(palette = palette, corner = 22)
                .padding(horizontal = 16.dp, vertical = 14.dp),
        ) {
            content()
            Spacer(Modifier.height(4.dp))
            Text(
                text = "开启后切到其他应用也会显示；回到本应用会自动收起，不会和聊天页里的悬浮球重复。",
                fontSize = 10.sp,
                lineHeight = 15.sp,
                color = sub.copy(alpha = 0.48f),
            )
            if (!permissionGranted) {
                Spacer(Modifier.height(5.dp))
                Text(
                    text = "点右侧开关会跳到系统「显示在其他应用上层」授权页。",
                    fontSize = 10.sp,
                    color = accent.copy(alpha = 0.78f),
                )
            }
        }
    }
}

@Composable
private fun OverlayGlyph(accent: Color) {
    val shape = RoundedCornerShape(11.dp)
    Box(
        modifier = Modifier
            .size(34.dp)
            .background(accent.copy(alpha = 0.12f), shape)
            .border(1.dp, accent.copy(alpha = 0.22f), shape),
        contentAlignment = Alignment.Center,
    ) {
        Text("外", fontSize = 10.sp, fontWeight = FontWeight.Bold, color = accent)
    }
}
