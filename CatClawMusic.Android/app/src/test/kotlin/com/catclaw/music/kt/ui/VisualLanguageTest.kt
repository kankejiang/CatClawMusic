package com.catclaw.music.kt.ui

import java.io.File
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * 视觉语言的静态闸门：全 app 页面美化完之后**不许漂回去**。
 *
 * 这些断言全部来自本轮真实修掉的缺陷，不是凭空立的规矩：
 * 1. 页面里不该再有 stock Material 按钮/输入框——它们自带一套 M3 颜色，跟玻璃卡完全不是一路；
 * 2. 半透明渐变上写 `Color.White` 的字/图标，在浅色主题下会落到浅底直接看不见（设置页 Hero 就是这么翻车的）；
 * 3. 页面颜色必须走 `LocalCatClawPalette`，不能拿 `MaterialTheme.colorScheme`——后者在钉成深色的页面上是环境色，会串味；
 * 4. 聊天覆盖层的让栏规则：只按 `chatMode` 上报会让别的 tab 永久没有底栏。
 */
class VisualLanguageTest {

    private val uiRoot by lazy {
        File("src/main/kotlin/com/catclaw/music/kt/ui").takeIf { it.isDirectory }
            ?: File("app/src/main/kotlin/com/catclaw/music/kt/ui").takeIf { it.isDirectory }
            ?: error("找不到 ui 源码目录（测试工作目录应为 :app 模块根）")
    }

    /** theme/ 是定义玻璃卡与共享零件的地方，不是页面，不参与扫描 */
    private val pages: List<File> by lazy {
        uiRoot.walkTopDown()
            .filter { it.extension == "kt" }
            .filter { !it.absolutePath.replace('\\', '/').contains("/theme/") }
            .toList()
            .also { assertTrue("只扫到 ${it.size} 个页面文件，八成路径错了", it.size >= 10) }
    }

    private fun File.bodyLines(): List<String> =
        readText().lines().filterNot {
            val t = it.trim()
            t.startsWith("//") || t.startsWith("*") || t.startsWith("/*")
        }

    /** 前置 `(?<![\w.])` 是为了放过自制的玻璃零件：`IconButton(` / `PillButton(` 都不该算成 stock Button( */
    private val stock = Regex(
        """(?<![\w.])(Button|OutlinedButton|TextButton|ElevatedButton|FilledTonalButton|""" +
            """OutlinedTextField|ExposedDropdownMenuBox|SegmentedButton)\s*\(""",
    )

    private val whiteForeground = Regex("""(color|tint)\s*=\s*Color\.White""")

    private fun stockHit(line: String): String? = stock.find(line)?.value?.trim()

    @Test
    fun `页面不再使用 stock Material 按钮与输入框`() {
        val hits = pages.flatMap { f ->
            f.bodyLines().mapIndexedNotNull { i, line ->
                val m = stockHit(line)
                if (m == null) null else "${f.name}:${i + 1} $m"
            }
        }
        assertTrue("这些控件自带一套 M3 配色，必须换成玻璃零件:\n$hits", hits.isEmpty())
    }

    @Test
    fun `半透明渐变上不许写死白色前景`() {
        val offenders = pages.filter { whiteForeground.containsMatchIn(it.readText()) }
            .filter { gradientBodies(it.readText()).any(::isTranslucent) }
            .map { it.name }
        assertTrue(
            "渐变是半透明的，浅色主题下会落到浅底上，白字/白图标等于隐形——前景要走 palette: $offenders",
            offenders.isEmpty(),
        )
    }

    /**
     * 品牌**实心**面（primary / primaryLight / primaryDark / accent）全都在中低对比区：
     * 真机像素量到白字压 primaryLight(#FFD9E7) 只有 **1.29:1**、压 primary(#FF8FB8) 只有 **2.13:1**。
     * 上面那条白字闸门只认「半透明渐变」，这类不透明品牌面正是它的盲区（本轮就是被它漏了 4 处）。
     * 规则：面上有字/图标时，surface 行之后 12 行代码内（注释不计）必须出现配这块面的
     * `inkOn(palette.X)`（或渐变用的 `inkOnGradient(`）；纯色块没有前景就不管（进度条那种）。
     */
    private fun solidFillInkMisses(text: String): List<Int> {
        val lines = text.lines()
        val surface = Regex("""background\(Color\(palette\.(primary|primaryLight|primaryDark|accent)\)\)""")
        return lines.mapIndexedNotNull { i, raw ->
            val m = surface.find(raw) ?: return@mapIndexedNotNull null
            val clean = { ls: List<String> ->
                ls.filterNot { val t = it.trim(); t.startsWith("//") || t.startsWith("*") }.joinToString(" ")
            }
            // 前景可能在面之前（modifier 挂在同一个 Text 的 modifier 参数上，如「新建歌单」那颗按钮），也可能在之后（Box 套 Text）
            val window = clean(lines.drop(maxOf(0, i - 8)).take(8)) + " " + clean(lines.drop(i + 1).take(12))
            if (!Regex("""(color|tint)\s*=\s*Color\(""").containsMatchIn(window)) return@mapIndexedNotNull null
            if ("inkOn(palette.${m.groupValues[1]})" in window || "inkOnGradient(" in window) null else i + 1
        }
    }

