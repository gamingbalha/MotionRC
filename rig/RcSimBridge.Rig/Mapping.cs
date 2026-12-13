namespace RcSimBridge.Rig;

/// <summary>Raw SDL axis values (-32768..32767) to control values. Pure functions, unit tested.</summary>
internal static class Mapping
{
    /// <summary>Steering: -1 (full left) .. 1 (full right).</summary>
    public static double Steering(short raw, AxisMap m)
    {
        var v = Math.Max(raw / 32767.0, -1.0);
        if (m.Invert) v = -v;
        return Shape(v, m);
    }

    /// <summary>Pedal: 0 (released) .. 1 (fully pressed).</summary>
    public static double Pedal(short raw, AxisMap m)
    {
        var v = (raw + 32768) / 65535.0;
        if (m.Invert) v = 1 - v;
        return Shape(v, m);
    }

    /// <summary>Deadzone (rescaled so the output still reaches 1), then the curve exponent.</summary>
    private static double Shape(double v, AxisMap m)
    {
        var a = Math.Min(Math.Abs(v), 1.0);
        a = a <= m.Deadzone ? 0 : (a - m.Deadzone) / (1 - m.Deadzone);
        return Math.CopySign(Math.Pow(a, m.Curve), v);
    }

    /// <summary>-1..1 to the protocol's -1000..1000.</summary>
    public static short ToProtocol(double v) => (short)Math.Round(Math.Clamp(v, -1, 1) * 1000);

    /// <summary>
    /// The device whose name contains the pattern (case ignored). Usable only if Count is exactly 1:
    /// with two matches, the device order can change between boots and throttle could land on a handbrake.
    /// </summary>
    public static (int Index, int Count) MatchDevice(IReadOnlyList<string> names, string pattern)
    {
        var index = -1;
        var count = 0;
        for (var i = 0; i < names.Count; i++)
        {
            if (!names[i].Contains(pattern, StringComparison.OrdinalIgnoreCase)) continue;
            index = i;
            count++;
        }
        return (index, count);
    }
}

/// <summary>
/// Nothing drives until the driver has pressed throttle and brake fully together and released both, at start and after
/// a device was missing. A stuck pedal cannot move the car that way, and pedals that do not know their position until
/// they have moved once (Logitech G29) have found it.
/// </summary>
internal sealed class PedalArm
{
    private const double Full = 0.8; // stiff brake pedals do not always reach 1
    private const long MinMs = 300; // a wheel that starts up can jump from "pressed" to "released"
    private const long MaxMs = 5000; // longer is a pedal at rest with a wrong "invert", not a press

    private bool full = true; // pressed from the beginning does not count
    private long? fullSince;

    public bool Armed { get; private set; }

    /// <summary>Pressed long enough, only the release is missing.</summary>
    public bool Ready { get; private set; }

    public void Reset() => (full, fullSince, Armed, Ready) = (true, null, false, false);

    public bool Update(double throttle, double brake, bool inputOk, long nowMs)
    {
        if (!inputOk) Reset();
        if (!inputOk || Armed) return Armed;
        var pressed = throttle >= Full && brake >= Full;
        if (pressed && !full) fullSince = nowMs;
        if (pressed || full) Ready = nowMs - fullSince is >= MinMs and <= MaxMs;
        full = pressed;
        return Armed = Ready && throttle == 0 && brake == 0;
    }
}
