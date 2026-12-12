package io.github.rcsimbridge

import android.Manifest
import android.annotation.SuppressLint
import android.content.Context
import android.content.pm.PackageManager
import android.hardware.camera2.CameraCaptureSession
import android.hardware.camera2.CameraCharacteristics
import android.hardware.camera2.CameraDevice
import android.hardware.camera2.CameraManager
import android.hardware.camera2.CaptureRequest
import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaFormat
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.HandlerThread
import android.os.PowerManager
import android.os.SystemClock
import android.util.Log
import android.util.Range
import android.util.Size
import android.view.Surface
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.SocketAddress
import java.util.concurrent.atomic.AtomicInteger
import kotlin.concurrent.thread

/**
 * Camera -> hardware H.264 encoder -> UDP (PROTOCOL.md section 3).
 * Own socket and own threads. Whatever fails in here ends as an ERROR state, never as a crash:
 * the control link runs in the same process.
 */
class VideoStreamer(
    private val context: Context,
    private val wanted: () -> VideoConfig,
    private val controller: () -> InetAddress?,
) {
    private enum class State(val code: Int) { OFF(0), NOT_CONTROLLER(1), STARTING(2), STREAMING(3), ERROR(4) }

    /** The switch in the app. Off until the user turns it on, every time the app starts. */
    @Volatile var enabled = false

    // Written by the video thread, read by the network and UI threads.
    @Volatile private var state = State.STARTING
    @Volatile private var active: VideoConfig? = null // what the camera really delivers
    @Volatile private var error: String? = null
    @Volatile private var frames = 0
    @Volatile private var encodeUs = 0
    @Volatile private var kbps = 0

    private var socket: DatagramSocket? = null
    private val thread = HandlerThread("video").apply { start() }
    private val handler = Handler(thread.looper)
    private val packetSeq = AtomicInteger()
    private val statusSeq = AtomicInteger()

    // Video thread only.
    private var run: Run? = null
    private var peer: SocketAddress? = null
    private var lastRequestMs = 0L
    private var lastKeyMs = 0L
    private var lastFailMs = -RETRY_MS
    private var frameId = 0 // never reset, so the PC sees a restart as a gap

    /** One camera + encoder session. */
    private class Run(val config: VideoConfig) {
        var closed = false
        var codec: MediaCodec? = null
        var surface: Surface? = null
        var camera: CameraDevice? = null
        var session: CameraCaptureSession? = null
        var parameterSets = ByteArray(0) // SPS + PPS
        var windowStartMs = SystemClock.elapsedRealtime()
        var windowBytes = 0L
        var windowEncodeUs = 0L
        var windowFrames = 0
    }

    init {
        try {
            socket = DatagramSocket(UdpProtocol.VIDEO_PORT)
            thread(name = "video-rx", isDaemon = true) { receiveLoop() }
        } catch (e: IOException) {
            error = "UDP port ${UdpProtocol.VIDEO_PORT} not available: ${e.message}"
        }
    }

    fun close() {
        enabled = false
        socket?.close()
        handler.post { stop() }
        thread.quitSafely()
    }

    /** One line for the debug screen. */
    fun describe(): String {
        val c = active
        return when {
            socket == null -> error ?: "no socket"
            !enabled -> "off"
            c == null -> error ?: "waiting for 'rig video' on the PC"
            else -> "${c.width}x${c.height} at ${c.fps} fps | $kbps kbit/s | encode ${encodeUs / 1000} ms | $frames frames" +
                (if (c.fps < wanted().fps) " (camera offers no ${wanted().fps} fps)" else "")
        }
    }

    // ---------------------------------------------------------------- network thread

    private fun receiveLoop() {
        val s = socket ?: return
        val buf = ByteArray(256)
        val packet = DatagramPacket(buf, buf.size)
        while (!s.isClosed) {
            try {
                packet.setLength(buf.size)
                s.receive(packet)
            } catch (_: IOException) {
                continue // closed: the loop condition ends it
            }
            val h = UdpProtocol.header(buf, packet.length) ?: continue
            if (h.type != UdpProtocol.VIDEO_REQUEST) continue
            val key = UdpProtocol.videoRequest(buf, packet.length) ?: continue
            val from = packet.socketAddress as InetSocketAddress
            val allowed = from.address == controller()
            val reported = if (!enabled) State.OFF else if (!allowed) State.NOT_CONTROLLER else state
            send(
                UdpProtocol.videoStatus(
                    statusSeq.getAndIncrement(), SystemClock.elapsedRealtimeNanos() / 1000, h.timestampUs,
                    reported.code, thermal(), active ?: wanted(), frames, encodeUs,
                ),
                from,
            )
            if (enabled && allowed) handler.post { guarded { onRequest(from, key) } }
        }
    }

    private fun send(bytes: ByteArray, to: SocketAddress) {
        try {
            socket?.send(DatagramPacket(bytes, bytes.size, to))
        } catch (_: IOException) {
            // no route right now, or closed: the PC sees a lost frame and asks for a key frame
        }
    }

    private fun thermal(): Int =
        if (Build.VERSION.SDK_INT >= 29) context.getSystemService(PowerManager::class.java).currentThermalStatus else 255

    // ---------------------------------------------------------------- video thread

    private inline fun guarded(block: () -> Unit) {
        try {
            block()
        } catch (e: Exception) {
            fail("${e.javaClass.simpleName}: ${e.message}", e)
        }
    }

    private fun fail(text: String, e: Exception? = null) {
        Log.w(TAG, text, e)
        stop()
        error = "ERROR, trying again: $text"
        state = State.ERROR
        lastFailMs = SystemClock.elapsedRealtime()
    }

    private fun onRequest(from: SocketAddress, key: Boolean) {
        val now = SystemClock.elapsedRealtime()
        peer = from
        lastRequestMs = now
        if (run != null && run?.config != wanted()) stop() // a new profile asks for something else
        if (run == null) {
            if (now - lastFailMs >= RETRY_MS) start()
        } else if (key && now - lastKeyMs >= 100) {
            lastKeyMs = now
            run?.codec?.setParameters(Bundle().apply { putInt(MediaCodec.PARAMETER_KEY_REQUEST_SYNC_FRAME, 0) })
        }
    }

    private val watchdog = object : Runnable {
        override fun run() {
            if (run == null) return
            if (!enabled || SystemClock.elapsedRealtime() - lastRequestMs > IDLE_MS) stop() else handler.postDelayed(this, 250)
        }
    }

    private fun stop() {
        handler.removeCallbacks(watchdog)
        val r = run ?: return
        run = null
        r.closed = true
        active = null
        state = State.STARTING
        for (step in listOf({ r.session?.close() }, { r.camera?.close() }, { r.codec?.stop() }, { r.codec?.release() }, { r.surface?.release() })) {
            try {
                step()
            } catch (e: Exception) {
                Log.w(TAG, "while stopping", e)
            }
        }
    }

    @SuppressLint("MissingPermission") // checked below
    private fun start() {
        if (context.checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) {
            return fail("no camera permission")
        }
        val want = wanted()
        val r = Run(want)
        run = r
        state = State.STARTING
        error = null
        frames = 0

        val manager = context.getSystemService(CameraManager::class.java)
        val id = manager.cameraIdList.firstOrNull {
            manager.getCameraCharacteristics(it)[CameraCharacteristics.LENS_FACING] == CameraCharacteristics.LENS_FACING_BACK
        } ?: return fail("no back camera")
        val info = manager.getCameraCharacteristics(id)
        val sizes = info[CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP]?.getOutputSizes(MediaCodec::class.java).orEmpty()
        val size = VideoMath.closestSize(sizes.map { Pair(it.width, it.height) }, want.width, want.height)
            ?.let { Size(it.first, it.second) } ?: return fail("the camera has no video sizes")
        val ranges = info[CameraCharacteristics.CONTROL_AE_AVAILABLE_TARGET_FPS_RANGES].orEmpty()
        val (lo, hi) = VideoMath.fpsRange(ranges.map { Pair(it.lower, it.upper) }, want.fps) ?: return fail("the camera has no frame rates")
        val real = want.copy(width = size.width, height = size.height, fps = hi)

        val codec = MediaCodec.createEncoderByType(MediaFormat.MIMETYPE_VIDEO_AVC)
        r.codec = codec
        codec.setCallback(encoderCallback(r), handler)
        codec.configure(encoderFormat(codec, real), null, null, MediaCodec.CONFIGURE_FLAG_ENCODE)
        val surface = codec.createInputSurface()
        r.surface = surface
        codec.start()

        manager.openCamera(id, object : CameraDevice.StateCallback() {
            override fun onOpened(camera: CameraDevice) {
                if (r.closed) return camera.close()
                r.camera = camera
                guarded { startSession(r, camera, surface, Range(lo, hi)) }
            }

            override fun onDisconnected(camera: CameraDevice) {
                if (r.closed) camera.close() else fail("the camera was taken by another app")
            }

            override fun onError(camera: CameraDevice, code: Int) {
                if (r.closed) camera.close() else fail("camera error $code")
            }
        }, handler)
        active = real
        handler.postDelayed(watchdog, 250)
    }

    private fun encoderFormat(codec: MediaCodec, c: VideoConfig) =
        MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_AVC, c.width, c.height).apply {
            setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface)
            setInteger(MediaFormat.KEY_BIT_RATE, c.bitrateKbps * 1000)
            setInteger(MediaFormat.KEY_FRAME_RATE, c.fps)
            // Key frames are large, so they are sent on request after a loss. The interval is only a safety net.
            setInteger(MediaFormat.KEY_I_FRAME_INTERVAL, 5)
            // Constant bitrate: no bursts that fill up the Wi-Fi queue.
            val caps = codec.codecInfo.getCapabilitiesForType(MediaFormat.MIMETYPE_VIDEO_AVC)
            if (caps.encoderCapabilities?.isBitrateModeSupported(MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_CBR) == true) {
                setInteger(MediaFormat.KEY_BITRATE_MODE, MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_CBR)
            }
            // Hints for low latency. An encoder that does not know one ignores it.
            setInteger(MediaFormat.KEY_PRIORITY, 0)
            setInteger(MediaFormat.KEY_LATENCY, 1)
            if (Build.VERSION.SDK_INT >= 29) setInteger(MediaFormat.KEY_MAX_B_FRAMES, 0) // B frames need later frames
        }

    private fun startSession(r: Run, camera: CameraDevice, surface: Surface, fps: Range<Int>) {
        @Suppress("DEPRECATION") // the replacement needs API 28
        camera.createCaptureSession(listOf(surface), object : CameraCaptureSession.StateCallback() {
            override fun onConfigured(session: CameraCaptureSession) {
                if (r.closed) return
                r.session = session
                guarded {
                    val request = camera.createCaptureRequest(CameraDevice.TEMPLATE_RECORD).apply {
                        addTarget(surface)
                        set(CaptureRequest.CONTROL_AE_TARGET_FPS_RANGE, fps)
                        // Electronic stabilization looks at later frames, so it holds the picture back.
                        set(CaptureRequest.CONTROL_VIDEO_STABILIZATION_MODE, CaptureRequest.CONTROL_VIDEO_STABILIZATION_MODE_OFF)
                        set(CaptureRequest.CONTROL_AF_MODE, CaptureRequest.CONTROL_AF_MODE_CONTINUOUS_VIDEO)
                    }
                    session.setRepeatingRequest(request.build(), null, handler)
                }
            }

            override fun onConfigureFailed(session: CameraCaptureSession) {
                if (!r.closed) fail("the camera refused this size and frame rate")
            }
        }, handler)
    }

    private fun encoderCallback(r: Run) = object : MediaCodec.Callback() {
        override fun onInputBufferAvailable(codec: MediaCodec, index: Int) {} // input comes from the surface

        override fun onOutputFormatChanged(codec: MediaCodec, format: MediaFormat) {}

        override fun onError(codec: MediaCodec, e: MediaCodec.CodecException) {
            if (!r.closed) fail("encoder: ${e.diagnosticInfo}", e)
        }

        override fun onOutputBufferAvailable(codec: MediaCodec, index: Int, info: MediaCodec.BufferInfo) {
            if (r.closed) return
            guarded {
                val data = ByteArray(info.size)
                codec.getOutputBuffer(index)?.apply { position(info.offset) }?.get(data)
                codec.releaseOutputBuffer(index, false)
                if (info.flags and MediaCodec.BUFFER_FLAG_CODEC_CONFIG != 0) {
                    r.parameterSets = data
                } else if (data.isNotEmpty()) {
                    sendFrame(r, data, info)
                }
            }
        }
    }

    private fun sendFrame(r: Run, data: ByteArray, info: MediaCodec.BufferInfo) {
        val to = peer ?: return
        val key = info.flags and MediaCodec.BUFFER_FLAG_KEY_FRAME != 0
        val frame = if (key && !VideoMath.startsWithSps(data)) r.parameterSets + data else data
        val nowUs = SystemClock.elapsedRealtimeNanos() / 1000
        val captureUs = VideoMath.captureUs(info.presentationTimeUs, System.nanoTime() / 1000, nowUs)
        val id = frameId++
        for (i in 0 until UdpProtocol.videoFragments(frame.size)) {
            send(UdpProtocol.video(packetSeq.getAndIncrement(), nowUs, id, i, captureUs, key, frame), to)
        }
        frames++
        state = State.STREAMING

        r.windowBytes += frame.size
        r.windowEncodeUs += nowUs - captureUs
        r.windowFrames++
        val ms = SystemClock.elapsedRealtime() - r.windowStartMs
        if (ms >= 1000) {
            kbps = (r.windowBytes * 8 / ms).toInt()
            encodeUs = (r.windowEncodeUs / r.windowFrames).toInt()
            r.windowStartMs += ms
            r.windowBytes = 0
            r.windowEncodeUs = 0
            r.windowFrames = 0
        }
    }

    private companion object {
        const val TAG = "RcSimVideo"
        const val IDLE_MS = 2000L
        const val RETRY_MS = 1000L
    }
}

