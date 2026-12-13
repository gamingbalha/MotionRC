using System.Numerics;

namespace RcSimBridge.Rig;

/// <summary>
/// Movement of the car as the driver feels it. Car axes: forward, left, up.
/// Surge, sway, heave in m/s² without gravity: positive = the car accelerates forward, to the left, up.
/// Pitch and roll in degrees against the resting position: positive = nose up, right side down. Yaw rate in degrees/s: positive = turning left.
/// </summary>
internal readonly record struct CarMotion(double Surge, double Sway, double Heave, double Pitch, double Roll, double YawRate)
{
    public CarMotion Map(CarMotion other, Func<double, double, double> f) => new(
        f(Surge, other.Surge), f(Sway, other.Sway), f(Heave, other.Heave), f(Pitch, other.Pitch), f(Roll, other.Roll), f(YawRate, other.YawRate));

    public CarMotion Scale(double k) => Map(default, (v, _) => v * k);
}

/// <summary>
/// Turns raw phone sensor values into motion for the rig: level calibration, gravity removal, car axes,
/// low-pass filter, limits, and a delay that matches the video. Fed by the network thread, read by the output thread.
/// </summary>
internal sealed class MotionProcessor(MotionMap map)
{
    private const double StaleUs = 200_000; // no sensor value for this long: fade out
    private const double FadeSeconds = 0.5;
    private const int LevelSamples = 100; // about 1 s

    // The phone's own orientation takes a steady acceleration for tilt within a second or two (measured on the truck:
    // false pitch of 1 degree, so surge stayed at -0.2 m/s² after speeding up). So the gyroscope alone carries "up",
    // and gravity corrects its drift only this slowly.
    // shortcut: fixed value, make it a setting if a phone's gyroscope drifts visibly.
    private const double GravitySeconds = 20;

    // At rest gravity is all the accelerometer sees, so it may correct quickly there. Measured on the truck, in m/s²:
    // at rest the smoothed acceleration moves less than 0.05, while driving at least 0.3.
    private const double GravitySecondsAtRest = 0.5;
    private const double RestUs = 500_000;

    private readonly Lock gate = new();
    private readonly List<Protocol.ImuData> still = [];
    private readonly List<(long TimeUs, CarMotion Value)> history = [];

    // Calibration, all in phone axes
    private bool level;
    private Vector3 forward, left, up, gyroBias;
    private Vector3 upNow, accelFast, accelSlow;
    private long movedUs; // last time the car was not at rest
    private float gravity;

    // Two equal first-order filters in a row: 12 dB per octave and, unlike sharper filters, no overshoot past the limits.
    private readonly double tauSeconds = Math.Sqrt(Math.Sqrt(2) - 1) / (2 * Math.PI * map.FilterHz);
    private CarMotion input, stage1, stage2;
    private long lastUs;
    private double fade;
    private CarMotion held; // last output before fading
    private long lastOutputUs;

    /// <summary>Why there is no motion, in words, or null.</summary>
    public string? Problem { get; private set; } = "no sensor data from the phone yet";

    /// <summary>Delay that the filter itself adds to slow movements. It counts as part of delay_ms.</summary>
    public double FilterDelayMs => 2 * tauSeconds * 1000;

    /// <summary>How long after the real movement the last output came, in ms. NaN without data.</summary>
    public double OutputAgeMs { get; private set; } = double.NaN;

    /// <summary>False when nothing moves because there is no data, and the fade is over.</summary>
    public bool Active { get; private set; }

    /// <summary>Forget the resting position and take it again as soon as the car stands still.</summary>
    public void Level()
    {
        lock (gate)
        {
            level = false;
            still.Clear();
        }
    }

