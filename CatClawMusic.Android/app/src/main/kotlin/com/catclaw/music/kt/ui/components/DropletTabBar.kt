package com.catclaw.music.kt.ui.components

import android.graphics.BlurMaskFilter
import androidx.annotation.DrawableRes
import androidx.annotation.StringRes
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.scale
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.asAndroidPath
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.clipPath
import androidx.compose.ui.graphics.drawscope.drawIntoCanvas
import androidx.compose.ui.graphics.nativeCanvas
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.catclaw.music.kt.ui.theme.LocalCatClawPalette
import com.catclaw.music.kt.ui.theme.isLightPalette
import kotlin.math.abs
import kotlin.math.exp
import kotlin.math.floor
import kotlin.math.min
import kotlin.math.sqrt

/** 底栏一格：只要图标与文字资源，页面序号由调用方的顺序决定。 */
data class DropletTab(
    @StringRes val labelRes: Int,
    @DrawableRes val iconRes: Int,
)

/**
 * 「方形水滴」底栏。
 *
 * 选中态不再是一块写死的圆角矩形，而是一条**参数化闭合路径**：
 * 圆角矩形 ⇄ 椭圆 ⇄ 水滴拖尾 三态连续插值，逐帧按速度形变。
 *
 * 行为（与设计稿一致）：
 * 1. 点击的一瞬间，页面与图标选中态立刻变，水滴先按住 90ms（先切页面）；
 * 2. 随后弹簧追过去：身体横向收窄、四角变圆、尾巴按速度变长；
 * 3. 落位时尾巴收回、身体撑回方形水滴，带一点点过冲。
 *
 * 位置来源是 [pagePosition]（Pager 的连续页位置）：手指拖动时水滴跟着内容走，
 * 程序切页时它自己追——两种情况都不会和页面失步。
 */