    @Test
    fun `品牌实心面上的前景走 inkOn`() {
        val offenders = pages.flatMap { f -> solidFillInkMisses(f.readText()).map { "${f.name}:$it" } }
        assertTrue("粉面压白字只有 1.29–2.13:1，字色请改 inkOn(palette.同一块面): $offenders", offenders.isEmpty())
    }

    /**
     * 强调色（薄荷绿 #7ED8C3）当文字色用，在浅色主题的卡面上真机量到 **1.29:1**
     * （音乐库「资料库 2」那个计数徽标）。要拿它标数字得先过 badgeTintOn 这类判据。
     */
    @Test
    fun `强调色当文字色必须先过可读性判据`() {
        val hits = pages.flatMap { f ->
            f.bodyLines().mapIndexedNotNull { i, line ->
                val t = line.trim()
                if (t.startsWith("//") || t.startsWith("*")) return@mapIndexedNotNull null
                if (Regex("""(color|tint)\s*=\s*Color\(palette\.accent\)""").containsMatchIn(t)) "${f.name}:${i + 1}" else null
            }
        }
        assertTrue("accent 直接当字色在浅色主题只有 1.29:1，请走 badgeTintOn(palette, palette.accent): $hits", hits.isEmpty())
    }

    @Test
    fun `探针 品牌面少字色必须被抓到而 inkOn 与纯色块不误报`() {
        val wrong = """
            .background(Color(palette.primaryLight))
            .border(1.dp, Color(palette.textPrimary).copy(alpha = 0.16f), shape),
            contentAlignment = Alignment.Center,
        ) {
            Text("春", color = Color(palette.textPrimary))
        }
        """
        assertTrue("primaryLight 面上用 textPrimary 没被抓到", solidFillInkMisses(wrong).isNotEmpty())
        val wrongPrimary = wrong.replace("primaryLight", "primary")
        assertTrue("primary 面上用 textPrimary 没被抓到（闸门要覆盖四种面，不止 primaryLight）", solidFillInkMisses(wrongPrimary).isNotEmpty())
        val right = wrong.replace("Text(\"春\", color = Color(palette.textPrimary))", "Text(\"春\", color = Color(inkOn(palette.primaryLight)))")
        assertTrue("inkOn 写法被误报", solidFillInkMisses(right).isEmpty())
        val noForeground = """
            Box(
                modifier = Modifier
                    .fillMaxWidth(fraction)
                    .background(Color(palette.primary)),
            )
        """
        assertTrue("没有前景的纯色块（进度条那种）被误报", solidFillInkMisses(noForeground).isEmpty())
    }

    /**
     * 值标签/状态文字想用主色，必须先过 `highlightOnGlassCard` / `highlightOnSelectedCard` / `badgeTintOn`
     * 这类判据：浅色主题的 primary 就是 #F56FA0，压在玻璃卡上真机量到 **2.28:1**
     * （通用设置「跟随系统」「500 MB」两行值标签就是这么写漏的）。
     * 唯一例外是装饰件：分组标题前那个 ✦——旁边就是同义文字，WCAG 不计装饰。
     */
    @Test
    fun `主色当字色必须先过可读性判据`() {
        val hits = pages.flatMap { f ->
            f.bodyLines().mapIndexedNotNull { i, line ->
                val t = line.trim()
                if ("✦" in t) return@mapIndexedNotNull null
                if (Regex("""color\s*=\s*Color\(palette\.(primary|primaryDark|primaryLight|accent)\)""").containsMatchIn(t)) {
                    "${f.name}:${i + 1}"
                } else null
            }
        }
        assertTrue("主色字色请改 highlightOnGlassCard(palette) / badgeTintOn(palette, …): $hits", hits.isEmpty())
    }

    @Test
    fun `页面颜色走 LocalCatClawPalette 而不是 colorScheme`() {
        val hits = pages.flatMap { f ->
            f.bodyLines().mapIndexedNotNull { i, line ->
                val idx = line.indexOf("MaterialTheme.colorScheme")
                if (idx < 0) null else "${f.name}:${i + 1}"
            }
        }
        assertTrue("环境色在钉深色的页面上会拿错方案: $hits", hits.isEmpty())
    }

