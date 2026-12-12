package io.github.rcsimbridge

import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.util.AttributeSet
import android.view.View

/** Bar above the ESC µs slider: where the profile expects forward, neutral and brake / reverse. */
class ZoneBar(context: Context, attrs: AttributeSet?) : View(context, attrs) {

    private var lo = 0
    private var hi = 0
    private var center = 0
    private var forwardAbove = true
    private val fill = Paint()
    private val text = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        color = 0xFFFFFFFF.toInt()
        textSize = 12 * resources.displayMetrics.scaledDensity
    }

    fun set(range: IntRange, centerUs: Int, forwardAboveCenter: Boolean, padStart: Int, padEnd: Int) {
        lo = range.first
        hi = range.last
        center = centerUs
        forwardAbove = forwardAboveCenter
        setPadding(padStart, 0, padEnd, 0) // match the slider so the bar lines up with its thumb
        invalidate()
    }

    private fun x(us: Int) = paddingLeft + (us - lo).toFloat() / (hi - lo) * (width - paddingLeft - paddingRight)

    override fun onDraw(canvas: Canvas) {
        if (hi <= lo) return
        val h = height.toFloat()
        val barTop = h * 0.55f
        val xc = x(center.coerceIn(lo, hi))
        fill.color = if (forwardAbove) BRAKE else FORWARD
        canvas.drawRect(x(lo), barTop, xc, h, fill)
        fill.color = if (forwardAbove) FORWARD else BRAKE
        canvas.drawRect(xc, barTop, x(hi), h, fill)
        fill.color = 0xFFFFFFFF.toInt()
        canvas.drawRect(xc - 3, barTop, xc + 3, h, fill)

        // Numbers above the bar, zone names inside it (only where they fit).
        val y = barTop - 6
        canvas.drawText("$lo", x(lo), y, text)
        val c = "$center"
        canvas.drawText(c, xc - text.measureText(c) / 2, y, text)
        val r = "$hi"
        canvas.drawText(r, x(hi) - text.measureText(r), y, text)
        val yIn = h - (h - barTop - text.textSize) / 2 - 4
        label(if (forwardAbove) "brake / reverse" else "forward", x(lo), xc, yIn, canvas)
        label(if (forwardAbove) "forward" else "brake / reverse", xc, x(hi), yIn, canvas)
    }

    private fun label(s: String, from: Float, to: Float, y: Float, canvas: Canvas) {
        val w = text.measureText(s)
        if (w + 8 < to - from) canvas.drawText(s, (from + to - w) / 2, y, text)
    }

    private companion object {
        const val FORWARD = 0xFF2E7D32.toInt()
        const val BRAKE = 0xFFE65100.toInt()
    }
}
