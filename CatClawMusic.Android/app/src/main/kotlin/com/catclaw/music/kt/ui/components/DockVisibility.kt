package com.catclaw.music.kt.ui.components

import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.staticCompositionLocalOf

/**
 * 底部 dock（导航栏 + 迷你播放器）在当前页面上的显隐策略。
 *
 * 2026-12 用户规则：
 * - 所有二级页面：**导航栏 + 迷你播放器都隐藏**（[Hidden]）
 * - 歌单二级页（歌单详情）与 AI 对话框：只保留迷你播放器（[MiniOnly]），并预留好底部空间
 * - 页签主页 / playing 之前的普通页：两条都显示（[Full]）
 */
enum class DockVisibility { Full, MiniOnly, Hidden }

/**
 * 当前页签是否真的在前台。
 *
 * Pager 会预组装相邻页（`beyondViewportPageCount = 1`），页面里的栈即使没显示也可能保留着
 * `openId/detail/songId` 状态；如果二级页直接注册显隐，会把别的页签的底栏也误隐藏。
 * 外壳按 `settledPage` 注入这个值，页面只在「自己的页签在前台」时注册。
 */
val LocalTabActive = staticCompositionLocalOf { true }

object CatClawDockState {
    private val entries = mutableStateMapOf<Any, DockVisibility>()

    /** 取优先级最高的一条：Hidden > MiniOnly > Full */
    val visibility: DockVisibility by derivedStateOf {
        when {
            entries.values.any { it == DockVisibility.Hidden } -> DockVisibility.Hidden
            entries.values.any { it == DockVisibility.MiniOnly } -> DockVisibility.MiniOnly
            else -> DockVisibility.Full
        }
    }

    internal fun register(owner: Any, visibility: DockVisibility) {
        entries[owner] = visibility
    }

    internal fun unregister(owner: Any) {
        entries.remove(owner)
    }
}

/**
 * 二级页统一声明 dock 显隐，新页面只要在打开整页层的地方调一行：
 * ```
 * DockVisibilityScope(DockVisibility.Hidden, active = tabActive && songDetailId != null)
 * ```
 * 作用域销毁/`active=false` 时自动撤销，不需要手动配对。
 */
@Composable
fun DockVisibilityScope(
    visibility: DockVisibility,
    active: Boolean = true,
) {
    val owner = remember { Any() }
    DisposableEffect(active, visibility) {
        if (active) CatClawDockState.register(owner, visibility) else CatClawDockState.unregister(owner)
        onDispose { CatClawDockState.unregister(owner) }
    }
}
