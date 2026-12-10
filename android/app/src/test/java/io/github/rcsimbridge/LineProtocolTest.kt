package io.github.rcsimbridge

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Test

/** Same test vectors as protocol/PROTOCOL.md and the firmware tests. */
class LineProtocolTest {

    @Test
    fun encodesTestVectors() {
        assertEquals("C,0,0,0,0*43\n", LineProtocol.command(0, 0, 0))
        assertEquals("C,-250,400,0,0*6D\n", LineProtocol.command(-250, 400, 0))
        assertEquals("V*56\n", LineProtocol.version())
        assertEquals("P,42*7A\n", LineProtocol.ping(42))
        assertEquals(
            "K,1,50,2000,250,1000,1500,2000,0,1000,1500,2000,0,0,30*79\n",
            LineProtocol.frame("K,1,50,2000,250,1000,1500,2000,0,1000,1500,2000,0,0,30"),
        )
    }

    @Test
    fun parsesValidLines() {
        assertEquals(listOf("P", "42"), LineProtocol.parse("P,42*7A"))
        assertEquals(listOf("P", "42"), LineProtocol.parse("P,42*7a\r"))
        val hello = LineProtocol.frame("H,1,0.1.0,esp32,1,1234").trimEnd('\n')
        assertEquals(listOf("H", "1", "0.1.0", "esp32", "1", "1234"), LineProtocol.parse(hello))
    }

    @Test
    fun rejectsInvalidLines() {
        assertNull(LineProtocol.parse("P,42*7B"))
        assertNull(LineProtocol.parse("P,42"))
        assertNull(LineProtocol.parse("*56"))
        assertNull(LineProtocol.parse("rst:0x1 (POWERON_RESET),boot:0x13 (SPI_FAST_FLASH_BOOT)"))
    }

    @Test
    fun configIdFollowsValues() {
        val cal = ChannelCal(1000, 1500, 2000, false)
        val a = FirmwareConfig(50, 2000, 250, cal, cal, 0, 30)
        val b = a.copy(maxThrottlePct = 40)
        assertEquals(a.id, a.copy().id)
        assertNotEquals(a.id, b.id)
        assert(a.id in 1..65535)
        val fields = LineProtocol.parse(a.line().trimEnd('\n'))!!
        assertEquals(listOf("K", a.id.toString(), "50", "2000", "250", "1000", "1500", "2000", "0",
            "1000", "1500", "2000", "0", "0", "30"), fields)
    }
}