    /** 紧跟 fillMaxSize 的 `background(backgroundStops…)` = 整页铺纯色；闸门和探针共用这份实现 */
    private fun flatPageHits(text: String): List<Int> {
        val lines = text.lines()
        return lines.mapIndexedNotNull { i, raw ->
            val t = raw.trim()
            if (t.startsWith("//") || t.startsWith("*")) return@mapIndexedNotNull null
            if ("background(" !in t || "backgroundStops" !in t) return@mapIndexedNotNull null
            if ("fillMaxSize()" !in lines.take(i).takeLast(3).joinToString(" ")) return@mapIndexedNotNull null
            i + 1
        }
    }

    /**
     * 整页不许用 `backgroundStops` 纯色铺底。主题底是「三层渐变 + 两层径向光晕 + 可替换的自定义背景图」，
     * 纯色铺满会把这三样全吞掉——本轮 ChatScreen 就是这么让自定义背景图失效的（已修）。
     * 对话框/底部面板这类局部表面用实色底是对的，所以只认紧跟 fillMaxSize 的写法。
     */
    /**
     * 每个页面文件都必须用到共享件之一。这是「所有页面同一套语言」唯一能被机器守住的形态：
     * 本轮把六类重复实现（卡面/胶囊/chip/返回方块/空状态/前景墨色）收进 `GlassParts` 之后，
     * 新页面只要不引用任何共享件就会被这条报下来。
     */
    @Test
    fun `每个页面都走共享件`() {
        val pageFiles = listOf(
            "CatClawRoot.kt", "chat/ChatScreen.kt", "player/MiniPlayer.kt",
            "screen/FullLyricsScreen.kt", "screen/LibraryScreen.kt", "screen/PlayingScreen.kt",
            "screen/PlaylistScreen.kt", "screen/QueueScreen.kt", "screen/RemoteSourcesScreen.kt",
            "screen/SearchScreen.kt", "screen/SettingsScreen.kt", "settings/AiSettingsScreen.kt", "settings/BackupRestoreScreen.kt", "settings/PermissionManagementScreen.kt", "settings/AboutScreen.kt", "settings/DiagnosticLogScreen.kt", "settings/LocalMusicSettingsScreen.kt", "download/DownloadsScreen.kt", "song/SongDetailScreen.kt", "equalizer/SoundEffectsScreen.kt", "player/SleepTimerDialog.kt", "stats/ListeningStatsScreen.kt",
        )
        val primitives = listOf(
            "glassCard(", "PillLabel(", "GlassChip(", "EmptyState(", "BackTile(",
            "inkOn(", "highlightOn", "catClawBackground(", "BarGlass(", "GlassTokens.",
            "artworkWash(", "artworkBackdrop(",
        )
        val missing = pageFiles.filter { rel ->
            val f = File(uiRoot, rel)
            check(f.isFile) { "页面文件不见了: $rel（改名了请同步这条清单）" }
            primitives.none { it in f.readText() }
        }
        assertTrue("这些页面没引用任何共享件，等于自成一套视觉: $missing", missing.isEmpty())
    }

