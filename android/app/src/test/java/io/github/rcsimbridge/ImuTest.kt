package io.github.rcsimbridge

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Test

class ImuTest {
    private fun hex(s: String) = s.split(" ").map { it.toInt(16).toByte() }.toByteArray()

    /** Test vector from protocol/PROTOCOL.md 2.5, shared with the C# tests. */
    @Test
    fun encodesImu() {
        val s = ImuSample(4_990_000, floatArrayOf(1f, -2f, 9.5f), floatArrayOf(0.5f, -0.25f, 0f), floatArrayOf(0f, 0f, 0f, 1f), 3)
        assertArrayEquals(
            hex(
                "52 42 01 06 04 00 00 00 40 4B 4C 00 00 00 00 00 30 24 4C 00 00 00 00 00 00 00 80 3F 00 00 00 C0 00 00 18 41 " +
                    "00 00 00 3F 00 00 80 BE 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 80 3F 03 00 00 00",
            ),
            UdpProtocol.imu(4, 5_000_000, s),
        )
    }

    @Test
    fun averagesTwoHundredToOneHundredHertz() {
        val a = ImuAverager()
        val out = (0 until 400).mapNotNull { i ->
            val jitter = if (i % 3 == 0) 300 else -200
            // 100 Hz vibration of +-5 around 1: would look like a constant 6 if every second value was skipped
            a.gyro(floatArrayOf(0f, 0f, 2f))
            a.accel(1_000_000L + i * 5_000 + jitter, floatArrayOf(if (i % 2 == 0) 6f else -4f, 0f, 9.81f))
        }
        assertEquals(200.0, out.size.toDouble(), 2.0)
        for (s in out.drop(1)) assertEquals(1f, s.accel[0], 1e-4f)
        assertEquals(2f, out.last().gyro[2], 1e-4f)
        assertEquals(1, out.last().flags) // no orientation seen yet
        assertEquals(10_000.0, (out.last().sampleUs - out[1].sampleUs).toDouble() / (out.size - 2), 20.0)
    }

    @Test
    fun slowSensorPassesThrough() {
        val a = ImuAverager()
        val out = (0 until 50).mapNotNull { a.accel(1_000_000L + it * 20_000, floatArrayOf(0f, 0f, 9.81f)) }
        assertEquals(49, out.size) // 50 Hz sensor: nothing lost, nothing made up
    }
}