@Composable
fun DropletTabBar(
    tabs: List<DropletTab>,
    selectedIndex: Int,
    pagePosition: () -> Float,
    isDragging: () -> Boolean,
    onSelect: (Int) -> Unit,
    modifier: Modifier = Modifier,
) {
    val palette = LocalCatClawPalette.current
    val density = LocalDensity.current
    val light = isLightPalette(palette)

    val pxPerDp = density.density
    val restTailPx = remember(density) { with(density) { RestTail.toPx() } }
    val tailRefPx = remember(density) { with(density) { TailRef.toPx() } }
    val maxTailPx = remember(density) { with(density) { MaxTail.toPx() } }
    // 指示器与 tab 用同一套满宽网格：末端不再留下 4dp 的玻璃内边距
    val padPx = remember(density) { with(density) { 0.dp.toPx() } }

    val motion = remember { DropletMotion() }
    val path = remember { Path() }
    val glowPaint = remember(density) {
        android.graphics.Paint().apply {
            isAntiAlias = true
            maskFilter = BlurMaskFilter(with(density) { 9.dp.toPx() }, BlurMaskFilter.Blur.NORMAL)
        }
    }

    var widthPx by remember { mutableFloatStateOf(0f) }
    var running by remember { mutableStateOf(false) }
    // 逐帧 tick：motion 是普通字段，DrawScope 不会因为 withFrameNanos 自动失效，
    // 靠这个 state 每帧把 Canvas 打脏（只写 int，开销极小）
    var frameTick by remember { mutableIntStateOf(0) }
    var tapMode by remember { mutableStateOf(false) }
    val latestSelected = rememberUpdatedState(selectedIndex)

    // Pager 的「连续位置 / 是否在滑」包成 derivedStateOf：
    // 组合里读 scrolling 只在开始/结束滑动时重组一次，位置交给物理循环逐帧读最新值。
    val pageLambda = rememberUpdatedState(pagePosition)
    val dragLambda = rememberUpdatedState(isDragging)
    val pageNow = remember { derivedStateOf { pageLambda.value() } }
    val scrollNow = remember { derivedStateOf { dragLambda.value() } }
    val scrolling by scrollNow

    fun centerOf(index: Int, width: Float): Float {
        val cell = (width - padPx * 2f) / tabs.size
        return padPx + cell * (index + 0.5f)
    }

    fun pageTarget(width: Float): Float {
        val p = pageNow.value.coerceIn(0f, (tabs.size - 1).toFloat())
        val i0 = floor(p).toInt().coerceIn(0, tabs.size - 1)
        val i1 = min(i0 + 1, tabs.size - 1)
        val f = (p - i0).coerceIn(0f, 1f)
        return centerOf(i0, width) + (centerOf(i1, width) - centerOf(i0, width)) * f
    }

    // 首帧 / 重新进场：水滴直接落在当前 tab，不从别处飞过来
    LaunchedEffect(widthPx) {
        if (widthPx > 0f && !motion.ready) {
            motion.seed(centerOf(selectedIndex, widthPx), restTailPx)
        }
    }

    // 一开始滑动就把物理循环叫醒；停下且弹簧落稳后再让它睡回去，避免常驻 120Hz
    LaunchedEffect(scrolling, widthPx) {
        if (scrolling && widthPx > 0f && !running) running = true
    }

    LaunchedEffect(running, widthPx) {
        if (!running || widthPx <= 0f) return@LaunchedEffect
        var last = 0L
        while (true) {
            val keepGoing = withFrameNanos { now ->
                if (last == 0L) last = now
                var dt = (now - last) / 1_000_000_000f
                last = now
                if (dt <= 0f || dt > 0.05f) dt = 1f / 120f

                val dragging = !tapMode && scrollNow.value
                val target = if (tapMode) {
                    centerOf(latestSelected.value, widthPx)
                } else {
                    pageTarget(widthPx)
                }
                motion.step(dt, target, dragging, restTailPx, maxTailPx, pxPerDp)
                frameTick++
                if (tapMode && motion.settled) tapMode = false
                !motion.settled
            }
            if (!keepGoing) break
        }
        running = false
    }

    Box(
        modifier = modifier.onSizeChanged { widthPx = it.width.toFloat() },
    ) {
        Canvas(Modifier.fillMaxSize()) {
            // 订阅逐帧 tick，物理循环每跑一帧这里就重画一次
            @Suppress("UNUSED_EXPRESSION")
            frameTick
            if (!motion.ready || size.width <= 0f) return@Canvas

            val w = size.width
            val h = size.height
            val cell = (w - padPx * 2f) / tabs.size
            // 比格子略大：多出的部分被栏的圆角裁掉，端部自然和栏的描边完全重合
            val over = 3.dp.toPx()
            val indH = h + over * 2f
            val indW = cell + over * 2f
            val cy = h / 2f

            val speedDp = abs(motion.vx) / pxPerDp
            val sp = min(1f, sqrt(speedDp / 800f))

            val a = indW / 2f * (1f - 0.19f * sp)
            val b = indH / 2f * (1f - 0.06f * sp)
            val sharp = 0.5f + 0.5f * sp
            val e = 0.85f * sp

            // 圆角必须和导航栏一致（30dp），两端才和栏的端部重合；比它大就会在拐角处漏出月牙
            // DSH Go dock_pill 的规则：端部半径 = 高 / 2，天然是胶囊
            val baseRadius = indH / 2f
            val rL = baseRadius - 13.5.dp.toPx() * min(1f, motion.tailL / tailRefPx)
            val rR = baseRadius - 13.5.dp.toPx() * min(1f, motion.tailR / tailRefPx)

            // 贴住栏两端时收尾巴，别戳出玻璃
            val roomL = motion.x - a - 1f
            val roomR = w - (motion.x + a) - 1f
            val tL = min(motion.tailL, (roomL - 3.dp.toPx()).coerceAtLeast(0f))
            val tR = min(motion.tailR, (roomR - 3.dp.toPx()).coerceAtLeast(0f))

            buildDropletPath(
                path = path,
                cx = motion.x,
                cy = cy,
                a = a,
                b = b,
                rTL = rL, rTR = rR, rBR = rR, rBL = rL,
                tailL = tL,
                tailR = tR,
                sharp = sharp,
                e = e,
                pxPerDp = pxPerDp,
            )

            val ink = Color(palette.textPrimary)
            // 液态玻璃：半透明主体 + 镜面高光 + 渐隐亮边。
            // 注意不能在这层里嵌 liquidGlass —— 底栏本身是 backdrop 消费者，自采样会闪退。
            val fillColors = if (light) {
                listOf(ink.copy(alpha = 0.13f), ink.copy(alpha = 0.08f), ink.copy(alpha = 0.05f))
            } else {
                listOf(
                    Color(0xFFF7FAFF).copy(alpha = 0.34f),
                    Color(0xFFDCE7FF).copy(alpha = 0.20f),
                    Color(0xFFBFD2FA).copy(alpha = 0.11f),
                )
            }
            val edgeColors = if (light) {
                listOf(ink.copy(alpha = 0.22f), ink.copy(alpha = 0.04f))
            } else {
                listOf(Color(0xFFFFFFFF).copy(alpha = 0.74f), Color(0xFFFFFFFF).copy(alpha = 0.06f))
            }

            if (!light) {
                glowPaint.color = Color(0xFFB9CEFF).copy(alpha = 0.20f).toArgb()
                drawIntoCanvas { canvas ->
                    canvas.nativeCanvas.drawPath(path.asAndroidPath(), glowPaint)
                }
            }

            drawPath(
                path = path,
                brush = Brush.verticalGradient(fillColors, startY = cy - b, endY = cy + b),
            )

            // 顶部偏左的镜面光斑：玻璃的「液态」感主要靠这一层
            clipPath(path) {
                drawCircle(
                    brush = Brush.radialGradient(
                        colors = listOf(
                            Color.White.copy(alpha = if (light) 0.55f else 0.20f),
                            Color.Transparent,
                        ),
                        center = Offset(motion.x - a * 0.30f, cy - b * 0.62f),
                        radius = a * 1.15f,
                    ),
                    radius = a * 1.15f,
                    center = Offset(motion.x - a * 0.30f, cy - b * 0.62f),
                )
            }

            drawPath(
                path = path,
                brush = Brush.verticalGradient(edgeColors, startY = cy - b, endY = cy + b),
                style = Stroke(width = 1.dp.toPx(), join = StrokeJoin.Round),
            )
        }

        Row(
            modifier = Modifier
                .fillMaxSize(),
        ) {
            tabs.forEachIndexed { index, tab ->
                DropletTabCell(
                    tab = tab,
                    selected = index == selectedIndex,
                    modifier = Modifier
                        .weight(1f)
                        .fillMaxSize(),
                    onClick = {
                        if (index != selectedIndex) {
                            tapMode = true
                            motion.hold = HoldBeforeLaunch
                            if (!running) running = true
                            onSelect(index)
                        }
                    },
                )
            }
        }
    }
}

