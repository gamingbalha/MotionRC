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
/// The rig's own throttle latch: throttle stays 0 at start and after a device was missing,
/// until the pedal is seen released. A re-plugged device can report a bogus value before
/// its first real reading; this keeps that from reaching the car.
/// </summary>
internal sealed class ThrottleLatch
{
    public bool Latched { get; private set; } = true;

    public ushort Apply(ushort throttle, bool inputOk)
    {
        if (!inputOk) Latched = true;
        else if (throttle == 0) Latched = false;
        return Latched ? (ushort)0 : throttle;
    }
}