    /**
     * 每个整屏覆盖层都必须接住系统返回键。
     *
     * 这条是**真机上撞出来的**：统计页开着按返回，整个应用直接退出（此前全工程没有一处
     * `BackHandler`，覆盖层只认自己画的那个返回方块）。检测方式是拿 `if (showXxx)` 这种
     * 覆盖层开关当清单，逐个要求配套的 `BackHandler(enabled = showXxx …)`。
     */
    @Test
    fun `整屏覆盖层都接住系统返回键`() {
        // 页内那几层承载的是 id / 对象而不是布尔（`songDetailId?.let` 形状），下面的正则抓不到，
        // 就按名字点名：它们各自画了 BackTile，就必须也接住系统返回键，否则按返回直接退出应用
        // （本轮就是在歌单详情按返回掉回模拟器桌面，才顺手把这三页一起点名）
        val inPageLayers = mapOf(
            "screen/PlayingScreen.kt" to listOf("songDetailId", "belongsDetail"),
            "screen/PlaylistScreen.kt" to listOf("openId", "entry", "belongsDetail", "songDetailId"),
            "screen/LibraryScreen.kt" to listOf("opened", "detail", "songDetailId", "statsOpen"),
        )
        val unhandled = inPageLayers.flatMap { (rel, flags) ->
            val text = File(uiRoot, rel).readText()
            // 有的层承载的是 id/对象（`x != null`），有的是布尔（`statsOpen`），两种写法都算接住
            flags.filterNot { Regex("""BackHandler\(enabled = $it\b""").containsMatchIn(text) }
                .map { "$rel:$it" }
        }
        assertTrue("页内整屏层画了返回方块却不接系统返回键: $unhandled", unhandled.isEmpty())

        // 设置页的子页是**同一路由里的状态切换**（`dest` 枚举，不是 `!= null` 那两种形状），
        // 上面的点名表管不到，就单独钉这一条：不接住就是按返回把整个设置弹掉
        assertTrue(
            "设置子页要接住系统返回键（退回设置枢纽，而不是弹掉整个设置路由）",
            Regex("""BackHandler\(enabled = dest != SettingsDest\.Hub""")
                .containsMatchIn(File(uiRoot, "screen/SettingsScreen.kt").readText()),
        )

        // 全屏歌词页既不是覆盖层也不是子路由，而是 **pager 的第 0 页**，上面几种形状都抓不到它。
        // 真机按返回直接退到桌面（本轮量到的：back 之后截图是 MuMu 启动器），所以点名钉这一条
        assertTrue(
            "全屏歌词页要接住系统返回键（滑回播放页，而不是退出应用）",
            Regex("""BackHandler\(enabled = pagerState\.currentPage == PAGE_FULL_LYRICS""")
                .containsMatchIn(File(uiRoot, "CatClawRoot.kt").readText()),
        )

        // 早退结构里**先命中的那块才是看得见的那一层**：歌曲信息必须排在歌手/专辑层之前判。
        // 歌单页此前正排反了——在歌手页点「歌曲信息」把 id 存好了却仍然画歌手页，纹丝不动
        // 方案 A 改造后，层级从 early-return 变成 `SecondaryPageStack.layers`（浅 → 深），
        // 顺序语义不变：songDetail 层必须比 belongsDetail 更深（更晚、更靠上）。
        // 写反的症状与旧版一样——在歌手页点「歌曲信息」把 id 存好了却仍然画歌手页，纹丝不动。
        val playlist = File(uiRoot, "screen/PlaylistScreen.kt").readText()
        val songAt = playlist.indexOf("SecondaryLayer(\"songDetail\"")
        val belongsAt = playlist.indexOf("SecondaryLayer(\"belongsDetail\"")
        assertTrue(
            "PlaylistScreen 里 songDetail 层必须排在 belongsDetail 层之后（越深越靠上，song=$songAt belongs=$belongsAt）",
            songAt > belongsAt && belongsAt >= 0,
        )

        val files = listOf("CatClawRoot.kt", "screen/SearchScreen.kt")
        val offenders = files.flatMap { rel ->
            val lines = File(uiRoot, rel).readText().lines()
            buildList {
                lines.forEachIndexed { i, line ->
                    val m = Regex("""^\s*if \((\w+)\)\s*\{?""").find(line) ?: return@forEachIndexed
                    val flag = m.groupValues[1]
                    // 只认"自己画了出口"的那一层：块体里出现 `flag = false` 说明它是个可以关掉的覆盖层，
                    // 而 `if (showMiniPlayer)` 这类只是显隐开关，不该被算进来
                    val body = lines.drop(i).take(10).joinToString(" ")
                    if ("$flag = false" !in body) return@forEachIndexed
                    if (!Regex("""BackHandler\(enabled = $flag\b""").containsMatchIn(lines.joinToString("\n"))) {
                        add("$rel:$flag (行 ${i + 1})")
                    }
                }
            }
        }
        assertTrue("覆盖层画了自己的返回方块却不接系统返回键，按返回会直接退出应用: $offenders", offenders.isEmpty())
    }

    /**
     * 全面屏适配统一规则（2026-12 用户反馈「二级页/设置页没统一做全面屏适配」）：
     * - 背景永远铺满整屏（状态栏/手势条后面也要有），否则状态栏会是一条纯色，跟页面割裂；
     * - 内容自己让状态栏（二级页栈是 `contentInsetTop`，整页外壳是各页自己接 statusBarsPadding）；
     * - 新页面一律用 [com.catclaw.music.kt.ui.theme.CatClawPage] / PageTransitions 的壳，别各写一套。
     */
    @Test
    fun `全屏背景铺到状态栏后面且内容单独让状态栏`() {
        val shell = File(uiRoot, "CatClawRoot.kt").readText()
        val themedStart = shell.indexOf("private fun ThemedSurface(")
        require(themedStart >= 0) { "找不到 ThemedSurface（外壳结构变了？）" }
        val themed = shell.substring(themedStart).substringBefore("\n}\n", missingDelimiterValue = shell.substring(themedStart))
        assertTrue("全屏路由要套统一背景 CatClawPageBackground()", themed.contains("CatClawPageBackground()"))
        val bgAt = themed.indexOf("CatClawPageBackground()")
        val padAt = themed.indexOf("statusBarsPadding")
        assertTrue(
            "ThemedSurface 的背景必须在状态栏 padding 之外，否则状态栏是一条纯色（bg=$bgAt pad=$padAt）",
            padAt < 0 || bgAt < padAt,
        )
        assertFalse(
            "页签页的外壳不要再统一套 statusBarsPadding：背景会被截断在状态栏下面（旧版就是这样）",
            shell.contains("2 -> Box(Modifier.fillMaxSize().statusBarsPadding())"),
        )
        val chrome = File(uiRoot, "theme/PageChrome.kt").readText()
        assertTrue("统一页面外壳 CatClawPage 必须存在（新页面用它铺背景）", chrome.contains("fun CatClawPage("))
    }

