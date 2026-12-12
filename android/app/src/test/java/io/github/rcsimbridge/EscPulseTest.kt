package io.github.rcsimbridge

import org.junit.Assert.assertEquals
import org.junit.Test

/** The µs dev slider must land exactly on the pulse it shows, and never beyond the profile's limits. */
class EscPulseTest {

    private fun cfg(center: Int, reverse: Boolean, pct: Int) = FirmwareConfig(
        hz = 50, armMs = 2000, watchdogMs = 250,
        steering = ChannelCal(1000, 1500, 2000, false),
        throttle = ChannelCal(1000, center, 2000, reverse),
        escMode = 0, maxThrottlePct = pct,
    )

    @Test
    fun rangeRespectsMaxThrottle() {
        assertEquals(1000..1650, cfg(1500, false, 30).escUsRange)
        assertEquals(1350..2000, cfg(1500, true, 30).escUsRange)
        assertEquals(1000..1500, cfg(1500, false, 0).escUsRange)
    }

    @Test
    fun everyPulseRoundTrips() {
        for (c in listOf(cfg(1500, false, 30), cfg(1500, true, 30), cfg(1680, true, 30), cfg(1500, false, 100), cfg(1440, false, 7))) {
            for (us in c.escUsRange) {
                val (thr, brk) = c.commandForEscUs(us)
                assertEquals("$c at $us", us, c.escUs(thr, brk))
            }
        }
    }

    @Test
    fun centerIsNeutral() {
        assertEquals(Pair(0, 0), cfg(1500, false, 30).commandForEscUs(1500))
    }
}
