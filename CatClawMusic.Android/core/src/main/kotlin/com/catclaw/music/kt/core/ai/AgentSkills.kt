package com.catclaw.music.kt.core.ai

data class AgentSkill(
    val name: String,
    val description: String,
    val body: String,
)

/**
 * Yuki 的按需技能目录。基础提示词只放名称和一句何时用；完整步骤由 `load_skill` 加载。
 * 这样音源修复、下载回退这类长流程不再每次请求都占 token。
 */
object AgentSkills {

    val all: List<AgentSkill> = listOf(
        AgentSkill(
            name = "music-source-repair",
            description = "酷我/网易云音源失效、配置无效或下载失败时，定位并修复音源配置",
            body = """
当 kuwo_download / netease_download 返回「接口失效 / 配置无效 / 下载失败」或没有可下载版本时：

1. 用 web_search 搜索该平台最新音源实现（关键词如：酷我音源 github 最新、kuwo 音源 lx、网易云音源 新接口 源码）。
2. 用 fetch_web_page 打开最新音源源码（GitHub 仓库如 guoyue2010/lxmusic- 的音源 js、wangxanshen/lx-music-source，或搜索到的相关页面）。
3. 分析其中的接口 URL、请求参数、响应解析规则；不要凭记忆编造接口。
4. 用 update_music_source 提交修复后的配置（id 保持不变，附 config_json）。
5. 工具会自动验证；验证失败时根据 diagnosis 继续修正（检查正则转义、参数占位符、编码）。
6. 修复成功后主动告诉用户「音乐源已更新」；失败则说明具体原因和已尝试的步骤。
""".trimIndent(),
        ),
        AgentSkill(
            name = "download-workflow",
            description = "用户要求下载歌曲、音乐或文件时的选源、回退与结果确认流程",
            body = """
下载歌曲/音乐：
1. 必须调用 kuwo_download（酷我免费直连，支持真无损 FLAC，无需会员）——它会直接搜索并返回可下载版本。
2. 酷我不可用时用 netease_download（网易云 320K）。
3. 两者都失败才回退 web_search 找网页源（网页下载站多为付费墙或网盘，成功率低）。
4. 只有收到工具的 download_started=true 或成功结果才能说「已开始下载」；禁止不调用工具就说「处理完成」「已下载」。
5. 失败时如实说明原因，并可按 music-source-repair 技能继续排查。

下载普通文件：
先通过搜索/网页内容找到真实下载链接，再调用 download_file；magnet: 磁力链接同样交给 download_file，它会走内置 BT 下载引擎。
""".trimIndent(),
        ),
        AgentSkill(
            name = "web-research",
            description = "需要联网查资料、比较多个来源或抓取网页正文时使用",
            body = """
1. 先 web_search，阅读结果摘要；摘要已足够回答时直接回答，不必抓页面。
2. 需要正文时用 fetch_web_page 抓取最相关的一到两个页面；结果里已带正文时不要再重复抓。
3. 搜索结果不理想时最多再换一次关键词；不要反复重试同一搜索。
4. 多个来源冲突时说明分歧，并给出你依据的来源；无法获取时明确告知，不要编造。
5. 涉及下载链接时，先确认是可直接下载的文件地址，再交给 download_file。
""".trimIndent(),
        ),
        AgentSkill(
            name = "online-music",
            description = "本地曲库找不到歌、需要在线搜歌或播放在线候选时使用",
            body = """
1. 先用 search_music 搜本地；本地为空或用户明确要在线歌曲时，调用 search_online_music。
2. search_online_music 返回候选后让用户选；play_online_song 只接受 search_online_music 的 candidate_id。
3. 不要把在线 URL 写进曲库，也不要自己拼 URL。
4. 当前音源失败时换关键词或换音源重试一次；仍失败如实说明可换用已启用音源。
5. 本地已有同名歌曲时优先播放本地版本，避免重复占用在线音源。
""".trimIndent(),
        ),
        AgentSkill(
            name = "media-metadata",
            description = "匹配/写入歌词、搜索/写入封面、查看或修改歌曲元数据时使用",
            body = """
1. 先用 get_current_lyrics 或 get_song_metadata 了解当前歌曲状态；不要凭歌名猜。
2. 歌词：search_lyrics 返回候选，让用户选；apply_lyrics 只接受 search_lyrics 返回的 candidate_id。
3. 封面：search_covers 返回候选，让用户选；apply_cover 只接受 candidate_id，不直接传 URL。
4. 元数据：search_online_metadata 只返回候选；prepare_metadata_update 生成 diff，确认后 apply_metadata_update 写文件。
5. 所有 apply/update 都是写操作，必须等待用户审批；没有工具返回 success=true 前，禁止说“已写入/已更换”。
6. 远程歌曲、只读文件返回 Unsupported 时如实说明，不要尝试绕过权限。
7. 匹配候选失败时先换关键词/来源重试一次，不要连续重复同一调用。
""".trimIndent(),
        ),
        AgentSkill(
            name = "playlist-curation",
            description = "创建、整理歌单，或把歌曲加入/移出歌单时使用",
            body = """
1. 创建歌单：用户说「创建一个 XX 歌单」时直接调用 create_playlist，不需要额外确认。
2. 添加歌曲：先用 search_music 搜索获取歌曲 ID，再调用 add_song_to_playlist；不要凭歌名猜 ID。
3. 用户要求「下一首播放」或「加入队列」时，先搜索歌曲，再调用 add_to_play_queue。
4. 删除歌单前确认目标 ID；内置收藏/历史歌单不能删除。
5. 完成后简短说明做了什么，不重复列出搜索结果卡片里的歌曲。
""".trimIndent(),
        ),
    )

    fun byName(name: String): AgentSkill? =
        all.firstOrNull { it.name.equals(name.trim(), ignoreCase = true) }
}