/** The parts without Android classes, unit tested on the PC. */
object VideoMath {
    /** Best camera frame rate range: the highest rate not above [want], as constant as possible. */
    fun fpsRange(ranges: List<Pair<Int, Int>>, want: Int): Pair<Int, Int>? =
        ranges.filter { it.second <= want }.maxWithOrNull(compareBy({ it.second }, { it.first }))
            ?: ranges.minWithOrNull(compareBy({ it.second }, { -it.first }))

    /** The wanted size, or the closest one the camera has. Same shape first, then similar area. */
    fun closestSize(sizes: List<Pair<Int, Int>>, w: Int, h: Int): Pair<Int, Int>? = sizes.minWithOrNull(
        compareBy({ Math.abs(it.first.toLong() * h - it.second.toLong() * w) * 100 / (it.second.toLong() * h) }, { Math.abs(it.first * it.second - w * h) }),
    )

    /**
     * Capture time on the clock of our packets (elapsedRealtime, keeps running in deep sleep).
     * Depending on the Android version the camera stamps frames for an encoder with that clock or with the
     * monotonic one (stops in deep sleep). A frame cannot come from the future, which tells the two apart.
     */
    fun captureUs(ptsUs: Long, monotonicNowUs: Long, elapsedNowUs: Long): Long =
        if (ptsUs <= monotonicNowUs) ptsUs + (elapsedNowUs - monotonicNowUs) else minOf(ptsUs, elapsedNowUs)

    /** True if the H.264 data already starts with a sequence parameter set (NAL type 7). */
    fun startsWithSps(d: ByteArray): Boolean {
        val i = d.indexOfFirst { it != 0.toByte() } // the 1 of the start code 00 00 (00) 01
        return i >= 2 && i + 1 < d.size && d[i + 1].toInt() and 0x1F == 7
    }
}
