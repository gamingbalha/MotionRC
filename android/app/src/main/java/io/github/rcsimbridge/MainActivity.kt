package io.github.rcsimbridge

import android.Manifest
import android.app.Activity
import android.content.ComponentName
import android.content.Intent
import android.content.ServiceConnection
import android.content.pm.PackageManager
import android.hardware.usb.UsbManager
import android.net.ConnectivityManager
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.SystemClock
import android.widget.Button
import android.widget.CompoundButton
import android.widget.SeekBar
import android.widget.TextView
import android.widget.Toast
import java.net.Inet4Address
import java.util.Locale

/**
 * Debug screen. All work happens in BridgeService. This only shows its state
 * and passes on the manual test values.
 */
class MainActivity : Activity() {

    private var bridge: BridgeService? = null
    private val ui = Handler(Looper.getMainLooper())

    private lateinit var tvProfile: TextView
    private lateinit var tvNetwork: TextView
    private lateinit var tvUsb: TextView
    private lateinit var tvFirmware: TextView
    private lateinit var tvState: TextView
    private lateinit var tvStats: TextView
    private lateinit var tvWatchdog: TextView
    private lateinit var tvVideo: TextView
    private lateinit var btnConnect: Button
    private lateinit var swManual: CompoundButton
    private lateinit var swVideo: CompoundButton
    private lateinit var swPause: CompoundButton
    private lateinit var sbSteer: SeekBar
    private lateinit var sbThrottle: SeekBar
    private lateinit var sbBrake: SeekBar
    private lateinit var sbEsc: SeekBar
    private lateinit var escZones: ZoneBar
    private var cmd = NetControl.NEUTRAL // manual command, changed only by drive()
    private var escFw: FirmwareConfig? = null // profile the ESC µs slider is set up for

    // UI rate calculation
    private var lastRenderNs = 0L
    private var lastCmdSent = 0
    private var lastStatusCount = 0
    private var lastControlRx = 0
    private var lastImuSent = 0