    public void Add(Protocol.ImuData s)
    {
        lock (gate)
        {
            if (!s.HasGyro)
            {
                Problem = "the phone has no gyroscope";
                return;
            }
            if (!float.IsFinite(s.Accel.Length() + s.Gyro.Length())) return; // never pass garbage on

            if (!level && !Calibrate(s)) return;
            var t = (long)s.SampleUs;
            if (history.Count > 0 && t <= lastUs) return;

            s = s with { Gyro = s.Gyro - gyroBias };
            TrackUp(s, t - lastUs);
            var value = Limit(Measure(s));
            if (history.Count == 0) (input, stage1, stage2) = (default, default, default);
            var k = history.Count == 0 ? 0 : 1 - Math.Exp(-(t - lastUs) / 1e6 / tauSeconds);
            // Each step works with the mean of the old and new input. With only the new one the result comes 5 ms early per filter.
            CarMotion Step(CarMotion y, CarMotion x0, CarMotion x1) => y.Map(x0.Map(x1, (a, b) => (a + b) / 2), (o, x) => o + k * (x - o));
            var before = stage1;
            stage1 = Step(stage1, input, value);
            stage2 = Step(stage2, before, stage1);
            input = value;
            lastUs = t;
            history.Add((t, stage2));
            if (history.Count > 400) history.RemoveRange(0, 200); // 2 s and more at 100 Hz, delay_ms is limited to 1 s
        }
    }

    /// <summary>
    /// The motion to send now. Fades to zero when the data stops: a platform must never hold the last tilt
    /// or acceleration, and never jump.
    /// </summary>
    /// <param name="phoneNowUs">The phone's clock now, or null while unknown.</param>
    /// <param name="pcNowUs">The PC's clock now.</param>
    public CarMotion Output(long? phoneNowUs, long pcNowUs)
    {
        lock (gate)
        {
            var dt = lastOutputUs == 0 ? 0 : Math.Clamp((pcNowUs - lastOutputUs) / 1e6, 0, 0.1);
            lastOutputUs = pcNowUs;
            var live = level && phoneNowUs != null && history.Count > 0 && phoneNowUs - lastUs < StaleUs;
            if (level) Problem = live ? null : "sensor data stopped";
            fade = Math.Clamp(fade + (live ? dt : -dt) / FadeSeconds, 0, 1);
            Active = history.Count > 0 && fade > 0;
            if (!Active)
            {
                OutputAgeMs = double.NaN;
                return default;
            }

            if (phoneNowUs is not { } now) return held.Scale(fade);
            var newest = history[^1];
            var wanted = now - (long)(Math.Max(0, map.DelayMs - FilterDelayMs) * 1000);
            var i = history.FindLastIndex(h => h.TimeUs <= wanted);
            var (time, value) = i < 0 ? history[0] : i == history.Count - 1 ? newest : Between(history[i], history[i + 1], wanted);
            OutputAgeMs = (now - time) / 1000.0 + FilterDelayMs;
            held = value;
            return value.Scale(fade);
        }
    }

    private static (long, CarMotion) Between((long TimeUs, CarMotion Value) a, (long TimeUs, CarMotion Value) b, long t)
    {
        var k = (t - a.TimeUs) / (double)(b.TimeUs - a.TimeUs);
        return (t, a.Value.Map(b.Value, (x, y) => x + k * (y - x)));
    }

    /// <summary>Keeps <see cref="upNow"/>, the direction "up" in phone axes. An accelerometer at rest shows +1 g along it.</summary>
    private void TrackUp(Protocol.ImuData s, long dtUs)
    {
        if (history.Count == 0) return; // just calibrated
        var length = s.Accel.Length();
        if (dtUs > StaleUs) // missed too much movement: start again from gravity
        {
            if (length > 1) upNow = s.Accel / length;
            return;
        }
        var dt = dtUs / 1e6f;
        var rate = s.Gyro.Length();
        // The phone turns one way, so "up" turns the other way as seen from the phone.
        if (rate > 0) upNow = Vector3.Transform(upNow, Quaternion.CreateFromAxisAngle(s.Gyro / rate, -rate * dt));

        accelFast += (s.Accel - accelFast) * Math.Min(1, dt / 0.05f);
        accelSlow += (accelFast - accelSlow) * Math.Min(1, dt / 0.5f);
        if (rate > 0.03f || (accelFast - accelSlow).Length() > 0.05f) movedUs = (long)s.SampleUs;
        var seconds = (long)s.SampleUs - movedUs > RestUs ? GravitySecondsAtRest : GravitySeconds;
        if (Math.Abs(length - gravity) < 2) upNow += (s.Accel / length - upNow) * (float)(dt / seconds); // not during a hit
        upNow = Vector3.Normalize(upNow);
    }