@Composable
private fun DropletTabCell(
    tab: DropletTab,
    selected: Boolean,
    modifier: Modifier = Modifier,
    onClick: () -> Unit,
) {
    val palette = LocalCatClawPalette.current
    val active = Color(palette.textPrimary)
    val color by animateColorAsState(
        targetValue = if (selected) active else active.copy(alpha = 0.58f),
        animationSpec = tween(220),
        label = "dropletTabColor",
    )
    val iconScale by animateFloatAsState(
        targetValue = if (selected) 1.16f else 1f,
        animationSpec = spring(dampingRatio = 0.42f, stiffness = 620f),
        label = "dropletTabIcon",
    )

    Box(
        modifier = modifier
            .clip(RoundedCornerShape(18.dp))
            .selectable(selected = selected, onClick = onClick, role = Role.Tab),
        contentAlignment = Alignment.Center,
    ) {
        Column(
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(4.dp),
        ) {
            Icon(
                painter = painterResource(tab.iconRes),
                contentDescription = null,
                tint = color,
                modifier = Modifier
                    .size(24.dp)
                    .scale(iconScale),
            )
            Text(
                text = stringResource(tab.labelRes),
                fontSize = 10.sp,
                color = color,
                maxLines = 1,
            )
        }
    }
}

/* ══════════════════════════════════════════════════════════════════
   物理：弹簧 + 双侧阻尼尾巴
   ══════════════════════════════════════════════════════════════════ */

private const val SpringK = 145f      // 刚度（px/s²）
private const val SpringC = 17.4f     // 阻尼 ≈ ζ0.72，落位带一点回弹
private const val HoldBeforeLaunch = 0.09f
private val RestTail = 0.dp
private val MaxTail = 24.dp
private val TailRef = 13.dp

private class DropletMotion {
    var x by mutableFloatStateOf(Float.NaN)
    var vx = 0f
    var tailL by mutableFloatStateOf(0f)
    var tailR by mutableFloatStateOf(0f)
    var hold = 0f
    var settled = false

    private var lastTarget = Float.NaN
    private var restDir = -1

    val ready: Boolean get() = !x.isNaN()

    fun seed(at: Float, restTail: Float) {
        x = at
        vx = 0f
        tailL = restTail
        tailR = 0f
        hold = 0f
        lastTarget = at
        settled = true
    }

