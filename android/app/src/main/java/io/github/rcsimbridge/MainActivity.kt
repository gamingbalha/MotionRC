package io.github.rcsimbridge

import android.app.Activity
import android.content.Intent
import android.hardware.usb.UsbManager
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.widget.Button
import android.widget.CompoundButton
import android.widget.SeekBar
import android.widget.TextView
import java.util.Locale
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledExecutorService
import java.util.concurrent.TimeUnit

/**
 * Phase 1 debug screen: USB link to the ESP32, status, latency, manual test sliders.
 * Threads: UI thread, one sender thread (all USB writes), the USB read thread.
 */
class MainActivity : Activity(), UsbLink.Listener {

    private lateinit var profile: Profile
    private lateinit var link: UsbLink
    private lateinit var sender: ScheduledExecutorService
    private val ui = Handler(Looper.getMainLooper())

    private lateinit var tvUsb: TextView
    private lateinit var tvFirmware: TextView
    private lateinit var tvState: TextView
    private lateinit var tvStats: TextView
    private lateinit var tvWatchdog: TextView
    private lateinit var btnConnect: Button
    private lateinit var swManual: CompoundButton
    private lateinit var swPause: CompoundButton
    private lateinit var sbSteer: SeekBar
    private lateinit var sbThrottle: SeekBar
    private lateinit var sbBrake: SeekBar

    // Written by the UI thread, read by the sender thread.
    @Volatile private var manualEnabled = false
    @Volatile private var paused = false
    @Volatile private var pauseStartNs = 0L
    @Volatile private var steer = 0
    @Volatile private var throttle = 0
    @Volatile private var brake = 0

    // Written by the USB read thread.
    @Volatile private var hello: List<String>? = null
    @Volatile private var status: List<String>? = null
    @Volatile private var configError: String? = null
    @Volatile private var badLines = 0
    @Volatile private var statusCount = 0
    @Volatile private var watchdogTripMs: Long? = null

    // Written by the sender thread.
    @Volatile private var cmdSent = 0
    @Volatile private var pingId = 0
    @Volatile private var pingSentNs = 0L
    private var lastPingNs = 0L
    private var lastConfigNs = 0L
    private var lastHelloRequestNs = 0L

    private val rttMs = ArrayDeque<Double>() // guarded by itself

