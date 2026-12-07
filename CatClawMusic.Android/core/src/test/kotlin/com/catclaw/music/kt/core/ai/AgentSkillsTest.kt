package com.catclaw.music.kt.core.ai

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class AgentSkillsTest {

    @Test
    fun catalogHasUniqueNamesAndBodies() {
        assertTrue(AgentSkills.all.isNotEmpty())
        assertEquals(AgentSkills.all.size, AgentSkills.all.map { it.name }.toSet().size)
        AgentSkills.all.forEach { skill ->
            assertTrue(skill.name.isNotBlank())
            assertTrue(skill.description.isNotBlank())
            assertTrue(skill.body.length > 50)
        }
    }

    @Test
    fun lookupIsCaseInsensitiveAndUnknownReturnsNull() {
        assertEquals("music-source-repair", AgentSkills.byName("MUSIC-SOURCE-REPAIR")?.name)
        assertEquals(null, AgentSkills.byName("no-such-skill"))
    }
}
