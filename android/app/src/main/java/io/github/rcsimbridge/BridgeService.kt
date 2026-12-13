package io.github.rcsimbridge

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.net.wifi.WifiManager
import android.os.Binder
import android.os.Build
import android.os.IBinder
import android.os.PowerManager
import android.os.SystemClock
import android.util.Log
import java.io.File
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetSocketAddress
import java.net.SocketAddress
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledExecutorService
import java.util.concurrent.ScheduledFuture
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread

/**
 * Foreground service: the phone's "brain". Owns the USB link to the ESP32, the UDP socket to the PC,
 * the mDNS advertisement and the control timer, so Android keeps it running with the screen off.
 * Threads: UDP receive thread, USB read thread, one timer thread. The activity only reads state
 * and writes the manual test values.
 */
class BridgeService : Service(), UsbLink.Listener {

    inner class LocalBinder : Binder() {
        val service: BridgeService get() = this@BridgeService
    }

    private val binder = LocalBinder()
    override fun onBind(intent: Intent): IBinder = binder

    @Volatile lateinit var profile: Profile
        private set
    lateinit var link: UsbLink
        private set
    lateinit var net: NetControl
        private set

    // Network
    private var socket: DatagramSocket? = null
    @Volatile var udpError: String? = null
        private set
    @Volatile var nsdName: String? = null
        private set
    @Volatile var configRejected = false
        private set
    @Volatile var lastMaxGapMs = 0L
        private set
    @Volatile var badPackets = 0
        private set
    private var pongSeq = 0
    private var statusSeq = 0

    // Manual test mode (written by the activity)
    @Volatile var manualEnabled = false
        private set
    @Volatile var paused = false
        private set
    @Volatile private var pauseStartNs = 0L
    @Volatile var manual = NetControl.NEUTRAL // one object, so the timer never sees half of a change

    // ESP32 side (written by the USB read thread)
    @Volatile var usbText = "not connected"
        private set
    @Volatile var hello: List<String>? = null
        private set
    @Volatile var status: List<String>? = null
        private set
    @Volatile var configError: String? = null
        private set
    @Volatile var badLines = 0
        private set
    @Volatile var statusCount = 0
        private set
    @Volatile var watchdogTripMs: Long? = null
        private set

    // Timer thread
    @Volatile var cmdSent = 0
        private set
    @Volatile private var lastUsbCmdNs = 0L
    @Volatile private var pingId = 0
    @Volatile private var pingSentNs = 0L
    private var lastPingNs = 0L
    private var lastConfigNs = 0L
    private var lastHelloRequestNs = 0L
    private var lastStatusNs = 0L
    private var lastGapNs = 0L
    private val rttMs = ArrayDeque<Double>() // guarded by itself

    lateinit var video: VideoStreamer
        private set
    lateinit var imu: ImuSender
        private set

    private lateinit var timer: ScheduledExecutorService
    private var tickFuture: ScheduledFuture<*>? = null
    @Volatile private var tickRateHz = 0
    private var wakeLock: PowerManager.WakeLock? = null
    private var wifiLock: WifiManager.WifiLock? = null

    override fun onCreate() {
        super.onCreate()
        goForeground()
        profile = loadProfile()
        net = NetControl(profile.netTimeoutMs.toLong())

        // Keep the CPU and Wi-Fi awake: Wi-Fi power save alone can add 100+ ms latency.
        val pm = getSystemService(PowerManager::class.java)
        wakeLock = pm.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "RcSimBridge:bridge").apply { acquire() }
        val wm = applicationContext.getSystemService(WifiManager::class.java)
        @Suppress("DEPRECATION")
        val mode = if (Build.VERSION.SDK_INT >= 29) WifiManager.WIFI_MODE_FULL_LOW_LATENCY else WifiManager.WIFI_MODE_FULL_HIGH_PERF
        wifiLock = wm.createWifiLock(mode, "RcSimBridge:bridge").apply { acquire() }

        link = UsbLink(this, profile.baud, this)
        link.register()