    // UI rate calculation.
    private var lastRenderNs = 0L
    private var lastCmdSent = 0
    private var lastStatusCount = 0

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_main)
        tvUsb = findViewById(R.id.usb)
        tvFirmware = findViewById(R.id.firmware)
        tvState = findViewById(R.id.state)
        tvStats = findViewById(R.id.stats)
        tvWatchdog = findViewById(R.id.watchdog)
        btnConnect = findViewById(R.id.connect)
        swManual = findViewById(R.id.manual)
        swPause = findViewById(R.id.pause)
        sbSteer = findViewById(R.id.steer)
        sbThrottle = findViewById(R.id.throttle)
        sbBrake = findViewById(R.id.brake)

        profile = Profile.parse(assets.open("default.json").bufferedReader().use { it.readText() })
        findViewById<TextView>(R.id.profile).text =
            "Profile: ${profile.name} (config id ${profile.firmware.id}, max throttle ${profile.firmware.maxThrottlePct} %)"

        link = UsbLink(this, profile.baud, this)
        link.register()

        btnConnect.setOnClickListener { if (link.isOpen) link.close("Disconnected") else link.connect() }
        swManual.setOnCheckedChangeListener { _, on -> setManual(on) }
        swPause.setOnCheckedChangeListener { _, on ->
            watchdogTripMs = null
            pauseStartNs = SystemClock.elapsedRealtimeNanos()
            paused = on
        }
        findViewById<Button>(R.id.neutral).setOnClickListener { resetSliders() }
        sbSteer.setOnSeekBarChangeListener(slider { steer = it - 1000 })
        sbThrottle.setOnSeekBarChangeListener(slider { throttle = it })
        sbBrake.setOnSeekBarChangeListener(slider { brake = it })
        setManual(false)

        val periodUs = 1_000_000L / profile.controlRateHz
        sender = Executors.newSingleThreadScheduledExecutor()
        // An exception would silently cancel a fixed-rate task forever, so catch it here.
        sender.scheduleAtFixedRate({
            try {
                tick()
            } catch (e: Exception) {
                android.util.Log.e("RcSimBridge", "sender tick failed", e)
            }
        }, 0, periodUs, TimeUnit.MICROSECONDS)

        if (intent?.action == UsbManager.ACTION_USB_DEVICE_ATTACHED) link.connect()
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        if (intent.action == UsbManager.ACTION_USB_DEVICE_ATTACHED) link.connect()
    }

    override fun onStart() {
        super.onStart()
        ui.post(refresh)
    }

    override fun onStop() {
        // Safety: the sliders only drive while the screen is visible.
        swManual.isChecked = false
        ui.removeCallbacks(refresh)
        super.onStop()
    }

    override fun onDestroy() {
        sender.shutdownNow()
        link.unregister()
        super.onDestroy()
    }

    private fun setManual(on: Boolean) {
        if (!on) resetSliders()
        manualEnabled = on
        sbSteer.isEnabled = on
        sbThrottle.isEnabled = on
        sbBrake.isEnabled = on
    }

    private fun resetSliders() {
        sbSteer.progress = 1000
        sbThrottle.progress = 0
        sbBrake.progress = 0
        steer = 0
        throttle = 0
        brake = 0
        renderSliderLabels()
    }

    private fun slider(onValue: (Int) -> Unit) = object : SeekBar.OnSeekBarChangeListener {
        override fun onProgressChanged(sb: SeekBar, progress: Int, fromUser: Boolean) {
            onValue(progress)
            renderSliderLabels()
        }

        override fun onStartTrackingTouch(sb: SeekBar) {}
        override fun onStopTrackingTouch(sb: SeekBar) {}
    }

    /** Sender thread, at control_rate_hz. The only place that writes to USB. */
    private fun tick() {
        if (!link.isOpen) return
        val now = SystemClock.elapsedRealtimeNanos()

        // Ask for the hello until it arrives. The leading newline ends any half line in the ESP32's buffer.
        val h = hello
        if (h == null) {
            if (now - lastHelloRequestNs >= 1_000_000_000L) {
                lastHelloRequestNs = now
                link.send("\n" + LineProtocol.version())
            }
            return
        }
        // Never drive firmware that speaks another protocol version.
        if (h.getOrNull(1) != LineProtocol.VERSION.toString()) return

        // Config: (re)send whenever the ESP32 reports another id. After a reset it reports 0.
        val st = status
        if (st != null && st.getOrNull(2) != profile.firmware.id.toString() && now - lastConfigNs > 500_000_000L) {
            lastConfigNs = now
            link.send(profile.firmware.line())
        }

        if (!paused) {
            val line = if (manualEnabled) {
                LineProtocol.command(steer, throttle, brake)
            } else {
                LineProtocol.command(0, 0, 0)
            }
            if (link.send(line)) cmdSent++
        }

        if (now - lastPingNs >= 200_000_000L) {
            lastPingNs = now
            pingId = (pingId + 1) and 0xFFFF
            pingSentNs = now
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
        hello = null // the sender thread requests a new hello
        status = null
        configError = null
        ui.post {
            tvUsb.text = "USB: $text"
            btnConnect.text = if (open) "Disconnect" else "Connect"
        }
    }

    private val refresh = object : Runnable {
        override fun run() {
            render()
            ui.postDelayed(this, 250)
        }
    }

    private fun render() {
        val now = SystemClock.elapsedRealtimeNanos()
        val dt = (now - lastRenderNs) / 1e9
        val cmdRate = (cmdSent - lastCmdSent) / dt
        val statusRate = (statusCount - lastStatusCount) / dt
        lastRenderNs = now
        lastCmdSent = cmdSent
        lastStatusCount = statusCount

        val h = hello
        tvFirmware.text = if (h == null || h.size < 6) {
            "Firmware: no hello yet"
        } else {
            val versionNote = if (h[1] == LineProtocol.VERSION.toString()) "" else "  PROTOCOL MISMATCH, not driving"
            "Firmware ${h[2]} on ${h[3]}, protocol ${h[1]}$versionNote\n" +
                "Last reset: ${resetReason(h[4])} | uptime at hello: ${fmt(h[5].toDouble() / 1000)} s"
        }

        val s = status
        tvState.text = if (s == null || s.size < 8) {
            "ESP32: no status"
        } else {
            val state = LineProtocol.STATE_NAMES.getOrElse(s[1].toIntOrNull() ?: -1) { "?" }
            val cfg = if (s[2] == profile.firmware.id.toString()) "config OK" else "config ${s[2]} (sending ours)"
            val age = if (s[7] == "65535") "none" else "${s[7]} ms ago"
            "ESP32: $state | $cfg\nSteering ${s[3]} µs | ESC ${s[4]} µs | last command $age" +
                (configError?.let { "\n$it" } ?: "")
        }

        val rtt = synchronized(rttMs) { rttMs.toList() }
        val rttText = if (rtt.isEmpty()) {
            "-"
        } else {
            "${fmt(rtt.last())} / ${fmt(rtt.min())} / ${fmt(rtt.average())} / ${fmt(rtt.max())} ms"
        }
        tvStats.text = "Commands sent:  ${fmt(cmdRate)} /s\n" +
            "Status recv:    ${fmt(statusRate)} /s\n" +
            "ESP32 rx ok/err: ${s?.getOrNull(5) ?: "-"} / ${s?.getOrNull(6) ?: "-"}\n" +
            "Phone bad lines: $badLines\n" +
            "USB RTT last/min/avg/max: $rttText"

        tvWatchdog.text = when {
            !paused -> ""
            watchdogTripMs == null -> "Commands paused, waiting for FAILSAFE..."
            else -> "FAILSAFE seen ${watchdogTripMs} ms after pausing " +
                "(watchdog ${profile.firmware.watchdogMs} ms + up to 100 ms status interval + USB)"
        }
    }

    private fun renderSliderLabels() {
        findViewById<TextView>(R.id.steerLabel).text = "Steering: $steer"
        findViewById<TextView>(R.id.throttleLabel).text = "Throttle: $throttle"
        findViewById<TextView>(R.id.brakeLabel).text = "Brake: $brake"
    }

    private fun fmt(v: Double) = String.format(Locale.ROOT, "%.1f", v)

    private fun resetReason(code: String) = when (code) {
        "1" -> "power on / EN pin"
        "3" -> "software"
        "4" -> "panic (crash)"
        "5", "6", "7" -> "watchdog"
        "9" -> "BROWNOUT (power supply too weak)"
        else -> "code $code"
    }
}
