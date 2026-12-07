package com.catclaw.music.kt.data.ai

import com.catclaw.music.kt.core.ai.LlmConfig
import kotlinx.serialization.json.JsonObject
import org.junit.Assert.assertEquals
import org.junit.Test

class LlmConfigContextWindowTest {

    @Test
    fun contextWindowRoundTripsAndOldConfigsDefaultToZero() {
        val encoded = LlmConfigStore.encodeConfigJson(LlmConfig(name = "ctx", contextWindowTokens = 64_000))
        assertEquals(64_000, LlmConfigStore.readConfigJson(encoded).contextWindowTokens)

        val old = LlmConfigStore.readConfigJson(JsonObject(emptyMap()))
        assertEquals(0, old.contextWindowTokens)
    }
}
