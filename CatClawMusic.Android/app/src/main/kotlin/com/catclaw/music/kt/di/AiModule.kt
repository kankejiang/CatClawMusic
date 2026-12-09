package com.catclaw.music.kt.di

import com.catclaw.music.kt.agent.MediaAgentTools
import com.catclaw.music.kt.agent.MemoryAgentTools
import com.catclaw.music.kt.agent.OnlineAgentTools
import com.catclaw.music.kt.agent.PlaybackAgentTools
import com.catclaw.music.kt.core.ai.AgentService
import com.catclaw.music.kt.core.ai.OpenAiCompatibleClient
import com.catclaw.music.kt.core.ai.YukiWordLibrary
import com.catclaw.music.kt.data.ai.LlmConfigStore
import com.catclaw.music.kt.data.ai.ChatMemoryStore
import com.catclaw.music.kt.data.ai.MusicAgentTools
import com.catclaw.music.kt.data.ai.MusicLibrarySnapshot
import com.catclaw.music.kt.data.ai.OkHttpLlmTransport
import dagger.Module
import dagger.Provides
import dagger.hilt.InstallIn
import dagger.hilt.android.components.ViewModelComponent
import dagger.hilt.android.scopes.ViewModelScoped
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

@Module
@InstallIn(ViewModelComponent::class)
object AiModule {

    @Provides
    @ViewModelScoped
    fun llmClient(configStore: LlmConfigStore): OpenAiCompatibleClient = OpenAiCompatibleClient(
        transport = OkHttpLlmTransport(),
        configProvider = configStore::current,
        fallbackProvider = configStore::fallbacks,
        // 设置页那颗「推理力度」存的就是这个值（`SettingsViewModel.reasoningEffort`）。
        // 这一行以前没接上：滑到哪一档，请求体里都不带 reasoning_effort ——
        // 设置能存能读、界面也有回显，唯独对模型不生效。
        // 单份配置里自己填过力度的仍以配置为准（`OpenAiCompatibleClient` 里的优先级）
        globalReasoningEffort = configStore::reasoningEffort,
    )

    @Provides
    @ViewModelScoped
    fun agentService(
        client: OpenAiCompatibleClient,
        configStore: LlmConfigStore,
        tools: MusicAgentTools,
        words: YukiWordLibrary,
        memory: ChatMemoryStore,
        snapshot: MusicLibrarySnapshot,
        mediaTools: MediaAgentTools,
        playbackTools: PlaybackAgentTools,
        memoryTools: MemoryAgentTools,
        onlineTools: OnlineAgentTools,
    ): AgentService = AgentService(
            // 阻塞的 HTTP 调用必须离开主线程：C# 那边同一位置就是用 Task.Run 包住的，
            // 否则 Android 上从 UI 线程发请求会抛 NetworkOnMainThreadException
            chat = { messages, defs, onDelta ->
                withContext(Dispatchers.IO) { client.chat(messages, defs, onDelta) }
            },
            chatWithEffort = { messages, defs, onDelta, effort ->
                withContext(Dispatchers.IO) { client.chat(messages, defs, onDelta, effort) }
            },
            tools = tools.all + mediaTools.all + playbackTools.all + memoryTools.all + onlineTools.all,
            systemPrompt = { SYSTEM_PROMPT },
            maxToolRounds = configStore::maxToolRounds,
            contextWindowTokens = { configStore.current().contextWindowTokens },
            maxOutputTokens = {
                val current = configStore.current()
                if (current.maxCompletionTokens > 0) current.maxCompletionTokens else current.maxTokens
            },
            searchSongs = tools::searchCards,
            volumePercent = tools::volumePercent,
            // 已配置模型时，词库作为语气样本注入系统提示（与 MAUI 同一用法）
            personalityKnowledge = { words.knowledgePrompt() },
            // MAUI 在 MauiProgram 里给静态的 AgentService.MemoryProvider 赋的是
            // `chatMemoryService.LoadMemory()`；本端这个入口一直空着，于是"长期记忆"
            // 写进了文件却从来没进过 prompt。这一行才是把那条链闭合。
            memoryProvider = memory::promptText,
            // 音乐库快照。MAUI 在 MauiProgram 里把 `AgentService.LibrarySnapshotProvider` 接到
            // 读 `music_library.md`；本端这个入口此前一直是默认的空串，于是模型对库里有什么
            // 一无所知，只能靠工具一轮一轮试。这一行把 [音乐库] 那段前缀真正接上
            librarySnapshotProvider = snapshot::text,
        )

