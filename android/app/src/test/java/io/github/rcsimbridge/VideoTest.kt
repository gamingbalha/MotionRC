package io.github.rcsimbridge

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** Packet test vectors from protocol/PROTOCOL.md 3.4 (same bytes as the C# tests) and the camera choices. */
class VideoTest {

    private fun hex(s: String) = s.trim().split(Regex("\\s+")).map { it.toInt(16).toByte() }.toByteArray()

    @Test
    fun packetsMatchTheTestVectors() {
        val req = hex("52 42 01 07 02 00 00 00 E8 03 00 00 00 00 00 00 01 00 00 00")
        assertEquals(UdpProtocol.VIDEO_REQUEST, UdpProtocol.header(req, req.size)!!.type)
        assertEquals(true, UdpProtocol.videoRequest(req, req.size))
        assertNull(UdpProtocol.videoRequest(req, 19))

        assertArrayEquals(
            hex("52 42 01 08 03 00 00 00 40 4B 4C 00 00 00 00 00 E8 03 00 00 00 00 00 00 03 01 00 05 D0 02 3C 00 58 02 00 00 28 23 00 00"),
            UdpProtocol.videoStatus(3, 5_000_000, 1000, 3, 1, VideoConfig(1280, 720, 60, 8000), 600, 9000),
        )

        val frame = ByteArray(UdpProtocol.VIDEO_DATA) + hex("AA BB")
        assertEquals(2, UdpProtocol.videoFragments(frame.size))
        assertEquals(1200, UdpProtocol.video(0, 0, 0, 0, 0, true, frame).size)
        assertArrayEquals(
            hex("52 42 01 09 09 00 00 00 40 4B 4C 00 00 00 00 00 02 01 00 00 01 00 02 00 30 24 4C 00 00 00 00 00 01 00 00 00 AA BB"),
            UdpProtocol.video(9, 5_000_000, 258, 1, 4_990_000, true, frame),
        )
        assertEquals(1, UdpProtocol.videoFragments(UdpProtocol.VIDEO_DATA))
    }

    @Test
    fun picksTheBestFrameRate() {
        val s24 = listOf(Pair(15, 15), Pair(15, 30), Pair(30, 30), Pair(24, 60), Pair(60, 60))
        assertEquals(Pair(60, 60), VideoMath.fpsRange(s24, 60))
        assertEquals(Pair(30, 30), VideoMath.fpsRange(s24, 50))
        assertEquals(Pair(30, 30), VideoMath.fpsRange(listOf(Pair(15, 30), Pair(30, 30)), 60)) // 60 not offered
        assertEquals(Pair(30, 30), VideoMath.fpsRange(listOf(Pair(15, 30), Pair(30, 30)), 10)) // nothing that slow
        assertNull(VideoMath.fpsRange(emptyList(), 60))
    }

    @Test
    fun picksTheClosestSize() {
        val sizes = listOf(Pair(4000, 3000), Pair(1920, 1080), Pair(1280, 720), Pair(1280, 960), Pair(640, 480))
        assertEquals(Pair(1280, 720), VideoMath.closestSize(sizes, 1280, 720))
        assertEquals(Pair(1920, 1080), VideoMath.closestSize(sizes, 2560, 1440)) // keeps 16:9
        assertNull(VideoMath.closestSize(emptyList(), 1280, 720))
    }

    @Test
    fun convertsBothCameraClocks() {
        val mono = 10_000_000L
        val elapsed = 500_000_000L // the phone has slept a lot since boot
        assertEquals(elapsed - 20_000, VideoMath.captureUs(mono - 20_000, mono, elapsed))
        assertEquals(elapsed - 20_000, VideoMath.captureUs(elapsed - 20_000, mono, elapsed))
        assertEquals(elapsed, VideoMath.captureUs(elapsed + 5, mono, elapsed)) // never in the future
    }

    @Test
    fun findsParameterSets() {
        assertTrue(VideoMath.startsWithSps(hex("00 00 00 01 67 42")))
        assertTrue(VideoMath.startsWithSps(hex("00 00 01 27 42")))
        assertFalse(VideoMath.startsWithSps(hex("00 00 00 01 65 88")))
        assertFalse(VideoMath.startsWithSps(hex("00 00 00 01")))
    }
}
