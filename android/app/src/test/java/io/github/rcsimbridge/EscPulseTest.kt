package io.github.rcsimbridge

import io.github.rcsimbridge.UdpProtocol.Control
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/** The ESC pulse slider must land exactly on the pulse it shows. Only it may pass max_throttle_pct. */
class EscPulseTest {

    private fun cfg(center: Int, reverse: Boolean, pct: Int) = FirmwareConfig(
        hz = 50, armMs = 2000, watchdogMs = 250,
        steering = ChannelCal(1000, 1500, 2000, false),
        throttle = ChannelCal(1000, center, 2000, reverse),
        escMode = 0, maxThrottlePct = pct,
    )

    @Test
    fun throttleSliderKeepsTheLimit() {
        assertEquals(1650, cfg(1500, false, 30).escUs(Control(0, 1000, 0)))
        assertEquals(1350, cfg(1500, true, 30).escUs(Control(0, 1000, 0)))
    }

    @Test
    fun everyPulseFromMinToMaxRoundTrips() {
        for (c in listOf(cfg(1500, false, 30), cfg(1500, true, 30), cfg(1680, true, 30), cfg(1440, false, 0))) {
            for (us in 1000..2000) {
                val cmd = c.commandForEscUs(us, 0)
                assertEquals("$c at $us", us, c.escUs(cmd))
                assertTrue("in range: $cmd", cmd.throttle in 0..1000 && cmd.brake in 0..1000)
            }
        }
    }

    @Test
    fun centerIsNeutral() {
        assertEquals(Control(200, 0, 0), cfg(1500, false, 30).commandForEscUs(1500, 200))
    }

    @Test
    fun onlyFullRangeSetsTheFlag() {
        assertEquals(LineProtocol.frame("C,0,1000,0,1"), LineProtocol.command(0, 1000, 0, fullRange = true))
        assertEquals(LineProtocol.frame("C,0,1000,0,0"), LineProtocol.command(0, 1000, 0))
    }
}
