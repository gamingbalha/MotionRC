package io.github.rcsimbridge

import android.content.Context
import android.hardware.Sensor
import android.hardware.SensorEvent
import android.hardware.SensorEventListener
import android.hardware.SensorManager
import android.os.Handler
import android.os.HandlerThread
import android.os.SystemClock

/**
 * Motion sensors -> IMU packets (PROTOCOL.md 2.2), on its own thread.
 * The phone sends raw values in its own axes. Everything else (gravity, car axes, filter) happens on the PC.
 */
class ImuSender(context: Context, private val active: () -> Boolean, private val send: (ByteArray) -> Unit) : SensorEventListener {

    private val manager = context.getSystemService(SensorManager::class.java)
    private val thread = HandlerThread("imu").apply { start() }
    private val averager = ImuAverager()
    private var seq = 0
    private val missing: List<String>

    @Volatile var sent = 0
        private set

    /** What this phone does not have, or null. */
    val problem: String?
        get() = if (missing.isEmpty()) null else "phone has no ${missing.joinToString(", ")}"

    init {
        val handler = Handler(thread.looper)
        missing = SENSORS.filterNot { (type, _) ->
            val sensor = manager.getDefaultSensor(type)
            // Report latency 0: no batching, every value arrives at once.
            sensor != null && manager.registerListener(this, sensor, SAMPLE_US, 0, handler)
        }.map { it.second }
    }

    fun close() {
        manager.unregisterListener(this)
        thread.quitSafely()
    }

    override fun onSensorChanged(e: SensorEvent) {
        when (e.sensor.type) {
            Sensor.TYPE_GYROSCOPE -> averager.gyro(e.values)
            Sensor.TYPE_GAME_ROTATION_VECTOR -> averager.orientation(e.values)
            Sensor.TYPE_ACCELEROMETER -> {
                val nowUs = SystemClock.elapsedRealtimeNanos() / 1000
                // Same clock question as with camera frames: some devices stamp with the other clock.
                val sampleUs = VideoMath.captureUs(e.timestamp / 1000, System.nanoTime() / 1000, nowUs)
                val s = averager.accel(sampleUs, e.values) ?: return
                if (!active()) return
                send(UdpProtocol.imu(seq++, nowUs, s))
                sent++
            }
        }
    }

    override fun onAccuracyChanged(sensor: Sensor, accuracy: Int) {}

    private companion object {
        /** 200 Hz: the fastest rate Android 12+ allows without an extra permission. */
        const val SAMPLE_US = 5_000

        val SENSORS = listOf(
            Sensor.TYPE_ACCELEROMETER to "accelerometer",
            Sensor.TYPE_GYROSCOPE to "gyroscope",
            // Fused from accelerometer and gyroscope. Without the compass: motors and the car's metal disturb it.
            Sensor.TYPE_GAME_ROTATION_VECTOR to "orientation sensor",
        )
    }
}

/** One IMU packet's values. Phone axes: x right, y up, z out of the screen (phone upright). */
class ImuSample(val sampleUs: Long, val accel: FloatArray, val gyro: FloatArray, val quat: FloatArray, val flags: Int)

/**
 * Averages the fast sensor values down to one sample per [periodUs]. Simply skipping values would turn
 * fast motor vibration into a false slow movement (aliasing). No Android classes, unit tested on the PC.
 */
class ImuAverager(private val periodUs: Long = 10_000) {
    private val accel = Mean()
    private val gyro = Mean()
    private val quat = floatArrayOf(0f, 0f, 0f, 1f)
    private var flags = 0
    private var timeSum = 0L
    private var dueUs = 0L

    fun gyro(v: FloatArray) {
        gyro.add(v)
        flags = flags or 1
    }

    fun orientation(v: FloatArray) {
        v.copyInto(quat, 0, 0, 4) // x, y, z, w
        flags = flags or 2
    }

    /** Returns a sample when one is due. Its time is the mean time of the averaged values. */
    fun accel(timeUs: Long, v: FloatArray): ImuSample? {
        if (dueUs == 0L || Math.abs(timeUs - dueUs) > 10 * periodUs) dueUs = timeUs + periodUs // start, or after a pause
        accel.add(v)
        timeSum += timeUs
        if (timeUs < dueUs - periodUs / 10) return null // a little early is fine: sensor timing jitters
        dueUs += periodUs
        if (dueUs <= timeUs) dueUs = timeUs + periodUs // the sensor is slower than the period
        val t = timeSum / accel.count
        timeSum = 0
        return ImuSample(t, accel.take(), gyro.take(), quat.copyOf(), flags)
    }

    private class Mean {
        private val sum = FloatArray(3)
        private var last = FloatArray(3)
        var count = 0
            private set

        fun add(v: FloatArray) {
            for (i in 0..2) sum[i] += v[i]
            count++
        }

        /** The mean since the last call, or the previous one if nothing new came. */
        fun take(): FloatArray {
            if (count > 0) last = FloatArray(3) { sum[it] / count }
            sum.fill(0f)
            count = 0
            return last
        }
    }
}
