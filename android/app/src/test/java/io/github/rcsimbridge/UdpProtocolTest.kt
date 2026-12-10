package io.github.rcsimbridge

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

/** Byte-for-byte test vectors from protocol/PROTOCOL.md 2.5, shared with the C# tests. */
class UdpProtocolTest {

    private fun hex(s: String) = s.split(" ", "\n").filter { it.isNotBlank() }.map { it.toInt(16).toByte() }.toByteArray()

    private val control = hex("52 42 01 01 01 00 00 00 E8 03 00 00 00 00 00 00 06 FF 90 01 00 00 00 00")
    private val config = hex("52 42 01 02 01 00 00 00 00 00 00 00 00 00 00 00 04 03 02 01 7B 7D")
    private val ping = hex("52 42 01 03 07 00 00 00 15 CD 5B 07 00 00 00 00")
    private val pong = hex("52 42 01 04 03 00 00 00 40 4B 4C 00 00 00 00 00 07 00 00 00 15 CD 5B 07 00 00 00 00")
    private val status = hex(
        "52 42 01 05 05 00 00 00 D0 07 00 00 00 00 00 00 01 01 03 01 EF BE AD DE 64 00 00 00 " +
            "02 00 00 00 01 00 00 00 DC 05 72 06 D2 04 00 00 19 00 00 00",
    )

    @Test
    fun decodesControl() {
        val h = UdpProtocol.header(control, control.size)!!
        assertEquals(UdpProtocol.CONTROL, h.type)
        assertEquals(1, h.seq)
        assertEquals(1000L, h.timestampUs)
        assertEquals(UdpProtocol.Control(-250, 400, 0), UdpProtocol.control(control, control.size))
    }

    @Test
    fun decodesConfigAndPing() {
        val c = UdpProtocol.config(config, config.size)!!
        assertEquals(0x01020304L, c.id)
        assertEquals("{}", c.json)
        val h = UdpProtocol.header(ping, ping.size)!!
        assertEquals(UdpProtocol.PING, h.type)
        assertEquals(7, h.seq)
        assertEquals(123456789L, h.timestampUs)
    }

    @Test
    fun encodesPongAndStatus() {
        assertArrayEquals(pong, UdpProtocol.pong(3, 5_000_000, 7, 123456789))
        val s = UdpProtocol.Status(
            phoneState = 1, usb = true, esp32State = 3, esp32ConfigOk = true, configId = 0xDEADBEEFL,
            controlRx = 100, controlLost = 2, controlOld = 1, steerUs = 1500, escUs = 1650, usbRttUs = 1234,
            maxGapMs = 25, configRejected = false, latched = false,
        )
        assertArrayEquals(status, UdpProtocol.status(5, 2000, s))
    }

    @Test
    fun rejectsBadPackets() {
        assertNull(UdpProtocol.header(control, 15)) // too short
        assertNull(UdpProtocol.header(control.copyOf().also { it[2] = 2 }, control.size)) // other version
        assertNull(UdpProtocol.header(control.copyOf().also { it[0] = 0 }, control.size)) // wrong magic
        assertNull(UdpProtocol.control(control, 23)) // payload too short
        assertNull(UdpProtocol.control(control.copyOf().also { it[22] = 1 }, control.size)) // reserved flags
        // steer 2000 is out of range
        assertNull(UdpProtocol.control(control.copyOf().also { it[16] = 0xD0.toByte(); it[17] = 0x07 }, control.size))
        // longer payloads are fine (room for new fields)
        val longer = control + byteArrayOf(9, 9, 9)
        assertEquals(UdpProtocol.Control(-250, 400, 0), UdpProtocol.control(longer, longer.size))
    }
}