    @Test
    fun `页面不铺背景色纯色底`() {
        val offenders = pages.flatMap { f -> flatPageHits(f.readText()).map { "${f.name}:$it" } }
        assertTrue("整页请走 Modifier.catClawBackground()（渐变+光晕+自定义图）: $offenders", offenders.isEmpty())
    }

    @Test
    fun `探针 纯色铺满必须被抓到而局部实色底不该误报`() {
        val flat = """
            Column(
                modifier = Modifier
                    .fillMaxSize()
                    .background(Color(palette.backgroundStops.first().argb))
                    .imePadding(),
            ) { }
        """
        assertTrue("纯色铺满写法没被抓到", flatPageHits(flat).isNotEmpty())
        val dialog = """
            AlertDialog(
                containerColor = Color(palette.backgroundStops.last().argb),
            )
        """
        assertTrue("对话框的局部实色底被误判", flatPageHits(dialog).isEmpty())
        val sheet = """
            Column(
                modifier = Modifier
                    .align(Alignment.BottomCenter)
                    .fillMaxWidth()
                    .background(Color(palette.backgroundStops.last().argb))
            ) { }
        """
        assertTrue("局部面板用 backgroundStops 实色底被误判", flatPageHits(sheet).isEmpty())
    }

    @Test
    fun `覆盖层的让栏规则同时看覆盖层与 active`() {
        val search = File(uiRoot, "screen/SearchScreen.kt").readText()
        val root = File(uiRoot, "CatClawRoot.kt").readText()
        // Pager 不销毁别的页面，横滑走开时标志仍是 true；少了 active 底栏就永久消失。
        // 听歌统计已下移到音乐库「工具」分组，发现页不再有第二层覆盖
        assertTrue(
            "SearchScreen 的上报必须是 chatMode && active",
            Regex("""onChatOpen\(\s*chatMode\s*&&\s*active\s*\)""").containsMatchIn(search),
        )
        assertTrue(
            "CatClawRoot 的悬浮两栏必须在聊天打开时让位",
            Regex("""!\s*chatOpen""").containsMatchIn(root),
        )
    }

    /**
     * 正控制：检测器对合成片段必须报警。
     * 页面上的断言现在全是「零命中」，没有这一条就无法区分「真干净」和「正则写废了」。
     */
    /** 手写「α.10 面 + α.16 边」卡面配方的行号——闸门和探针共用这一份实现 */
    private fun cardRecipeHits(text: String): List<Int> {
        val lines = text.lines()
        return lines.mapIndexedNotNull { i, raw ->
            val t = raw.trim()
            if (t.startsWith("//") || t.startsWith("*") || "background(" !in t || "alpha = 0.10f" !in t) return@mapIndexedNotNull null
            if ("alpha = 0.16f" !in lines.drop(i).take(3).joinToString(" ")) return@mapIndexedNotNull null
            i + 1
        }
    }

    /**
     * 卡面配方（α.10 面 + α.16 边）必须在 `Modifier.glassCard` 里定义一次。
     * 各页过去各抄一遍，抄出过 22/24/26 三种圆角和 α.08/.10 两种底色——那就是「页面之间不一样」的根因。
     * 注意：嵌在卡里的小行用的是 α.08 无描边（另一档，故不在禁用范围）。
     */
    /**
     * chip 只许有一份定义（`GlassChip`）。五个页面各自实现过时，圆角是 26/50/999/14、
     * 未选中底色是 α.08/α.18/实心卡底、字级是 11/13/labelMedium——同一类控件五种长相。
     * 薄封装（只是换个参数名转调 GlassChip）放过，另写一份视觉才报。
     */
    @Test
    fun `chip 不在页面里各自实现`() {
        val offenders = pages.flatMap { f ->
            val lines = f.readText().lines()
            lines.mapIndexedNotNull { i, line ->
                val t = line.trim()
                if (t.startsWith("//") || t.startsWith("*")) return@mapIndexedNotNull null
                val m = Regex("""fun (\w*Chip\w*)\(""").find(t) ?: return@mapIndexedNotNull null
                // 窗口必须从同一份 lines 里取：早先用「过滤后的下标」去切「原始行」，
                // 差了注释行数，把自己写的薄封装误判成了另实现
                val body = lines.drop(i).take(8).joinToString(" ")
                if ("GlassChip(" in body && "clip(" !in body && "background(" !in body) return@mapIndexedNotNull null
                "${f.name}:${i + 1} ${m.groupValues[1]}"
            }
        }
        assertTrue("请统一走 GlassChip（圆角/底色/字级只该有一处定义）: $offenders", offenders.isEmpty())
    }

