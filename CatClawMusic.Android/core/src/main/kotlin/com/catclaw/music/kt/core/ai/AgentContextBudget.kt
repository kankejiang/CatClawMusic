package com.catclaw.music.kt.core.ai

/**
 * 一次请求可用的上下文预算。
 *
 * 与 DSH 的 token meter 类似，这里不假设某个模型一定有多大窗口：窗口由配置提供
 * （未配置时用保守的 32k），先扣除输出预留与安全余量，再得到真正可用的消息预算。
 * 触发压缩的阈值低于预算，避免卡在“刚好超一点”时连续失败。
 */
object AgentContextBudget {

    /** 没有配置模型窗口时的保守默认值 */
    const val DEFAULT_WINDOW = 32_768

    /** 低于这个窗口没有继续压缩的意义，直接按最小值处理 */
    const val MIN_WINDOW = 8_192

    /** 输出预留之外再留的安全余量 */
    const val HEADROOM = 4_096

    /** 输出 token 的默认预留 */
    const val DEFAULT_OUTPUT = 2_048

    /** 达到可用预算的这个比例就触发裁剪/压缩 */
    const val TRIGGER_RATIO = 0.80

    const val MIN_OUTPUT = 256
    const val MAX_OUTPUT = 8_192

    data class Budget(
        val windowTokens: Int,
        val outputTokens: Int,
        val budgetTokens: Int,
        val triggerTokens: Int,
    )

    fun resolve(contextWindowTokens: Int, maxOutputTokens: Int): Budget {
        val window = contextWindowTokens.takeIf { it > 0 } ?: DEFAULT_WINDOW
        val effectiveWindow = window.coerceAtLeast(MIN_WINDOW)
        val requestedOutput = maxOutputTokens.takeIf { it > 0 } ?: DEFAULT_OUTPUT
        val output = requestedOutput.coerceIn(MIN_OUTPUT, MAX_OUTPUT)
        val budget = (effectiveWindow - output - HEADROOM).coerceAtLeast(4_096)
        val trigger = (budget * TRIGGER_RATIO).toInt().coerceAtLeast(2_048)
        return Budget(
            windowTokens = effectiveWindow,
            outputTokens = output,
            budgetTokens = budget,
            triggerTokens = trigger,
        )
    }
}