        try {
            socket = DatagramSocket(UdpProtocol.PORT)
            thread(name = "udp-rx", isDaemon = true) { receiveLoop() }
            registerNsd()
        } catch (e: IOException) {
            udpError = "UDP port ${UdpProtocol.PORT} not available: ${e.message}"
        }

        // Only the PC that controls the car gets video.
        video = VideoStreamer(this, { profile.video }, { (net.owner as? InetSocketAddress)?.address })

        // Motion goes to the controlling PC, and only while it is really there.
        imu = ImuSender(this, { net.state(SystemClock.elapsedRealtime()) == NetControl.State.DRIVING }) { packet ->
            (net.owner as? SocketAddress)?.let { send(it, packet) }
        }

        timer = Executors.newSingleThreadScheduledExecutor()
        scheduleTick()
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        goForeground()
        if (intent?.action == ACTION_CONNECT) link.connect()
        return START_NOT_STICKY
    }

    override fun onDestroy() {
        timer.shutdownNow()
        video.close()
        imu.close()
        socket?.close()
        try {
            getSystemService(NsdManager::class.java).unregisterService(nsdListener)
        } catch (_: IllegalArgumentException) {
            // was never registered
        }
        link.unregister()
        wifiLock?.release()
        wakeLock?.release()
        super.onDestroy()
    }

    // ---------------------------------------------------------------- manual test mode

    fun setManual(on: Boolean) {
        if (!on) {
            manual = NetControl.NEUTRAL
            net.latch() // network control resumes only after throttle 0
        }
        manualEnabled = on
    }

    fun setPaused(on: Boolean) {
        watchdogTripMs = null
        pauseStartNs = SystemClock.elapsedRealtimeNanos()
        paused = on
    }

    fun rttSnapshot(): List<Double> = synchronized(rttMs) { rttMs.toList() }

    // ---------------------------------------------------------------- video

    /** Call from the visible activity with the camera permission granted: Android allows the camera type only then. */
    fun setVideo(on: Boolean) {
        video.enabled = on
        goForeground()
    }

    // ---------------------------------------------------------------- profile

    private fun loadProfile(): Profile {
        val stored = File(filesDir, PROFILE_FILE)
        if (stored.exists()) {
            try {
                return Profile.parse(stored.readText())
            } catch (e: Exception) {
                Log.w(TAG, "stored profile unreadable, using the bundled default", e)
            }
        }
        return Profile.parse(assets.open("default.json").bufferedReader().use { it.readText() })
    }

    private fun storeProfile(json: String) {
        val tmp = File(filesDir, "$PROFILE_FILE.tmp")
        tmp.writeText(json)
        tmp.renameTo(File(filesDir, PROFILE_FILE))
    }

    private fun applyProfile(p: Profile) {
        profile = p
        net.timeoutMs = p.netTimeoutMs.toLong()
        link.baud = p.baud
        if (p.controlRateHz != tickRateHz) scheduleTick()
    }

    @Synchronized
    private fun scheduleTick() {
        tickFuture?.cancel(false)
        tickRateHz = profile.controlRateHz
        // An exception would silently cancel a fixed-rate task forever, so catch it here.
        tickFuture = timer.scheduleAtFixedRate({
            try {
                tick()
            } catch (e: Exception) {
                Log.e(TAG, "tick failed", e)
            }
        }, 0, 1_000_000L / tickRateHz, TimeUnit.MICROSECONDS)
    }

    // ---------------------------------------------------------------- network

    private fun receiveLoop() {
        val s = socket ?: return
        val buf = ByteArray(2048)
        val packet = DatagramPacket(buf, buf.size)
        while (!s.isClosed) {
            try {
                packet.setLength(buf.size)
                s.receive(packet)
            } catch (_: IOException) {
                continue // closed: the loop condition ends it
            }
            val nowNs = SystemClock.elapsedRealtimeNanos()
            val len = packet.length
            val h = UdpProtocol.header(buf, len)
            if (h == null) {
                badPackets++
                continue
            }
            val from = packet.socketAddress
            when (h.type) {
                UdpProtocol.CONTROL -> {
                    val c = UdpProtocol.control(buf, len)
                    if (c == null) {
                        badPackets++
                    } else if (net.onControl(from, h.seq, c, nowNs / 1_000_000) && !manualEnabled && !paused) {
                        sendUsb(net.command(nowNs / 1_000_000), nowNs) // forward at once, lowest latency
                    }
                }
                UdpProtocol.CONFIG -> onConfigPacket(from, buf, len, nowNs)
                UdpProtocol.PING -> send(from, UdpProtocol.pong(pongSeq++, nowNs / 1000, h.seq, h.timestampUs))
            }
        }
    }

    private fun onConfigPacket(from: SocketAddress, buf: ByteArray, len: Int, nowNs: Long) {
        val cfg = UdpProtocol.config(buf, len)
        if (cfg == null) {
            badPackets++
            return
        }
        if (cfg.id != net.configId || from != net.owner) {
            val p = try {
                Profile.parse(cfg.json)
            } catch (e: Exception) {
                Log.w(TAG, "config rejected", e)
                configRejected = true
                sendStatus(from, nowNs)
                return
            }
            configRejected = false
            storeProfile(cfg.json)
            applyProfile(p)
            net.onConfig(from, cfg.id)
        }
        sendStatus(from, nowNs)
    }

    private fun send(to: SocketAddress, bytes: ByteArray) {
        try {
            socket?.send(DatagramPacket(bytes, bytes.size, to))
        } catch (_: IOException) {
            // no route right now: the next packet tries again
        }
    }

    private fun sendStatus(to: SocketAddress, nowNs: Long) {
        val s = status
        val rtt = rttSnapshot()
        val st = UdpProtocol.Status(
            phoneState = if (manualEnabled) 3 else net.state(nowNs / 1_000_000).code,
            usb = link.isOpen,
            esp32State = s?.getOrNull(1)?.toIntOrNull() ?: 255,
            esp32ConfigOk = s?.getOrNull(2) == profile.firmware.id.toString(),
            configId = net.configId,
            controlRx = net.rx,
            controlLost = net.lost,
            controlOld = net.old,
            steerUs = s?.getOrNull(3)?.toIntOrNull() ?: 0,
            escUs = s?.getOrNull(4)?.toIntOrNull() ?: 0,
            usbRttUs = if (rtt.isEmpty()) 0 else (rtt.average() * 1000).toInt(),
            maxGapMs = lastMaxGapMs.toInt(),
            configRejected = configRejected,
            latched = net.latched,
        )
        send(to, UdpProtocol.status(statusSeq++, nowNs / 1000, st))
    }

    private fun registerNsd() {
        val info = NsdServiceInfo().apply {
            serviceName = "RC Sim Bridge ${Build.MODEL}"
            serviceType = UdpProtocol.SERVICE_TYPE
            port = UdpProtocol.PORT
        }
        getSystemService(NsdManager::class.java).registerService(info, NsdManager.PROTOCOL_DNS_SD, nsdListener)
    }

    private val nsdListener = object : NsdManager.RegistrationListener {
        override fun onServiceRegistered(info: NsdServiceInfo) {
            nsdName = info.serviceName
        }

        override fun onRegistrationFailed(info: NsdServiceInfo, errorCode: Int) {
            nsdName = "registration failed (error $errorCode)"
        }

        override fun onServiceUnregistered(info: NsdServiceInfo) {}
        override fun onUnregistrationFailed(info: NsdServiceInfo, errorCode: Int) {}
    }

    // ---------------------------------------------------------------- USB / ESP32

    private fun usbReady(): Boolean = link.isOpen && hello?.getOrNull(1) == LineProtocol.VERSION.toString()

    private fun sendUsb(c: UdpProtocol.Control, nowNs: Long) {
        if (!usbReady()) return
        lastUsbCmdNs = nowNs
        if (link.send(LineProtocol.command(c.steer, c.throttle, c.brake, c.fullRange))) cmdSent++
    }

    /** Timer thread, at control_rate_hz. */
    private fun tick() {
        val nowNs = SystemClock.elapsedRealtimeNanos()
        val nowMs = nowNs / 1_000_000
        // Evaluated every tick, USB or not, so the timeout latch and the reported state are always current.
        val cmd = if (manualEnabled) manual else net.command(nowMs)

        if (nowNs - lastGapNs >= 1_000_000_000L) {
            lastGapNs = nowNs
            lastMaxGapMs = net.takeMaxGapMs()
        }
        if (nowNs - lastStatusNs >= 100_000_000L) {
            lastStatusNs = nowNs
            (net.owner as? SocketAddress)?.let { sendStatus(it, nowNs) }
        }

        if (!link.isOpen) return

        // Ask for the hello until it arrives. The leading newline ends any half line in the ESP32's buffer.
        val h = hello
        if (h == null) {
            if (nowNs - lastHelloRequestNs >= 1_000_000_000L) {
                lastHelloRequestNs = nowNs
                link.send("\n" + LineProtocol.version())
            }
            return
        }
        if (!usbReady()) return // never drive firmware that speaks another protocol version

        // Config: (re)send whenever the ESP32 reports another id. After a reset it reports 0.
        val st = status
        if (st != null && st.getOrNull(2) != profile.firmware.id.toString() && nowNs - lastConfigNs > 500_000_000L) {
            lastConfigNs = nowNs
            link.send(profile.firmware.line())
        }

        // Keepalive: repeat the current command when nothing was sent for one period,
        // so the ESP32 watchdog only watches the USB link, not the network.
        if (!paused && nowNs - lastUsbCmdNs >= 1_000_000_000L / tickRateHz) sendUsb(cmd, nowNs)

        if (nowNs - lastPingNs >= 200_000_000L) {
            lastPingNs = nowNs
            pingId = (pingId + 1) and 0xFFFF
            pingSentNs = nowNs
            link.send(LineProtocol.ping(pingId))
        }
    }

    /** USB read thread. */
    override fun onLine(line: String) {
        val f = LineProtocol.parse(line)
        if (f == null) {
            badLines++ // includes the ESP32 boot ROM text
            return
        }
        when (f[0]) {
            "H" -> hello = f
            "S" -> {
                status = f
                statusCount++
                if (paused && watchdogTripMs == null && f.getOrNull(1) == LineProtocol.STATE_FAILSAFE.toString()) {
                    watchdogTripMs = (SystemClock.elapsedRealtimeNanos() - pauseStartNs) / 1_000_000
                }
            }
            "P" -> if (f.getOrNull(1) == pingId.toString()) {
                val rtt = (SystemClock.elapsedRealtimeNanos() - pingSentNs) / 1e6
                synchronized(rttMs) {
                    rttMs.addLast(rtt)
                    if (rttMs.size > 50) rttMs.removeFirst()
                }
            }
            "E" -> configError = "ESP32 rejected the config, error ${f.getOrNull(1)} (see PROTOCOL.md)"
        }
    }

    override fun onLinkState(text: String, open: Boolean) {
        hello = null // the timer requests a new hello
        status = null
        configError = null
        usbText = text
    }

    // ---------------------------------------------------------------- notification

    private fun goForeground() {
        val nm = getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CHANNEL, "Bridge running", NotificationManager.IMPORTANCE_LOW))
        val open = PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        val n = Notification.Builder(this, CHANNEL)
            .setSmallIcon(android.R.drawable.stat_notify_sync)
            .setContentTitle("RC Sim Bridge is running")
            .setContentText("USB and network link active")
            .setContentIntent(open)
            .setOngoing(true)
            .build()
        if (Build.VERSION.SDK_INT >= 29) {
            val base = ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE
            val camera = Build.VERSION.SDK_INT >= 30 && ::video.isInitialized && video.enabled
            try {
                startForeground(1, n, if (camera) base or ServiceInfo.FOREGROUND_SERVICE_TYPE_CAMERA else base)
            } catch (e: SecurityException) {
                // Camera not allowed right now. Never let that stop the control link.
                Log.w(TAG, "no camera service type", e)
                startForeground(1, n, base)
            }
        } else {
            startForeground(1, n)
        }
    }

    companion object {
        const val ACTION_CONNECT = "io.github.rcsimbridge.CONNECT"
        private const val CHANNEL = "bridge"
        private const val PROFILE_FILE = "profile.json"
        private const val TAG = "RcSimBridge"
    }
}
