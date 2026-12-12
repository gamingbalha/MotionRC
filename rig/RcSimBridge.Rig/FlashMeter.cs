namespace RcSimBridge.Rig;

/// <summary>
/// Measures the whole delay from light to screen. The window switches between black and white, the phone films it,
/// and this class finds the moment the switch shows up in the video. The PC's own screen delay is included once,
/// exactly as when you look at a real scene through the phone.
/// </summary>
internal sealed class FlashMeter(Func<int, int> random)
{
    private const double MinContrast = 25; // of 255: below this the camera does not see the window
    private bool waiting;
    private long switchedUs, nextUs;
    private double level = -1; // newest brightness in the video
    private readonly double[] settled = [-1, -1]; // brightness just before leaving black, white
    private readonly List<double> samplesMs = [];

    public bool White { get; private set; }
    public IReadOnlyList<double> SamplesMs => samplesMs;
    public int Missed { get; private set; }

    /// <summary>True when the window must switch color now. Draw it, then call <see cref="Switched"/>.</summary>
    public bool Due(long nowUs) => nowUs >= nextUs;

    public void Switched(long nowUs)
    {
        if (waiting && Contrast >= MinContrast) Missed++;
        settled[White ? 1 : 0] = level;
        White = !White;
        switchedUs = nowUs;
        // Random, so the delay cannot lock onto the camera's frame rate. Slower than 3 flashes per second,
        // the usual limit for people with photosensitive epilepsy.
        nextUs = nowUs + (700 + random(400)) * 1000L;
        waiting = true;
    }

    public double Contrast => settled[0] < 0 || settled[1] < 0 ? 0 : settled[1] - settled[0];

    /// <summary>Call when a video picture is on the screen. <paramref name="brightness"/> is 0..255.</summary>
    public void Shown(double brightness, long nowUs)
    {
        level = brightness;
        if (!waiting || Contrast < MinContrast) return;
        var middle = (settled[0] + settled[1]) / 2;
        if (White ? brightness < middle : brightness > middle) return;
        waiting = false;
        samplesMs.Add((nowUs - switchedUs) / 1000.0);
    }

    /// <summary>Average brightness of the middle of the picture.</summary>
    public static double Brightness(Picture p)
    {
        long sum = 0;
        var n = 0;
        for (var y = p.Height * 2 / 5; y < p.Height * 3 / 5; y += 4)
        for (var x = p.Width * 2 / 5; x < p.Width * 3 / 5; x += 4)
        {
            sum += p.Data[y * p.Stride + x];
            n++;
        }
        return n == 0 ? 0 : (double)sum / n;
    }

    public string Report()
    {
        if (samplesMs.Count == 0) return "no measurement yet";
        var s = samplesMs.Order().ToArray();
        return $"median {s[s.Length / 2]:F0} ms | min {s[0]:F0} | max {s[^1]:F0} | {s.Length} samples, {Missed} missed";
    }
}