    fun step(dt: Float, target: Float, dragging: Boolean, restTail: Float, maxTail: Float, pxPerDp: Float) {
        if (x.isNaN()) {
            seed(target, restTail)
            return
        }

        // 目标变了 → 静态尾巴停在新方向的来向（落点反侧）
        if (abs(target - lastTarget) > 0.5f) {
            restDir = if (target > x) -1 else 1
            lastTarget = target
        }

        if (hold > 0f) {
            hold -= dt
            vx = 0f
        } else if (dragging) {
            vx = if (dt > 0f) ((target - x) / dt).coerceIn(-9000f, 9000f) else 0f
            x = target
        } else {
            val n = 4
            val h = dt / n
            repeat(n) {
                val accel = -SpringK * (x - target) - SpringC * vx
                vx += accel * h
                x += vx * h
            }
        }

        // 尾巴：速度越快越长；两侧各自阻尼，换向时不跳
        val speedDp = abs(vx) / pxPerDp
        val sp = min(1f, sqrt(speedDp / 800f))
        val base = restTail + (maxTail - restTail) * sp
        var targetL = 0f
        var targetR = 0f
        if (sp > 0.04f) {
            if (vx > 0f) targetL = base else targetR = base
        } else if (restDir < 0) {
            targetL = restTail
        } else {
            targetR = restTail
        }
        val k = 1f - exp(-dt * 20f)
        tailL += (targetL - tailL) * k
        tailR += (targetR - tailR) * k

        settled = hold <= 0f && !dragging && abs(vx) < 1.5f && abs(target - x) < 0.35f
        if (settled) {
            x = target
            vx = 0f
        }
    }
}

/* ══════════════════════════════════════════════════════════════════
   路径：5 段三次贝塞尔闭合，四个边中点做锚点
   锚点 T(0,-b) R(a,0) B(0,b) L(-a,0)；每个象限一组控制点；
   e=0 是圆角矩形，e=1 是椭圆；尾巴把 T/L 或 R 往两侧拉开。
   ══════════════════════════════════════════════════════════════════ */

private const val K = 0.4477f
private const val K2 = 0.5523f

private fun mix(rect: Float, ellipse: Float, e: Float): Float = rect + (ellipse - rect) * e

private fun buildDropletPath(
    path: Path,
    cx: Float,
    cy: Float,
    a: Float,
    b: Float,
    rTL: Float,
    rTR: Float,
    rBR: Float,
    rBL: Float,
    tailL: Float,
    tailR: Float,
    sharp: Float,
    e: Float,
    pxPerDp: Float,
) {
    var rX = a
    var lX = -a

    var tr1x = mix(a - K * rTR, a * K2, e)
    var tr1y = -b
    var tr2x = a
    var tr2y = mix(-b + K2 * rTR, -b * K2, e)

    var br1x = a
    var br1y = mix(b - K2 * rBR, b * K2, e)
    var br2x = mix(a - K * rBR, a * K2, e)
    var br2y = b

    var bl1x = mix(-a + K * rBL, -a * K2, e)
    var bl1y = b
    var bl2x = -a
    var bl2y = mix(b - K2 * rBL, b * K2, e)

    var tl1x = -a
    var tl1y = mix(-b + K2 * rTL, -b * K2, e)
    var tl2x = mix(-a + K * rTL, -a * K2, e)
    var tl2y = -b

    if (tailL > 0.4f) {
        val t01 = min(1f, tailL / (22f * pxPerDp))
        val dy = 0.5523f + (0.50f - 0.5523f) * t01 * sharp
        val dx = 0.18f + 0.12f * t01

        lX = -a - tailL
        // B→L：C1 靠 B、C2 靠尾尖；L→T：C1 靠尾尖、C2 靠 T
        bl1x = -a + K * rBL - tailL * 0.35f
        bl2x = lX + tailL * dx
        bl2y = b * dy
        tl1x = lX + tailL * dx
        tl1y = -b * dy
        tl2x = -a + K * rTL + tailL * 0.35f
    }
    if (tailR > 0.4f) {
        val t01 = min(1f, tailR / (22f * pxPerDp))
        val dy = 0.5523f + (0.50f - 0.5523f) * t01 * sharp
        val dx = 0.18f + 0.12f * t01

        rX = a + tailR
        // T→R：C1 靠 T、C2 靠尾尖；R→B：C1 靠尾尖、C2 靠 B
        // （24-01 这四处曾经左右装反，右侧尾巴会往回勾成多边形）
        tr1x = a - K * rTR - tailR * 0.35f
        tr2x = rX - tailR * dx
        tr2y = -b * dy
        br1x = rX - tailR * dx
        br1y = b * dy
        br2x = a - K * rBR + tailR * 0.35f
    }

    path.reset()
    path.moveTo(cx, cy - b)
    path.cubicTo(cx + tr1x, cy + tr1y, cx + tr2x, cy + tr2y, cx + rX, cy)
    path.cubicTo(cx + br1x, cy + br1y, cx + br2x, cy + br2y, cx, cy + b)
    path.cubicTo(cx + bl1x, cy + bl1y, cx + bl2x, cy + bl2y, cx + lX, cy)
    path.cubicTo(cx + tl1x, cy + tl1y, cx + tl2x, cy + tl2y, cx, cy - b)
    path.close()
}




