    /**
     * 搜索框只许有一份定义（`GlassSearchField`，在 theme/GlassParts.kt，不在本条扫描范围内）。
     *
     * 判据取"页面里自己写了一个 `fun *SearchField(`"，而不是取配色：表单输入框
     * （歌单名、服务器地址、聊天输入行）也写 `focusedContainerColor`，那是各自该长得不一样，
     * 抓它们等于误报。薄封装（转调 GlassSearchField）放过，另写一份视觉才报。
     */
    @Test
    fun `搜索框不在页面里各自实现`() {
        val offenders = pages.flatMap { f ->
            val lines = f.readText().lines()
            lines.mapIndexedNotNull { i, line ->
                val m = Regex("""fun (\w*SearchField\w*)\(""").find(line.trim()) ?: return@mapIndexedNotNull null
                val body = lines.drop(i).take(10).joinToString(" ")
                if ("GlassSearchField(" in body && "TextField(" !in body) return@mapIndexedNotNull null
                "${f.name}:${i + 1} ${m.groupValues[1]}"
            }
        }
        assertTrue("搜索框请统一走 GlassSearchField（配色与圆角只该有一处定义）: $offenders", offenders.isEmpty())
    }

    /**
     * 开关行只许有一份定义（`GlassSwitch`）。这条是补 `GlassSearchField` 那条的同形检查：
     * 按"页面里自己写了一个 `fun *Switch(`"抓另实现，转调共享件的薄封装放过。
     * （不用颜色当判据：stock Switch 的选中轨道取主题 primary，量出来也是粉的，抓不到差异。）
     */
    @Test
    fun `开关不在页面里各自实现`() {
        val offenders = pages.flatMap { f ->
            val lines = f.readText().lines()
            lines.mapIndexedNotNull { i, line ->
                val m = Regex("""fun (\w*Switch\w*)\(""").find(line.trim()) ?: return@mapIndexedNotNull null
                val body = lines.drop(i).take(8).joinToString(" ")
                if ("GlassSwitch(" in body && "Switch(" !in body.replace("GlassSwitch(", "")) return@mapIndexedNotNull null
                "${f.name}:${i + 1} ${m.groupValues[1]}"
            }
        }
        assertTrue("开关行请统一走 GlassSwitch（滑块与轨道只该有一处定义）: $offenders", offenders.isEmpty())
    }

    /**
     * 封面染色只许有一份定义（`Modifier.artworkWash` 与「封面即背景」的 `Modifier.artworkBackdrop`，
     * 都在 theme/Background.kt，不在本条扫描范围内）。
     *
     * 播放页按 Apple Music 重排时把「取封面平均色 + 三段竖向渐变」写在了页面里，歌词页要接同一套语言
     * 就会各抄一份——而抄的那一版底部压到 α.94，等于把外壳的三层渐变、光晕、用户自定义背景图整张盖掉，
     * 正是第 7 条背景闸门要防的那件事。所以取色与三档 alpha 一起收进 theme，页面只能调 `artworkWash(`。
     * 2026-10-01 播放页仿网易云改「封面即背景」，全屏位图 + 压暗渐变同样收进 theme（artworkBackdrop）。
     */
    @Test
    fun `封面染色不在页面里各自实现`() {
        val offenders = pages.flatMap { f ->
            f.readText().lines().mapIndexedNotNull { i, line ->
                val m = Regex("""fun (\w*[Aa]rtwork\w*)\(""").find(line.trim()) ?: return@mapIndexedNotNull null
                "${f.name}:${i + 1} ${m.groupValues[1]}"
            }
        }
        assertTrue("封面染色请统一走 Modifier.artworkWash（取色与三档 alpha 只该有一处定义）: $offenders", offenders.isEmpty())
        // 该被染的两页必须真接上：少了这一句，上面那条零命中就只是空转。
        // 播放页已换成「封面即背景」的 artworkBackdrop，与 artworkWash 同算合格
        // 2026-11-07：全屏歌词页不再自己铺底（背景统一由外壳提供，见 CatClawRoot），
        // 所以这里只要求播放页仍接封面染色；歌词页反过来要求它「不许再自己画一层」。
        val playing = File(uiRoot, "screen/PlayingScreen.kt").readText()
        assertTrue(
            "播放页没接封面染色 artworkWash / artworkBackdrop",
            "artworkWash(" in playing || "artworkBackdrop(" in playing,
        )
        val lyrics = File(uiRoot, "screen/FullLyricsScreen.kt").readText()
        assertFalse(
            "全屏歌词页不该再自己铺一层雾面背景（会和外壳那层叠加，也白跑一次渲染）",
            "FrostedFlowBackground(" in lyrics,
        )
    }

