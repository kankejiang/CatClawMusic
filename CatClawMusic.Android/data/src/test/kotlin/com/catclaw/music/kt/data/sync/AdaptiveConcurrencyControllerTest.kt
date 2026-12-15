package com.catclaw.music.kt.data.sync

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class AdaptiveConcurrencyControllerTest {

    private class FakeClock {
        var now = 0L
    }

    @Test
    fun increasesWindowWhenThroughputKeepsRising() {
        val clock = FakeClock()
        val controller = AdaptiveConcurrencyController(
            initialLimit = 4,
            maxLimit = 16,
            cores = 8,
            clockMs = { clock.now },
            cpuLoad = { 0.2 },
        )

        clock.now = 1_000
        controller.onBytes(10_000_000)
        assertEquals(4, controller.sample(clock.now))

        clock.now = 2_000
        controller.onBytes(14_000_000)
        assertEquals(6, controller.sample(clock.now))

        clock.now = 3_000
        controller.onBytes(20_000_000)
        assertEquals(8, controller.sample(clock.now))
    }

    @Test
    fun backsOffWhenThroughputDrops() {
        val clock = FakeClock()
        val controller = AdaptiveConcurrencyController(
            initialLimit = 8,
            maxLimit = 16,
            cores = 8,
            clockMs = { clock.now },
            cpuLoad = { 0.2 },
        )

        clock.now = 1_000
        controller.onBytes(10_000_000)
        assertEquals(8, controller.sample(clock.now))

        clock.now = 2_000
        controller.onBytes(20_000_000)
        assertEquals(9, controller.sample(clock.now))

        clock.now = 3_000
        controller.onBytes(5_000_000)
        assertTrue(controller.sample(clock.now) < 9)
    }

    @Test
    fun cpuHeavyDeviceNeverExceedsCoreCount() {
        val clock = FakeClock()
        val controller = AdaptiveConcurrencyController(
            initialLimit = 16,
            maxLimit = 16,
            cores = 8,
            clockMs = { clock.now },
            cpuLoad = { 0.95 },
        )

        clock.now = 1_000
        controller.onBytes(10_000_000)
        assertEquals(8, controller.sample(clock.now))
    }

    @Test
    fun errorBacksOffImmediately() {
        val clock = FakeClock()
        val controller = AdaptiveConcurrencyController(
            initialLimit = 8,
            maxLimit = 16,
            cores = 8,
            clockMs = { clock.now },
            cpuLoad = { 0.2 },
        )

        clock.now = 1_000
        controller.onBytes(10_000_000)
        assertEquals(8, controller.sample(clock.now))
        controller.onError()

        clock.now = 2_000
        controller.onBytes(10_000_000)
        assertTrue(controller.sample(clock.now) < 8)
    }
}
