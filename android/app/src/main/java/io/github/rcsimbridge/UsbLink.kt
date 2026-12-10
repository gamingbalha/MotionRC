package io.github.rcsimbridge

import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.hardware.usb.UsbManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import com.hoho.android.usbserial.driver.UsbSerialPort
import com.hoho.android.usbserial.driver.UsbSerialProber
import com.hoho.android.usbserial.util.SerialInputOutputManager
import java.io.IOException

/**
 * USB serial link to the ESP32, as text lines. Not tied to the activity,
 * so it can move into the foreground service in Phase 2.
 */
class UsbLink(
    private val context: Context,
    private val baud: Int,
    private val listener: Listener,
) : SerialInputOutputManager.Listener {

    interface Listener {
        /** Called on the USB read thread. */
        fun onLine(line: String)

        /** Called on any thread. */
        fun onLinkState(text: String, open: Boolean)
    }

    private val usb = context.getSystemService(Context.USB_SERVICE) as UsbManager
    private val mainThread = Handler(Looper.getMainLooper())
    private val rx = StringBuilder()
    private var port: UsbSerialPort? = null
    private var io: SerialInputOutputManager? = null

    val isOpen: Boolean
        @Synchronized get() = port != null

    private val receiver = object : BroadcastReceiver() {
        override fun onReceive(c: Context, intent: Intent) {
            when (intent.action) {
                ACTION_PERMISSION ->
                    if (intent.getBooleanExtra(UsbManager.EXTRA_PERMISSION_GRANTED, false)) {
                        connect()
                    } else {
                        listener.onLinkState("USB permission denied", false)
                    }
                UsbManager.ACTION_USB_DEVICE_DETACHED -> close("USB device unplugged")
            }
        }
    }

    fun register() {
        val filter = IntentFilter(ACTION_PERMISSION).apply { addAction(UsbManager.ACTION_USB_DEVICE_DETACHED) }
        if (Build.VERSION.SDK_INT >= 33) {
            context.registerReceiver(receiver, filter, Context.RECEIVER_NOT_EXPORTED)
        } else {
            context.registerReceiver(receiver, filter)
        }
    }

    fun unregister() {
        close("Closed")
        context.unregisterReceiver(receiver)
    }

    @Synchronized
    fun connect() {
        if (port != null) return
        // The default prober knows CP210x and CH34x by VID/PID and finds CDC devices (ESP32-S3) by interface type.
        val driver = UsbSerialProber.getDefaultProber().findAllDrivers(usb).firstOrNull()
        if (driver == null) {
            listener.onLinkState("No USB serial device found", false)
            return
        }
        if (!usb.hasPermission(driver.device)) {
            // Explicit intent (package set) + FLAG_MUTABLE: required on Android 12+ / 14+.
            val intent = Intent(ACTION_PERMISSION).setPackage(context.packageName)
            val flags = if (Build.VERSION.SDK_INT >= 31) PendingIntent.FLAG_MUTABLE else 0
            usb.requestPermission(driver.device, PendingIntent.getBroadcast(context, 0, intent, flags))
            listener.onLinkState("Waiting for USB permission", false)
            return
        }
        val connection = usb.openDevice(driver.device)
        if (connection == null) {
            listener.onLinkState("Opening the USB device failed", false)
            return
        }
        val p = driver.ports[0]
        try {
            p.open(connection)
            p.setParameters(baud, 8, UsbSerialPort.STOPBITS_1, UsbSerialPort.PARITY_NONE)
            // Classic ESP32 DevKits wire DTR/RTS to the auto-reset circuit (EN and IO0).
            // RTS on with DTR off pulls EN low = reset. So clear RTS first, then DTR.
            try {
                p.setRTS(false)
                p.setDTR(false)
            } catch (_: UnsupportedOperationException) {
                // Driver without control lines: nothing to reset either.
            }
        } catch (e: IOException) {
            try {
                p.close()
            } catch (_: IOException) {
            }
            listener.onLinkState("Opening the port failed: ${e.message}", false)
            return
        }
        port = p
        rx.setLength(0)
        io = SerialInputOutputManager(p, this).also { it.start() }
        val d = driver.device
        listener.onLinkState(
            "Connected: ${driver.javaClass.simpleName} (VID %04X PID %04X)".format(d.vendorId, d.productId),
            true,
        )
    }

    @Synchronized
    fun close(reason: String) {
        if (port == null) return
        io?.stop()
        io = null
        try {
            port?.close()
        } catch (_: IOException) {
        }
        port = null
        listener.onLinkState(reason, false)
    }

    /** Sends one framed line. Returns false if not connected or the write failed. */
    @Synchronized
    fun send(line: String): Boolean {
        val p = port ?: return false
        return try {
            p.write(line.toByteArray(Charsets.ISO_8859_1), WRITE_TIMEOUT_MS)
            true
        } catch (_: IOException) {
            false
        }
    }

    override fun onNewData(data: ByteArray) {
        rx.append(String(data, Charsets.ISO_8859_1))
        while (true) {
            val end = rx.indexOf("\n")
            if (end < 0) break
            val line = rx.substring(0, end)
            rx.delete(0, end + 1)
            listener.onLine(line)
        }
        if (rx.length > MAX_LINE) rx.setLength(0) // garbage without newline
    }

    override fun onRunError(e: Exception) {
        // Runs on the read thread. Closing here could deadlock with a close() on the main thread
        // that holds the lock and waits for this thread, so hand it to the main thread.
        mainThread.post { close("USB error: ${e.message}") }
    }

    companion object {
        private const val ACTION_PERMISSION = "io.github.rcsimbridge.USB_PERMISSION"
        private const val WRITE_TIMEOUT_MS = 100
        private const val MAX_LINE = 256
    }
}
