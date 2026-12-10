package io.github.rcsimbridge

import io.github.rcsimbridge.NetControl.State
import io.github.rcsimbridge.UdpProtocol.Control
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** The phone's network failsafe: owner, packet order, watchdog, throttle latch (PROTOCOL.md 2.3). */
class NetControlTest {

    private val pc = "192.168.1.20:50000"
    private val other = "192.168.1.99:50000"
    private val neutral = Control(0, 0, 0)

    @Test
    fun ignoresControlBeforeConfigAndFromOthers() {
        val n = NetControl(300)
        assertFalse(n.onControl(pc, 1, Control(0, 0, 0), 0))
        n.onConfig(pc, 7)
        assertFalse(n.onControl(other, 1, Control(0, 0, 0), 0))
        assertTrue(n.onControl(pc, 1, Control(0, 0, 0), 0))
        assertEquals(2, n.ignored)
        assertEquals(State.DRIVING, n.state(0))
    }

    @Test
    fun dropsLateAndDuplicatePacketsAndCountsLoss() {
        val n = NetControl(300)
        n.onConfig(pc, 7)
        assertTrue(n.onControl(pc, 10, Control(0, 0, 0), 0))
        assertTrue(n.onControl(pc, 13, Control(100, 0, 0), 10)) // 11 and 12 lost
        assertFalse(n.onControl(pc, 12, Control(-100, 0, 0), 20)) // late
        assertFalse(n.onControl(pc, 13, Control(-100, 0, 0), 20)) // duplicate
        assertEquals(2, n.lost)
        assertEquals(2, n.old)
        assertEquals(100, n.command(20).steer) // the late packet did not overwrite newer values
        // sequence wrap-around
        assertTrue(n.onControl(pc, Int.MAX_VALUE, Control(0, 0, 0), 30))
        assertTrue(n.onControl(pc, Int.MIN_VALUE, Control(0, 0, 0), 40))
    }

    @Test
    fun latchedAtStartUntilThrottleZero() {
        val n = NetControl(300)
        n.onConfig(pc, 7)
        n.onControl(pc, 1, Control(200, 600, 0), 0) // PC starts with the pedal held
        assertEquals(Control(200, 0, 0), n.command(0))
        assertTrue(n.latched)
        n.onControl(pc, 2, Control(200, 0, 0), 10)
        assertFalse(n.latched)
        n.onControl(pc, 3, Control(200, 600, 0), 20)
        assertEquals(Control(200, 600, 0), n.command(20))
    }

    @Test
    fun networkTimeoutSendsNeutralAndLatches() {
        val n = NetControl(300)
        n.onConfig(pc, 7)
        n.onControl(pc, 1, Control(0, 0, 0), 0)
        n.onControl(pc, 2, Control(300, 800, 0), 10)
        assertEquals(Control(300, 800, 0), n.command(309)) // 299 ms old: still fresh
        assertEquals(neutral, n.command(310)) // 300 ms: timeout
        assertEquals(State.NET_TIMEOUT, n.state(310))
        assertTrue(n.latched)

        // Network comes back with the pedal held: steering follows, throttle stays 0.
        n.onControl(pc, 3, Control(300, 800, 0), 1000)
        assertEquals(State.DRIVING, n.state(1000))
        assertEquals(Control(300, 0, 0), n.command(1000))
        n.onControl(pc, 4, Control(300, 0, 0), 1010)
        n.onControl(pc, 5, Control(300, 800, 0), 1020)
        assertEquals(Control(300, 800, 0), n.command(1020))
    }

    @Test
    fun timeoutLatchesEvenIfTheTimerDidNotRunInBetween() {
        val n = NetControl(300)
        n.onConfig(pc, 7)
        n.onControl(pc, 1, Control(0, 0, 0), 0)
        n.onControl(pc, 2, Control(0, 800, 0), 500) // 500 ms gap, no command() call during it
        assertEquals(Control(0, 0, 0), n.command(500))
        assertEquals(500L, n.takeMaxGapMs())
        assertEquals(0L, n.takeMaxGapMs())
    }

    @Test
    fun newControllerStartsLatchedAndWithoutControl() {
        val n = NetControl(300)
        n.onConfig(pc, 7)
        n.onControl(pc, 1, Control(0, 0, 0), 0)
        n.onControl(pc, 3, Control(0, 500, 0), 10) // seq 2 lost
        n.onConfig(other, 8)
        assertEquals(0, n.lost) // stats are per controller
        assertEquals(0, n.rx)
        assertEquals(State.NO_CONTROLLER, n.state(20))
        assertEquals(neutral, n.command(20))
        assertFalse(n.onControl(pc, 4, Control(0, 500, 0), 20)) // old owner is ignored now
        n.onControl(other, 1, Control(0, 500, 0), 30)
        assertEquals(Control(0, 0, 0), n.command(30))
    }

    @Test
    fun manualModeEndLatches() {
        val n = NetControl(300)
        n.onConfig(pc, 7)
        n.onControl(pc, 1, Control(0, 0, 0), 0)
        assertFalse(n.latched)
        n.latch()
        n.onControl(pc, 2, Control(0, 500, 0), 10)
        assertEquals(0, n.command(10).throttle)
    }
}