    private val connection = object : ServiceConnection {
        override fun onServiceConnected(name: ComponentName, binder: IBinder) {
            bridge = (binder as BridgeService.LocalBinder).service
            swVideo.isChecked = bridge?.video?.enabled == true // still on if only the activity was closed
        }

        override fun onServiceDisconnected(name: ComponentName) {
            bridge = null
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_main)
        tvProfile = findViewById(R.id.profile)
        tvNetwork = findViewById(R.id.network)
        tvUsb = findViewById(R.id.usb)
        tvFirmware = findViewById(R.id.firmware)
        tvState = findViewById(R.id.state)
        tvStats = findViewById(R.id.stats)
        tvWatchdog = findViewById(R.id.watchdog)
        tvVideo = findViewById(R.id.video)
        btnConnect = findViewById(R.id.connect)
        swManual = findViewById(R.id.manual)
        swVideo = findViewById(R.id.videoSwitch)
        swPause = findViewById(R.id.pause)
        sbSteer = findViewById(R.id.steer)
        sbThrottle = findViewById(R.id.throttle)
        sbBrake = findViewById(R.id.brake)
        sbEsc = findViewById(R.id.escUs)
        escZones = findViewById(R.id.escZones)

        if (Build.VERSION.SDK_INT >= 33 &&
            checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) {
            requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), 1) // for the "running" notification
        }

        startBridge(connect = intent?.action == UsbManager.ACTION_USB_DEVICE_ATTACHED)
        bindService(Intent(this, BridgeService::class.java), connection, 0)

        btnConnect.setOnClickListener {
            val b = bridge
            if (b != null && b.link.isOpen) b.link.close("Disconnected") else startBridge(connect = true)
        }
        findViewById<Button>(R.id.stop).setOnClickListener {
            unbindService(connection)
            bridge = null
            stopService(Intent(this, BridgeService::class.java))
            finish()
        }
        swManual.setOnCheckedChangeListener { _, on -> setManual(on) }
        swVideo.setOnCheckedChangeListener { _, on -> setVideo(on) }
        swPause.setOnCheckedChangeListener { _, on -> bridge?.setPaused(on) }
        findViewById<Button>(R.id.neutral).setOnClickListener { resetSliders() }
        sbSteer.setOnSeekBarChangeListener(slider { v -> drive(cmd.copy(steer = v - 1000)) })
        sbThrottle.setOnSeekBarChangeListener(slider { v -> drive(cmd.copy(throttle = v, fullRange = false)) })
        sbBrake.setOnSeekBarChangeListener(slider { v ->
            // Full range belongs to the ESC pulse slider only: leaving it drops its throttle.
            drive(cmd.copy(throttle = if (cmd.fullRange) 0 else cmd.throttle, brake = v, fullRange = false))
        })
        sbEsc.setOnSeekBarChangeListener(slider { v ->
            escFw?.let { drive(it.commandForEscUs(it.throttle.minUs + v, cmd.steer)) }
        })
        setManual(false)
    }

    private fun startBridge(connect: Boolean) {
        val i = Intent(this, BridgeService::class.java)
        if (connect) i.action = BridgeService.ACTION_CONNECT
        startForegroundService(i)
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        if (intent.action == UsbManager.ACTION_USB_DEVICE_ATTACHED) startBridge(connect = true)
    }

    private fun setVideo(on: Boolean) {
        val b = bridge ?: return
        if (on && checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) {
            swVideo.isChecked = false // the answer turns it on
            requestPermissions(arrayOf(Manifest.permission.CAMERA), REQUEST_CAMERA)
        } else if (on != b.video.enabled) {
            b.setVideo(on)
        }
    }

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<String>, results: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, results)
        if (requestCode != REQUEST_CAMERA) return
        if (results.firstOrNull() == PackageManager.PERMISSION_GRANTED) {
            swVideo.isChecked = true
        } else {
            Toast.makeText(this, "Video needs the camera permission (Android settings, Apps)", Toast.LENGTH_LONG).show()
        }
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
        if (bridge != null) unbindService(connection)
        super.onDestroy()
    }

    private fun setManual(on: Boolean) {
        if (!on) resetSliders()
        bridge?.setManual(on)
        sbSteer.isEnabled = on
        sbThrottle.isEnabled = on
        sbBrake.isEnabled = on
        sbEsc.isEnabled = on
    }

    private fun resetSliders() = drive(NetControl.NEUTRAL)

    /** The only place that changes the manual command. Moves all sliders to match it. */
    private fun drive(c: UdpProtocol.Control) {
        cmd = c
        bridge?.manual = c
        sbSteer.progress = c.steer + 1000
        sbThrottle.progress = if (c.fullRange) 0 else c.throttle // full range is not on the throttle slider's scale
        sbBrake.progress = c.brake
        findViewById<TextView>(R.id.steerLabel).text = "Steering: ${sbSteer.progress - 1000}"
        findViewById<TextView>(R.id.throttleLabel).text = "Throttle: ${sbThrottle.progress}"
        findViewById<TextView>(R.id.brakeLabel).text = "Brake: ${sbBrake.progress}"
        val fw = escFw ?: return
        val us = fw.escUs(c)
        sbEsc.progress = us - fw.throttle.minUs
        val zone = when {
            c.brake > 0 -> "brake / reverse"
            us == fw.throttle.centerUs -> "neutral"
            c.fullRange && c.throttle > 10 * fw.maxThrottlePct -> "forward, ABOVE the ${fw.maxThrottlePct} % limit"
            else -> "forward"
        }
        findViewById<TextView>(R.id.escLabel).text = "ESC pulse (no throttle limit!): $us µs, profile expects $zone"
    }

    private fun slider(onValue: (Int) -> Unit) = object : SeekBar.OnSeekBarChangeListener {
        override fun onProgressChanged(sb: SeekBar, progress: Int, fromUser: Boolean) {
            if (fromUser) onValue(progress) // drive() moves the sliders too, that must not drive again
        }

        override fun onStartTrackingTouch(sb: SeekBar) {}
        override fun onStopTrackingTouch(sb: SeekBar) {}
    }

    private val refresh = object : Runnable {
        override fun run() {
            bridge?.let { render(it) }
            ui.postDelayed(this, 250)
        }
    }

    private fun render(b: BridgeService) {
        val now = SystemClock.elapsedRealtimeNanos()
        val dt = (now - lastRenderNs) / 1e9
        val cmdRate = (b.cmdSent - lastCmdSent) / dt
        val statusRate = (b.statusCount - lastStatusCount) / dt
        val controlRate = (b.net.rx - lastControlRx) / dt
        val imuRate = (b.imu.sent - lastImuSent) / dt
        lastRenderNs = now
        lastCmdSent = b.cmdSent
        lastStatusCount = b.statusCount
        lastControlRx = b.net.rx
        lastImuSent = b.imu.sent

        val p = b.profile
        if (p.firmware != escFw) setupEscSlider(p.firmware)
        tvProfile.text = "Profile: ${p.name} | max throttle ${p.firmware.maxThrottlePct} % | " +
            "net timeout ${p.netTimeoutMs} ms" + if (b.net.configId != 0L) " (from PC)" else " (stored / bundled)"

        val net = b.net
        val state = if (b.manualEnabled) "MANUAL TEST" else net.state(now / 1_000_000).name
        tvNetwork.text = (b.udpError ?: "Listening on ${ipAddresses()} port ${UdpProtocol.PORT}") +
            "\nmDNS: ${b.nsdName ?: "registering..."}" +
            "\nController: ${net.owner ?: "none"}" +
            "\nNetwork: $state" + (if (net.latched) " | THROTTLE LATCHED (release pedal)" else "") +
            "\nControl ${fmt(controlRate)} /s | max gap ${b.lastMaxGapMs} ms | lost ${net.lost} | late ${net.old}" +
            " | ignored ${net.ignored} | bad ${b.badPackets}" +
            "\nMotion sensors: ${b.imu.problem ?: "${fmt(imuRate)} /s sent"}" +
            (if (b.configRejected) "\nLast config from the PC was REJECTED (see logcat)" else "")

        tvUsb.text = "USB: ${b.usbText}"
        btnConnect.text = if (b.link.isOpen) "Disconnect" else "Connect"

        val h = b.hello
        tvFirmware.text = if (h == null || h.size < 6) {
            "Firmware: no hello yet"
        } else {
            val versionNote = if (h[1] == LineProtocol.VERSION.toString()) "" else "  PROTOCOL MISMATCH, not driving"
            "Firmware ${h[2]} on ${h[3]}, protocol ${h[1]}$versionNote\n" +
                "Last reset: ${resetReason(h[4])} | uptime at hello: ${fmt(h[5].toDouble() / 1000)} s"
        }

        val s = b.status
        tvState.text = if (s == null || s.size < 8) {
            "ESP32: no status"
        } else {
            val esp = LineProtocol.STATE_NAMES.getOrElse(s[1].toIntOrNull() ?: -1) { "?" }
            val cfg = if (s[2] == p.firmware.id.toString()) "config OK" else "config ${s[2]} (sending ours)"
            val age = if (s[7] == "65535") "none" else "${s[7]} ms ago"
            "ESP32: $esp | $cfg\nSteering ${s[3]} µs | ESC ${s[4]} µs | last command $age" +
                (b.configError?.let { "\n$it" } ?: "")
        }

        val rtt = b.rttSnapshot()
        val rttText = if (rtt.isEmpty()) {
            "-"
        } else {
            "${fmt(rtt.last())} / ${fmt(rtt.min())} / ${fmt(rtt.average())} / ${fmt(rtt.max())} ms"
        }
        tvStats.text = "USB commands:    ${fmt(cmdRate)} /s\n" +
            "ESP32 status:    ${fmt(statusRate)} /s\n" +
            "ESP32 rx ok/err: ${s?.getOrNull(5) ?: "-"} / ${s?.getOrNull(6) ?: "-"}\n" +
            "Phone bad lines: ${b.badLines}\n" +
            "USB RTT last/min/avg/max: $rttText"

        tvVideo.text = "Video: ${b.video.describe()}"

        val trip = b.watchdogTripMs
        tvWatchdog.text = when {
            !b.paused -> ""
            trip == null -> "Commands paused, waiting for FAILSAFE..."
            else -> "FAILSAFE seen $trip ms after pausing " +
                "(watchdog ${p.firmware.watchdogMs} ms + up to 100 ms status interval + USB)"
        }
    }

    private fun setupEscSlider(fw: FirmwareConfig) {
        escFw = fw
        val range = fw.throttle.minUs..fw.throttle.maxUs
        sbEsc.max = range.last - range.first
        escZones.set(range, fw.throttle.centerUs, !fw.throttle.reverse, sbEsc.paddingLeft, sbEsc.paddingRight)
        resetSliders() // a new profile can move the range: start again from neutral
    }

    private fun ipAddresses(): String {
        val cm = getSystemService(ConnectivityManager::class.java)
        val ips = cm.getLinkProperties(cm.activeNetwork)?.linkAddresses
            ?.map { it.address }?.filterIsInstance<Inet4Address>()?.map { it.hostAddress }
        return if (ips.isNullOrEmpty()) "(no network)" else ips.joinToString(", ")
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

    private companion object {
        const val REQUEST_CAMERA = 2
    }
}
