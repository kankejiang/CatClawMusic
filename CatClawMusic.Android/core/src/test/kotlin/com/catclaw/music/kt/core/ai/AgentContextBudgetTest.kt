package com.catclaw.music.kt.core.ai

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class AgentContextBudgetTest {

    @Test
    fun `default window keeps a conservative output reserve`() {
        val budget = AgentContextBudget.resolve(0, 0)
        assertEquals(AgentContextBudget.DEFAULT_WINDOW, budget.windowTokens)
        assertEquals(AgentContextBudget.DEFAULT_OUTPUT, budget.outputTokens)
        assertEquals(
            AgentContextBudget.DEFAULT_WINDOW - AgentContextBudget.DEFAULT_OUTPUT - AgentContextBudget.HEADROOM,
            budget.budgetTokens,
        )
        assertTrue(budget.triggerTokens < budget.budgetTokens)
    }

    @Test
    fun `explicit model window and output are used`() {
        val budget = AgentContextBudget.resolve(128_000, 4_096)
        assertEquals(128_000, budget.windowTokens)
        assertEquals(4_096, budget.outputTokens)
        assertEquals(128_000 - 4_096 - AgentContextBudget.HEADROOM, budget.budgetTokens)
    }

    @Test
    fun `tiny window still has a usable floor`() {
        val budget = AgentContextBudget.resolve(4_000, 8_192)
        assertEquals(AgentContextBudget.MIN_WINDOW, budget.windowTokens)
        assertEquals(AgentContextBudget.MAX_OUTPUT, budget.outputTokens)
        assertEquals(4_096, budget.budgetTokens)
    }
}
