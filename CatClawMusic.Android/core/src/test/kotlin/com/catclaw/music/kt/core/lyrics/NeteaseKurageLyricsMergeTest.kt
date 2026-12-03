package com.catclaw.music.kt.core.lyrics

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * 真实样本回归：大塚愛《クラゲ、流れ星》（网易云 id=632282）的 lrc / tlyric / romalrc。
 * 之前这首在三路时间轴一致的情况下仍出现「部分行没有译文/罗马音」，合并策略改成
 * [LyricStreamMerger]（贪心配对 + 稠密流顺序兜底）后要求逐行都有。
 */
class NeteaseKurageLyricsMergeTest {

    private val lrc = """[00:00.000] 作词 : 大塚 愛
[00:01.000] 作曲 : 大塚 愛
[00:21.270]遠いこの距離
[00:24.430]毎晩のように
[00:31.540]会いたくても会えない
[00:36.450]頭のどこかにある
[00:41.990]少し ズレてるのかな
[00:48.240]この星空さえも
[00:53.870]あなたも同じように
[00:57.990]想ってくれてるの?
[01:04.670]クラゲ、流れ星 見つけられたら
[01:15.400]あなたの名前を思い浮かべるよ
[01:25.900]どんなイヤなとこ知っているのに
[01:36.810]あなたのコト
[01:38.660]こんなに 好きだよ
[02:03.100]恋している
[02:06.400]そんな風に呼ぶのかな
[02:13.559]忘れようとすればするほど欲しくなる
[02:23.919]そんなに あなたとあたしは 違うの?
[02:34.690]どうしても二人にはなれない
[02:43.779]クラゲ、流れ星 見つけられずに
[02:54.079]あなたの言葉も 忘れちゃいそうだよ
[03:04.519]たった一つ信じている強さがあれば
[03:14.739]苦しくなく 好きでいられるのかな
[03:50.089]クラゲ、流れ星 見つけられたら
[04:00.409]あなたの名前を思い浮かべるよ
[04:10.689]どんなイヤなとこ知っているのに
[04:20.978]あなたのコト
[04:22.928]こんなに 好きだよ

"""

    private val tlyric = """[by:makino]
[00:21.270]这段遥远的距离
[00:24.430]犹如每个夜晚
[00:31.540]想要见你却又无法相见
[00:36.450]在脑海里的某处
[00:41.990]是要稍稍考验下我们吗
[00:48.240]就连这片星空
[00:53.870]就连你
[00:57.990]也和我想得一样吗
[01:04.670]水母、流星　若是能找到的话
[01:15.400]我就会浮想起你的名字
[01:25.900]虽然明知你有多么令人讨厌的地方
[01:36.810]你
[01:38.660]我却还是如此地喜欢
[02:03.100]恋爱了
[02:06.400]人们都是这么说的吧
[02:13.559]越是想要忘记越是不想失去
[02:23.919]难道你和我就这么地不同吗
[02:34.690]无论如何我俩都无法相合
[02:43.779]水母、流星　怎么找也找不到
[02:54.079]我就连你说的话也快忘记了
[03:04.519]若我有相信唯一的那份坚强的话
[03:14.739]是否可以不带痛苦地喜欢你
[03:50.089]水母、流星　若是能找到的话
[04:00.409]我就会浮想起你的名字
[04:10.689]虽然明知你有多么令人讨厌的地方
[04:20.978]你
[04:22.928]我却还是如此地喜欢

"""

    private val romalrc = """[00:21.270]to o i ko no kyo ri
[00:24.430]ma i ba n no yo u ni
[00:31.540]a i ta ku te mo a e na i
[00:36.450]a ta ma no do ko ka ni a ru
[00:41.990]su ko shi zu re te ru no ka na
[00:48.240]ko no ho shi zo ra sa e mo
[00:53.870]a na ta mo o na ji yo u ni
[00:57.990]o mo tte ku re te ru no?
[01:04.670]ku ra ge、na ga re bo shi mi tsu ke ra re ta ra
[01:15.400]a na ta no na ma e wo o mo i u ka be ru yo
[01:25.900]do n na i ya na to ko shi tte i ru no ni
[01:36.810]a na ta no ko to
[01:38.660]ko n na ni su ki da yo
[02:03.100]ko i shi te i ru
[02:06.400]so n na ka ze ni yo bu no ka na
[02:13.559]wa su re yo u to su re ba su ru ho do ho sshi ku na ru
[02:23.919]so n na ni a na ta to a ta shi wa chi ga u no?
[02:34.690]do u shi te mo fu ta ri ni wa na re na i
[02:43.779]ku ra ge、na ga re bo shi mi tsu ke ra re zu ni
[02:54.079]a na ta no ko to ba mo wa su re cha i so u da yo
[03:04.519]ta tta hi to tsu shi n ji te i ru tsu yo sa ga a re ba
[03:14.739]ku ru shi ku na ku su ki de i ra re ru no ka na
[03:50.089]ku ra ge、na ga re bo shi mi tsu ke ra re ta ra
[04:00.409]a na ta no na ma e wo o mo i u ka be ru yo
[04:10.689]do n na i ya na to ko shi tte i ru no ni
[04:20.978]a na ta no ko to
[04:22.928]ko n na ni su ki da yo
"""

    @Test
    fun `网易云三路歌词逐行合并后每句都有译文与罗马音`() {
        val lyrics = LrcParser.parse(lrc) ?: error("lrc 解析失败")
        lyrics.translationLines = LrcParser.parse(tlyric)?.lines
        lyrics.romaLines = LrcParser.parse(romalrc)?.lines
        LrcParser.mergeExtendedStreams(lyrics)

        val contentLines = lyrics.lines.filterNot { isLyricsMetadataLine(it.text) }
        assertEquals(27, contentLines.size)
        val missingTranslation = contentLines.filter { it.translation.isNullOrBlank() }
        val missingRoma = contentLines.filter { it.roma.isNullOrBlank() }
        assertTrue("缺译文的行: ${missingTranslation.map { it.text }}", missingTranslation.isEmpty())
        assertTrue("缺罗马音的行: ${missingRoma.map { it.text }}", missingRoma.isEmpty())
        assertNotNull(contentLines.last().translation)
    }
}