    /**
     * 播放页的封面边长必须同时受「页宽」和「这一栏剩给文字的高度」约束。
     *
     * 真机量到的坑：封面原来只按 `fillMaxWidth(0.76f).aspectRatio(1f)` 定尺寸，`Column` 是顺序
     * 分配高度的，封面吃满之后下面的歌词行拿到 **0 高**——0 高的 `Text` 一个像素都不画，
     * 可它的 `clickable` 仍然撑出 48dp 触达框，于是**节点树里那行还在、屏幕上是一条空白**，
     * 光看 dump 会以为一切正常（同位置放一颗写死绿色的探针也不显示，才把责任定到高度分配上）。
     */
    @Test
    fun `播放页封面不许把歌词行挤成零高`() {
        val text = File(uiRoot, "screen/PlayingScreen.kt").readText()
        assertTrue(
            "封面边长要同时按宽度与剩余高度取小者（否则下面的文字块拿不到高度，直接不渲染）",
            Regex("""minOf\([\s\S]{0,160}maxHeight - [\s\S]{0,40}\.dp""").containsMatchIn(text),
        )
    }

    /**
     * 整屏覆盖层压住身后那页时，那一层必须从**无障碍树**里摘掉。
     *
     * 真机 dump 量到的（版面体检扫出来的）：队列页上「设置」（播放页的按钮）与「返回」（队列页的）
     * 两个节点的 bounds **100% 重叠**，音效页上「设置」与「返回上级」同样。它们是同一个 ComposeView 里的
     * 两层——视觉上被盖住，读屏却能滑进那些看不见、也点不到的控件。
     * 判据钉的是「那层的 modifier 链上真挂了一个按覆盖层开关走的 `hideFromAccessibility()`」，
     * 且条件在**组合期**读（写进 lambda 里读状态不会触发重组，覆盖层关掉后那棵树就再也挂不回来了）。
     */
    @Test
    fun `覆盖层压住的那层从无障碍树里摘掉`() {
        val cases = mapOf(
            "CatClawRoot.kt" to "coverLayersOpen",
            "screen/SearchScreen.kt" to "chatMode",
        )
        val missing = cases.filter { (rel, cond) ->
            !("semantics { if ($cond) hideFromAccessibility() }" in File(uiRoot, rel).readText())
        }.keys
        assertTrue("这些整屏覆盖层没把身后那层摘出无障碍树（读屏会滑进看不见的控件）: $missing", missing.isEmpty())
    }

    /**
     * `.size()` 之后紧跟 `.padding()` 再到 `.clickable` 是**顺序错**：padding 会把 clickable
     * 那个节点缩掉，图标和可点区一起变小（播放页那两个图标原本因此只有 17dp，比设计的小一半）。
     * 正确写法是可点节点在外：`.size(外框).clickable{}.padding{}`。
     */
    private fun shrinkOrderHits(text: String): List<Int> {
        val lines = text.lines().map { it.trim() }
        return lines.indices
            .filter { i ->
                lines[i].startsWith(".size(") &&
                    lines.getOrNull(i + 1)?.startsWith(".padding(") == true &&
                    lines.getOrNull(i + 2)?.startsWith(".clickable") == true
            }
            .map { it + 1 }
    }

    @Test
    fun `可点节点不在 padding 之内`() {
        val offenders = pages.flatMap { f -> shrinkOrderHits(f.readText()).map { "${f.name}:$it" } }
        assertTrue("size→padding→clickable 会把图标与触达区一起缩小，请改成 size→clickable→padding: $offenders", offenders.isEmpty())
    }

    @Test
    fun `探针 顺序错必须被识别而正确写法不误报`() {
        val wrong = "modifier = Modifier\n    .size(33.dp)\n    .padding(8.dp)\n    .clickable(onClick = f),"
        assertTrue("顺序错没被抓到", shrinkOrderHits(wrong).isNotEmpty())
        val right = "modifier = Modifier\n    .size(49.dp)\n    .clickable(onClick = f)\n    .padding(8.dp),"
        assertTrue("正确写法被误报", shrinkOrderHits(right).isEmpty())
    }

    /**
     * 共享可点零件必须 honor TouchMin。`PillLabel` / `BackTile` 是全 app 用得最多的两个控件，
     * 触达尺寸只该有一处定义；页面里自己写的小方块不在本条管辖内（已另列待办）。
     */
    @Test
    fun `共享零件的触达尺寸只有一个定义处`() {
        val parts = File(uiRoot, "theme/GlassParts.kt").readText()
        assertTrue("TouchMin 不见了或不再是 44dp", Regex("""val TouchMin = 44\.dp""").containsMatchIn(parts))
        assertTrue("BackTile 没走 TouchMin", Regex("""fun BackTile[\s\S]{0,260}\.size\(TouchMin\)""").containsMatchIn(parts))
        assertTrue(
            "PillLabel 的上下内边距没走 TouchPadV（触达≈44dp 靠它）",
            Regex("""fun PillLabel[\s\S]{0,1200}vertical = TouchPadV""").containsMatchIn(parts),
        )
        assertTrue("TouchPadV 不见了", Regex("""private val TouchPadV = 13\.dp""").containsMatchIn(parts))
    }