    /// <summary>
    /// Waits for about 1 s without movement, then takes the car's axes from it: up is against gravity,
    /// forward is the profile's phone side. So the phone can be tilted on the car without measuring angles.
    /// </summary>
    private bool Calibrate(Protocol.ImuData s)
    {
        Problem = "waiting for the car to stand still (level calibration)";
        still.Add(s);
        Vector3 mean = Vector3.Zero, turn = Vector3.Zero;
        foreach (var x in still) (mean, turn) = (mean + x.Accel, turn + x.Gyro);
        mean /= still.Count;
        if (s.Gyro.Length() > 0.1f || (s.Accel - mean).Length() > 0.5f || Math.Abs(mean.Length() - 9.81f) > 1.5f)
        {
            still.Clear();
            return false;
        }
        if (still.Count < LevelSamples) return false;

        gyroBias = turn / still.Count;
        still.Clear();
        up = upNow = Vector3.Normalize(mean);
        accelFast = accelSlow = mean;
        var side = map.ForwardVector;
        var flat = side - up * Vector3.Dot(side, up);
        if (flat.Length() < 0.5f)
        {
            Problem = $"motion.forward \"{map.Forward}\" points up or down on this car, choose another side (profiles/README.md)";
            return false;
        }
        forward = Vector3.Normalize(flat);
        left = Vector3.Cross(up, forward);
        gravity = mean.Length();
        history.Clear();
        level = true;
        return true;
    }

    private CarMotion Measure(Protocol.ImuData s)
    {
        const double deg = 180 / Math.PI;
        var a = s.Accel - gravity * upNow;
        return new CarMotion(
            Vector3.Dot(a, forward), Vector3.Dot(a, left), Vector3.Dot(a, up),
            Math.Asin(Math.Clamp(Vector3.Dot(upNow, forward), -1, 1)) * deg,
            Math.Atan2(Vector3.Dot(upNow, left), Vector3.Dot(upNow, up)) * deg,
            Vector3.Dot(s.Gyro, up) * deg);
    }

    /// <summary>Scales and cuts off. Before the filter, so that a hit against a wall cannot push the filter far past the limit.</summary>
    private CarMotion Limit(CarMotion m)
    {
        double Cut(double v, double gain, double max) => Math.Clamp(v * gain, -max, max);
        return new CarMotion(
            Cut(m.Surge, map.AccelGain, map.MaxAccel), Cut(m.Sway, map.AccelGain, map.MaxAccel), Cut(m.Heave, map.AccelGain, map.MaxAccel),
            Cut(m.Pitch, map.AngleGain, map.MaxAngleDeg), Cut(m.Roll, map.AngleGain, map.MaxAngleDeg),
            Cut(m.YawRate, map.AngleGain, map.MaxYawRateDps));
    }
}

/// <summary>Computes and sends the motion 100 times per second on its own thread, so that it cannot hold up the control loop.</summary>
internal sealed class MotionOutput : IDisposable
{
    private readonly MotionProcessor processor;
    private readonly PhoneLink link;
    private readonly SimHubSender? simHub;
    private readonly Thread thread;
    private readonly Lock latest = new();
    private CarMotion last;
    private volatile bool stop;

    public MotionOutput(MotionProcessor processor, PhoneLink link, SimHubSender? simHub)
    {
        this.processor = processor;
        this.link = link;
        this.simHub = simHub;
        link.ImuReceived = processor.Add;
        thread = new Thread(Loop) { IsBackground = true, Name = "motion" };
        thread.Start();
    }

    public CarMotion Latest
    {
        get { lock (latest) return last; }
    }

    private void Loop()
    {
        // After the stop: fade out, so that the platform does not fall back from a tilt.
        while (!stop || processor.Active)
        {
            var now = (long)Protocol.NowUs();
            var m = processor.Output(!stop && link.ClockOffsetUs is { } offset ? now + offset : null, now);
            lock (latest) last = m;
            simHub?.Send(m, paused: !processor.Active);
            SDL.SDL3.SDL_DelayPrecise(10_000_000);
        }
        for (var i = 0; i < 3; i++) simHub?.Send(default, paused: true, running: false); // more than one: UDP can lose it
    }

    public void Dispose()
    {
        stop = true;
        thread.Join();
        link.ImuReceived = null;
    }
}
