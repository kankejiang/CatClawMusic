package com.catclaw.music.kt.ui.components

import android.content.Intent
import android.net.Uri
import android.os.Environment
import android.provider.Settings
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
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
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalLifecycleOwner
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import com.catclaw.music.kt.R
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.liquidGlass
import java.io.File

/** 文件/文件夹选择器里的一行；本地和远端共用同一个模型。 */
data class FileBrowserEntry(
    val name: String,
    val path: String,
    val isDirectory: Boolean = true,
)

/** 真实路径文件系统的加载器：内部存储 / SD 卡都直接走 File。 */
object LocalFileBrowser {

    fun root(): String = Environment.getExternalStorageDirectory().absolutePath

    fun list(path: String): Result<List<FileBrowserEntry>> = runCatching {
        val dir = File(path)
        require(dir.isDirectory) { "目录不存在" }
        dir.listFiles()
            .orEmpty()
            .filter { it.isDirectory && !it.name.startsWith(".") }
            .sortedBy { it.name.lowercase() }
            .map { FileBrowserEntry(name = it.name, path = it.absolutePath) }
    }
}

/**
 * 全局唯一的文件管理器界面。
 *
 * 本地真实路径、WebDAV、以后的 SMB 都复用这一个组件：调用方只提供
 * 「当前目录 → 子目录列表」的加载函数，不再各写一套列表/返回/授权逻辑。
 * 面板使用 [liquidGlass]，和播放器/设置里的玻璃材质一致。
 */
@Composable
fun FileBrowserDialog(
    title: String,
    initialPath: String,
    rootPath: String,
    requireAllFilesAccess: Boolean,
    load: suspend (String) -> Result<List<FileBrowserEntry>>,
    onDismiss: () -> Unit,
    onPick: (String) -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)
    val context = LocalContext.current
    val lifecycleOwner = LocalLifecycleOwner.current

    var allFilesGranted by remember {
        mutableStateOf(!requireAllFilesAccess || Environment.isExternalStorageManager())
    }
    var currentPath by remember { mutableStateOf(initialPath.ifBlank { rootPath }) }
    var entries by remember { mutableStateOf<List<FileBrowserEntry>>(emptyList()) }
    var loading by remember { mutableStateOf(requireAllFilesAccess && !allFilesGranted) }
    var error by remember { mutableStateOf<String?>(null) }

    DisposableEffect(lifecycleOwner, requireAllFilesAccess) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) {
                allFilesGranted = !requireAllFilesAccess || Environment.isExternalStorageManager()
            }
        }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }

    LaunchedEffect(currentPath, allFilesGranted) {
        if (requireAllFilesAccess && !allFilesGranted) {
            loading = false
            return@LaunchedEffect
        }
        loading = true
        error = null
        load(currentPath)
            .onSuccess { entries = it }
            .onFailure { error = it.message ?: it.javaClass.simpleName }
        loading = false
    }

    val canGoUp = currentPath.trimEnd('/') != rootPath.trimEnd('/') && currentPath != "/"

    Dialog(onDismissRequest = onDismiss) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .heightIn(max = 580.dp)
                .clip(RoundedCornerShape(26.dp))
                // Dialog 是独立窗口，liquidGlass 采不到页面底；先铺一层主题底色保证可读，
                // 再叠液态玻璃的描边/高光，观感仍是玻璃而不是一块纯灰。
                .background(Color(palette.backgroundStops.last().argb).copy(alpha = 0.68f))
                .liquidGlass(palette = palette, corner = 26)
                // Dialog 无法真采样页面背景，补一层斜向高光，避免看起来只是灰色实心块。
                .background(
                    Brush.linearGradient(
                        0f to Color.White.copy(alpha = 0.10f),
                        0.38f to Color.Transparent,
                        0.72f to Color.White.copy(alpha = 0.025f),
                        1f to Color.Transparent,
                    ),
                )
                .padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Text(title, fontSize = 18.sp, fontWeight = FontWeight.Bold, color = primary)
            Text(currentPath.ifBlank { rootPath }, fontSize = 11.sp, color = secondary, maxLines = 2, overflow = TextOverflow.Ellipsis)

            if (requireAllFilesAccess && !allFilesGranted) {
                Text(stringResource(R.string.folder_picker_need_permission), fontSize = 12.sp, color = secondary)
                BrowserButton(
                    label = stringResource(R.string.folder_picker_grant),
                    filled = true,
                    onClick = {
                        val intent = Intent(Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION).apply {
                            data = Uri.parse("package:${context.packageName}")
                        }
                        runCatching { context.startActivity(intent) }
                    },
                )
            } else {
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clickable(enabled = canGoUp) {
                            currentPath = File(currentPath).parentFile?.absolutePath ?: rootPath
                        }
                        .padding(horizontal = 8.dp, vertical = 7.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    Text("↑", fontSize = 16.sp, color = if (canGoUp) primary else secondary.copy(alpha = 0.4f))
                    Text(
                        stringResource(R.string.folder_picker_up),
                        fontSize = 13.sp,
                        color = if (canGoUp) primary else secondary.copy(alpha = 0.4f),
                    )
                }

                Box(modifier = Modifier.fillMaxWidth().heightIn(min = 120.dp, max = 330.dp)) {
                    when {
                        loading -> Text("…", fontSize = 13.sp, color = secondary)
                        error != null -> Text(
                            text = stringResource(R.string.folder_picker_load_failed) + ": " + error,
                            fontSize = 11.sp,
                            color = Color(0xFFFF9C9C),
                        )
                        entries.isEmpty() -> Text(
                            stringResource(R.string.folder_picker_empty),
                            fontSize = 12.sp,
                            color = secondary,
                        )
                        else -> LazyColumn {
                            items(entries, key = { it.path }) { entry ->
                                Row(
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .clickable { currentPath = entry.path }
                                        .padding(horizontal = 8.dp, vertical = 9.dp),
                                    verticalAlignment = Alignment.CenterVertically,
                                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                                ) {
                                    Icon(
                                        painter = painterResource(R.drawable.ic_nav_folder),
                                        contentDescription = null,
                                        tint = secondary,
                                        modifier = Modifier.size(17.dp),
                                    )
                                    Text(entry.name, fontSize = 13.sp, color = primary, modifier = Modifier.weight(1f))
                                    Text("›", fontSize = 15.sp, color = secondary.copy(alpha = 0.6f))
                                }
                            }
                        }
                    }
                }

                Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    BrowserButton(
                        label = stringResource(R.string.folder_picker_cancel),
                        filled = false,
                        onClick = onDismiss,
                    )
                    BrowserButton(
                        label = stringResource(R.string.folder_picker_pick),
                        filled = true,
                        onClick = { onPick(currentPath) },
                    )
                }
            }
        }
    }
}

@Composable
private fun BrowserButton(label: String, filled: Boolean, onClick: () -> Unit) {
    val palette = LocalCatClawPalette.current
    val shape = RoundedCornerShape(14.dp)
    Text(
        text = label,
        fontSize = 13.sp,
        fontWeight = FontWeight.SemiBold,
        color = if (filled) Color.White else Color(palette.textSecondary),
        modifier = Modifier
            .height(40.dp)
            .background(if (filled) Color(palette.primary) else Color.White.copy(alpha = 0.07f), shape)
            .clickable(onClick = onClick)
            .padding(horizontal = 16.dp, vertical = 11.dp),
    )
}