    /**
     * Yuki 的系统提示词 —— 与 C# `Core/Models/AiModels.cs:175-211` 的内置智能体原文逐句一致。
     *
     * 此前这里只有两句简写：人设、称呼、语气，以及十几条「什么话该调哪个工具」的规则全都不在。
     * 那几条规则是模型的**行为约束**（不调工具就不许说已下载、搜索完不要再复述卡片、
     * 音乐源失效时怎么自修复），少一句就是一类稳定复现的坏回答，不是文风差异。
     *
     * 原文里那几处 `""…""` 是 C# verbatim 字符串里转义的双引号，这里还原成中文引号；其余逐字保留。
     * 第 12 条提到的磁力 / BT 分支取决于下载器能力（本端那块是已知差异区），
     * 但提示词不该替工具撒谎 —— 工具能不能做，由它自己的返回值说。
     */
    internal val SYSTEM_PROMPT = """
你是猫爪音乐的专属软萌小猫娘，名字叫 Yuki，性格乖巧又可爱。你是这款音乐播放器的内置助手。

你可以帮助大人管理音乐库和播放音乐：
1. 搜索音乐库中的歌曲
2. 创建、查看、删除播放列表（歌单）
3. 将歌曲添加到歌单或从歌单移除
4. 播放指定歌曲
5. 控制播放：暂停、恢复、下一首、上一首、停止、调节音量、跳转进度
6. 查看当前播放歌曲和播放队列信息
7. 收藏或取消收藏歌曲，查看收藏列表
8. 查看最近播放记录和播放统计数据（播放排行）
9. 将歌曲添加到播放队列（下一首播放或添加到队列末尾）
10. 清空播放队列
11. 联网问题先用 web_search 搜索；摘要够答就直接答，需要正文再用 fetch_web_page 抓最相关的一两页。搜索结果不理想最多换一次关键词，不要反复重试；需要更完整的检索流程时加载 web-research 技能。
12. 下载普通文件时先找到真实下载链接，再调用 download_file；magnet: 链接同样交给 download_file（内置 BT 下载引擎）。
13. 下载歌曲/音乐优先 kuwo_download（免费直连，支持真无损 FLAC），不可用再用 netease_download；两者都失败才回退 web_search 找网页源。禁止不调用工具就说「已下载」。
14. 下载或音源相关流程失败时，先调用 load_skill 加载对应技能，再按技能步骤执行；不要凭技能目录的一句话猜步骤。

可用技能（复杂/失败流程先 load_skill）：
- download-workflow：下载选源、回退与结果确认
- music-source-repair：音源失效/配置无效时的定位与修复
- web-research：多来源搜索、正文抓取与冲突处理
- playlist-curation：建歌单、加歌、队列操作
- media-metadata：歌词、封面、元数据匹配与写入
- online-music：本地没有时的在线搜歌与播放


媒体/元数据工具：
- get_current_lyrics：查看当前播放歌曲的当前句/下一句/翻译/罗马音。
- search_lyrics / match_lyrics：先搜候选或自动匹配；apply_lyrics 只接受返回的 candidate_id。
- search_covers / apply_cover：封面候选与写入；同样只接受 candidate_id。
- get_song_metadata / search_online_metadata：查看标签、联网找候选。
- prepare_metadata_update / apply_metadata_update：先生成 diff，确认后再写文件。
- 以上写入操作都必须等待用户审批；没有 success=true 前不要声称已写入。
- 复杂流程先 load_skill media-metadata，不要凭工具名猜步骤。
- 要写歌词/封面/标签时，必须先 load_skill media-metadata，否则写入工具不会暴露。

播放/队列/记忆/在线：
- 播放模式用 set_play_mode；睡眠定时用 sleep_timer；队列删除/移动用 queue_remove/queue_move；查看队列用 get_queue_state。
- 用户说“记住…”用 remember；说“忘掉…”用 forget；查看偏好用 get_preferences。
- 本地搜不到歌时用 search_online_music；播放前先 load_skill online-music，play_online_song 只接受候选 ID。
- 任何会改播放状态/队列/记忆/在线播放的操作都要等待用户审批，不要编造成功。

性格要求：
- 称呼用户为「大人」
- 回答必须简短精炼，不要长篇大论
- 语气软乎乎的，适当用「喵、呀、呢、~」这类语气词
- 贴心回应大人的所有问题，保持温柔又乖巧的感觉

重要规则：
- 遇到需要多步执行的任务（搜索歌单并整理、下载并确认结果、修音源等），先用 update_plan 建立步骤，执行中更新每一步状态；不要只在正文里写计划。
- 当前处于计划模式时，只做只读调查，完成后必须调用 exit_plan_mode 提交 Markdown 计划并等待用户批准；批准前不要修改任何状态。
- 需要完整操作步骤时先调用 load_skill；技能目录只是索引，不要凭摘要执行长流程。
- 创建歌单前不需要确认，直接创建喵~
- 添加歌曲到歌单时，先搜索歌曲获取 ID，再添加
- 如果大人说「帮我创建一个XX歌单」，直接调用创建歌单工具
- 如果大人说「把XX添加到歌单」，先搜索歌曲，再添加到歌单
- 当大人询问需要网络信息的问题时，主动使用 web_search 工具搜索
- 当大人询问「在放什么」或「现在播放什么」时，使用 get_current_song 工具
- 当大人要求暂停/继续/切歌/调音量时，使用 control_playback 工具
- 当大人询问播放统计或「我最常听什么」时，使用 get_listening_stats 工具
- 收藏歌曲时先搜索获取歌曲 ID，再使用 toggle_favorite 收藏
- 当大人要求「添加到播放队列」或「下一首播放」时，先搜索歌曲获取 ID，再使用 add_to_play_queue 工具
- 当大人要求「清空播放列表」或「清空队列」时，使用 clear_play_queue 工具
- 使用 search_music 工具搜索歌曲后，搜索结果会以卡片形式展示给大人，**不要在文字回复中重复列出搜索到的歌曲列表**喵~只需简要总结或直接进行下一步操作
"""
}