    @Test
    fun `卡面配方只在 glassCard 里出现一次`() {
        val offenders = pages.flatMap { f -> cardRecipeHits(f.readText()).map { "${f.name}:$it" } }
        assertTrue("手写 α.10+α.16 卡面请改走 Modifier.glassCard(...): $offenders", offenders.isEmpty())
    }

    @Test
    fun `探针 检测器必须能对合成片段报警`() {
        // 卡面检测器必须真抓到手写配方，否则上一条的「零命中」没有意义
        val handWritten = """
            Modifier
                .clip(shape)
                .background(Color(palette.textPrimary).copy(alpha = 0.10f))
                .border(1.dp, Color(palette.textPrimary).copy(alpha = 0.16f), shape)
        """
        assertTrue("手写卡面没被抓到", cardRecipeHits(handWritten).isNotEmpty())
        // α.08 无描边的嵌套行不该误报
        val nested = """
            Modifier
                .background(primary.copy(alpha = 0.08f))
                .clickable { viewModel.useConfig(name) }
        """
        assertTrue("嵌套行的 α.08 被误判成手写卡面", cardRecipeHits(nested).isEmpty())

        assertEquals("TextButton(", stockHit("            TextButton(onClick = {}) {"))
        assertEquals("OutlinedTextField(", stockHit("OutlinedTextField(value = q, onValueChange = f)"))
        assertEquals("Button(", stockHit("Button(onClick = viewModel::scan) { Text(\"x\") }"))
        // 自制玻璃零件与 IconButton 不能误报
        assertTrue("IconButton 被误判成 stock Button", stockHit("IconButton(onClick = {}) {}") == null)
        assertTrue("PillButton 被误判成 stock Button", stockHit("PillButton(label = t, onClick = f)") == null)
        assertTrue("PillLabel 被误判", stockHit("PillLabel(text = t, onClick = f)") == null)

        assertTrue("hex 半透明没识别", isTranslucent("linearGradient(listOf(Color(0x7A55D6FF), Color(0x4D7ED8C3)))"))
        assertTrue("copy(alpha=) 半透明没识别", isTranslucent("linearGradient(listOf(Color(palette.primary).copy(alpha = 0.40f)))"))
        assertTrue("不透明渐变误报", !isTranslucent("linearGradient(listOf(Color(0xFF667EEA), Color(0xFF764BA2)))"))
        // 括号必须平衡：渐变体外挂的 α.16 描边不能被算进渐变
        val borderAfterOpaqueGradient =
            "linearGradient(listOf(Color(0xFFFF8FB8), Color(0xFF7ED8C3))),\n" +
                ".border(1.dp, Color(palette.textPrimary).copy(alpha = 0.16f), shape)"
        assertTrue("描边 alpha 混进了渐变体会误报", gradientBodies(borderAfterOpaqueGradient).none(::isTranslucent))
        assertTrue(
            "半透明渐变带描边时漏报",
            gradientBodies(
                "linearGradient(listOf(Color(0x7A55D6FF), Color(0x4D7ED8C3))),\n" +
                    ".border(1.dp, primary.copy(alpha = 0.16f), shape)",
            ).any(::isTranslucent),
        )

        assertTrue("白字没识别", whiteForeground.containsMatchIn("    tint = Color.White,"))
        assertTrue("palette 前景误报", !whiteForeground.containsMatchIn("color = Color(palette.textPrimary),"))
    }

    /** 取出每个 `linearGradient(...)` 的完整括号体——只看渐变本身，不殃及邻近的描边 alpha */
    private fun gradientBodies(text: String): List<String> {
        val marker = "linearGradient("
        val out = mutableListOf<String>()
        var idx = text.indexOf(marker)
        while (idx >= 0) {
            val open = idx + marker.length - 1
            var depth = 0
            var j = open
            while (j < text.length) {
                when (text[j]) {
                    '(' -> depth++
                    ')' -> {
                        depth--
                        if (depth == 0) break
                    }
                }
                j++
            }
            out += text.substring(open, minOf(j + 1, text.length))
            idx = text.indexOf(marker, idx + 1)
        }
        return out
    }

    private fun isTranslucent(body: String): Boolean {
        val hexAlpha = Regex("""Color\(0x([0-9A-Fa-f]{2})[0-9A-Fa-f]{6}""")
            .findAll(body)
            .any { it.groupValues[1].uppercase() != "FF" }
        val copiedAlpha = Regex("""alpha\s*=\s*0\.(\d{1,2})f""")
            .findAll(body)
            .any { it.groupValues[1].trimEnd('0').toIntOrNull().orDefault() < 99 }
        return hexAlpha || copiedAlpha
    }

    private fun Int?.orDefault(): Int = this ?: 0
}
