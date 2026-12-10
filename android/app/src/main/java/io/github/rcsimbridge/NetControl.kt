package io.github.rcsimbridge

/**
 * The phone's network safety logic (PROTOCOL.md 2.3): session owner, packet order,
 * network watchdog and throttle latch. Pure logic with times in ms, so it is unit tested on the PC.
 * Called from the UDP thread and the timer thread, hence synchronized.
 */
class NetControl(@Volatile var timeoutMs: Long) {

    enum class State(val code: Int) { NO_CONTROLLER(0), DRIVING(1), NET_TIMEOUT(2) }

    var owner: Any? = null
        @Synchronized get
        private set
    var configId = 0L
        @Synchronized get
        private set
    var latched = true
        @Synchronized get
        private set
    var rx = 0
        private set
    var lost = 0
        private set
    var old = 0
        private set
    var ignored = 0
        private set

    private var lastSeq = 0
    private var seqValid = false
    private var hasControl = false
    private var lastControlMs = 0L
    private var last = NEUTRAL
    private var maxGapMs = 0L

    @Synchronized
    fun onConfig(from: Any, id: Long) {
        if (from != owner) {
            // A new controller starts from scratch: nothing to drive yet, throttle latched, its own stats.
            hasControl = false
            latched = true
            rx = 0
            lost = 0
            old = 0
        }
        owner = from
        configId = id
        seqValid = false
    }

    /** Returns true if the packet was accepted. */
    @Synchronized
    fun onControl(from: Any, seq: Int, c: UdpProtocol.Control, nowMs: Long): Boolean {
        if (owner == null || from != owner) {
            ignored++
            return false
        }
        if (seqValid) {
            val d = seq - lastSeq // Int arithmetic wraps: this is the signed 32 bit difference
            if (d <= 0) {
                old++
                return false
            }
            lost += d - 1
        }
        seqValid = true
        lastSeq = seq
        if (hasControl) {
            val gap = nowMs - lastControlMs
            maxGapMs = maxOf(maxGapMs, gap)
            if (gap >= timeoutMs) latched = true // the link was dead before this packet
        }
        hasControl = true
        lastControlMs = nowMs
        rx++
        last = c
        if (c.throttle == 0) latched = false
        return true
    }

    @Synchronized
    fun state(nowMs: Long): State = when {
        owner == null || !hasControl -> State.NO_CONTROLLER
        nowMs - lastControlMs >= timeoutMs -> State.NET_TIMEOUT
        else -> State.DRIVING
    }

    /** What the ESP32 should get now: neutral unless fresh packets arrive, throttle 0 while latched. */
    @Synchronized
    fun command(nowMs: Long): UdpProtocol.Control {
        if (state(nowMs) != State.DRIVING) {
            if (hasControl) latched = true
            return NEUTRAL
        }
        return if (latched) last.copy(throttle = 0) else last
    }

    @Synchronized
    fun latch() {
        latched = true
    }

    /** Largest gap between accepted packets since the last call. */
    @Synchronized
    fun takeMaxGapMs(): Long = maxGapMs.also { maxGapMs = 0 }

    companion object {
        val NEUTRAL = UdpProtocol.Control(0, 0, 0)
    }
}
