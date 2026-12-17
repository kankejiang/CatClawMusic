package com.catclaw.music.kt.ui.components

import android.content.Intent
import android.net.Uri
import android.os.Environment
import android.provider.Settings
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.fadeIn
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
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
import androidx.compose.ui.window.DialogProperties
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import com.catclaw.music.kt.R
import com.catclaw.music.kt.data.permission.StorageAccess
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
 * 本地/WebDAV 通用的文件管理器弹层。
 *
 * 外观复用歌曲菜单 / 队列的底部玻璃弹层：遮罩 + 抓手 + 标题/关闭 + liquidGlass 面板，
 * 不再为每个入口各写一套列表与弹框。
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
    val context = LocalContext.current
    val lifecycleOwner = LocalLifecycleOwner.current
    val allFilesUnsupported = requireAllFilesAccess && !StorageAccess.canUseAllFilesAccess()
    var allFilesGranted by remember {
        mutableStateOf(!requireAllFilesAccess || StorageAccess.hasAllFilesAccess())
    }
    var currentPath by remember { mutableStateOf(initialPath.ifBlank { rootPath }) }
    var entries by remember { mutableStateOf<List<FileBrowserEntry>>(emptyList()) }
    var loading by remember { mutableStateOf(requireAllFilesAccess && !allFilesGranted && !allFilesUnsupported) }
    var error by remember { mutableStateOf<String?>(null) }

    DisposableEffect(lifecycleOwner, requireAllFilesAccess) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) {
                allFilesGranted = !requireAllFilesAccess || StorageAccess.hasAllFilesAccess()
            }
        }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }

    LaunchedEffect(currentPath, allFilesGranted) {
        if (allFilesUnsupported || (requireAllFilesAccess && !allFilesGranted)) {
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

    val permissionContent: (@Composable () -> Unit)? = when {
        allFilesUnsupported -> {
            {
                Column(
                    modifier = Modifier.padding(horizontal = 20.dp, vertical = 8.dp),
                    verticalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    Text(
                        text = stringResource(R.string.folder_picker_android10_unavailable),
                        fontSize = 13.sp,
                        color = Color(LocalCatClawPalette.current.textSecondary),
                    )
                    BrowserButton(
                        label = stringResource(R.string.folder_picker_cancel),
                        filled = false,
                        onClick = onDismiss,
                    )
                }
            }
        }
        requireAllFilesAccess && !allFilesGranted -> {
            {
                Column(
                    modifier = Modifier.padding(horizontal = 20.dp, vertical = 8.dp),
                    verticalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    Text(
                        text = stringResource(R.string.folder_picker_need_permission),
                        fontSize = 12.sp,
                        color = Color(LocalCatClawPalette.current.textSecondary),
                    )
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
                }
            }
        }
        else -> null
    }

    FileBrowserSheet(
        title = title,
        path = currentPath,
        entries = entries,
        loading = loading,
        error = error,
        canGoUp = currentPath.trimEnd('/') != rootPath.trimEnd('/') && currentPath != "/",
        permissionContent = permissionContent,
        onUp = { currentPath = File(currentPath).parentFile?.absolutePath ?: rootPath },
        onEnter = { currentPath = it.path },
        onPick = { onPick(currentPath) },
        onDismiss = onDismiss,
    )
}

/**
 * 文件浏览器的纯展示层。
 *
 * 远端连接配置等已经有自己数据状态的页面直接调用它，避免再维护第二套弹层 UI。
 */
@Composable
fun FileBrowserSheet(
    title: String,
    path: String,
    entries: List<FileBrowserEntry>,
    loading: Boolean,
    error: String?,
    canGoUp: Boolean,
    onUp: () -> Unit,
    onEnter: (FileBrowserEntry) -> Unit,
    onPick: () -> Unit,
    onDismiss: () -> Unit,
    pickEnabled: Boolean = true,
    permissionContent: (@Composable () -> Unit)? = null,
) {
    val palette = LocalCatClawPalette.current
    val primary = Color(palette.textPrimary)
    val secondary = Color(palette.textSecondary)

    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false),
    ) {
        var entered by remember { mutableStateOf(false) }
        LaunchedEffect(Unit) { entered = true }

        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(Color.Black.copy(alpha = 0.42f))
                .clickable(onClick = onDismiss),
        ) {
            AnimatedVisibility(
                visible = entered,
                enter = slideInVertically(tween(180)) { it / 4 } + fadeIn(tween(140)),
                modifier = Modifier.align(Alignment.BottomCenter),
            ) {
                BoxWithConstraints(Modifier.fillMaxSize()) {
                    val panelCap = maxHeight - 20.dp
                    Column(
                        modifier = Modifier
                            .fillMaxWidth()
                            .align(Alignment.BottomCenter)
                            .navigationBarsPadding()
                            .padding(horizontal = 10.dp, vertical = 12.dp)
                            .heightIn(max = panelCap)
                            .clip(RoundedCornerShape(28.dp))
                            .background(Color(palette.backgroundStops.last().argb).copy(alpha = 0.92f))
                            .liquidGlass(palette = palette, corner = 28)
                            .background(
                                Brush.linearGradient(
                                    0f to Color.White.copy(alpha = 0.10f),
                                    0.38f to Color.Transparent,
                                    0.72f to Color.White.copy(alpha = 0.025f),
                                    1f to Color.Transparent,
                                ),
                            )
                            .padding(top = 8.dp, bottom = 8.dp),
                        horizontalAlignment = Alignment.CenterHorizontally,
                    ) {
                        PanelGrabber()
                        BrowserHeader(title = title, path = path, primary = primary, secondary = secondary, onClose = onDismiss)

                        if (permissionContent != null) {
                            permissionContent()
                        } else {
                            Row(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .clickable(enabled = canGoUp, onClick = onUp)
                                    .padding(horizontal = 20.dp, vertical = 7.dp),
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

                            Box(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .weight(1f, fill = false)
                                    .heightIn(min = 100.dp, max = 360.dp),
                            ) {
                                when {
                                    loading -> Text("…", fontSize = 13.sp, color = secondary)
                                    error != null -> Text(
                                        text = stringResource(R.string.folder_picker_load_failed) + ": " + error,
                                        fontSize = 11.sp,
                                        color = Color(0xFFFF9C9C),
                                        modifier = Modifier.padding(horizontal = 20.dp),
                                    )
                                    entries.isEmpty() -> Text(
                                        stringResource(R.string.folder_picker_empty),
                                        fontSize = 12.sp,
                                        color = secondary,
                                        modifier = Modifier.padding(horizontal = 20.dp),
                                    )
                                    else -> LazyColumn {
                                        items(entries, key = { it.path }) { entry ->
                                            Row(
                                                modifier = Modifier
                                                    .fillMaxWidth()
                                                    .clickable { onEnter(entry) }
                                                    .padding(horizontal = 16.dp, vertical = 10.dp),
                                                verticalAlignment = Alignment.CenterVertically,
                                                horizontalArrangement = Arrangement.spacedBy(10.dp),
                                            ) {
                                                Icon(
                                                    painter = painterResource(R.drawable.ic_nav_folder),
                                                    contentDescription = null,
                                                    tint = secondary,
                                                    modifier = Modifier.size(18.dp),
                                                )
                                                Text(entry.name, fontSize = 14.sp, color = primary, modifier = Modifier.weight(1f))
                                                Text("›", fontSize = 16.sp, color = secondary.copy(alpha = 0.6f))
                                            }
                                        }
                                    }
                                }
                            }

                            Row(
                                modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp),
                                horizontalArrangement = Arrangement.spacedBy(10.dp),
                            ) {
                                BrowserButton(
                                    label = stringResource(R.string.folder_picker_cancel),
                                    filled = false,
                                    onClick = onDismiss,
                                    modifier = Modifier.weight(1f),
                                )
                                BrowserButton(
                                    label = stringResource(R.string.folder_picker_pick),
                                    filled = true,
                                    enabled = pickEnabled,
                                    onClick = onPick,
                                    modifier = Modifier.weight(1f),
                                )
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun PanelGrabber() {
    Box(
        modifier = Modifier
            .padding(bottom = 8.dp)
            .size(width = 34.dp, height = 4.dp)
            .clip(RoundedCornerShape(4.dp))
            .background(Color.White.copy(alpha = 0.28f)),
    )
}

@Composable
private fun BrowserHeader(
    title: String,
    path: String,
    primary: Color,
    secondary: Color,
    onClose: () -> Unit,
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 16.dp, vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Text(title, fontSize = 19.sp, fontWeight = FontWeight.Bold, color = primary)
            Text(
                text = path.ifBlank { "/" },
                fontSize = 11.sp,
                color = secondary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.padding(top = 2.dp),
            )
        }
        Text(
            text = "✕",
            fontSize = 18.sp,
            color = secondary,
            modifier = Modifier
                .clickable(onClick = onClose)
                .padding(8.dp),
        )
    }
}

@Composable
private fun BrowserButton(
    label: String,
    filled: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
) {
    val palette = LocalCatClawPalette.current
    val shape = RoundedCornerShape(14.dp)
    Text(
        text = label,
        fontSize = 13.sp,
        fontWeight = FontWeight.SemiBold,
        color = if (enabled) {
            if (filled) Color.White else Color(palette.textSecondary)
        } else {
            Color(palette.textSecondary).copy(alpha = 0.45f)
        },
        modifier = modifier
            .height(42.dp)
            .clip(shape)
            .background(
                if (filled && enabled) Color(palette.primary) else Color.White.copy(alpha = 0.08f),
            )
            .clickable(enabled = enabled, onClick = onClick)
            .padding(horizontal = 16.dp, vertical = 12.dp),
    )
}
