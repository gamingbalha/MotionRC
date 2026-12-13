using System.Net;
using System.Numerics;
using System.Text.Json;

namespace RcSimBridge.Rig;

/// <summary>One input axis mapping. Fields: profiles/README.md.</summary>
internal sealed record AxisMap(string Device, int Axis, bool Invert, double Deadzone, double Curve);

internal sealed record InputMap(AxisMap Steering, AxisMap Throttle, AxisMap Brake, int SettleMs);

/// <summary>The part of a car profile the rig program uses. The phone reads the rest.</summary>
internal sealed record RigProfile(string Name, int ControlRateHz, InputMap Input, VideoMap? Video = null, MotionMap? Motion = null);

/// <summary>Optional section: profiles from before Phase 3 do not have it.</summary>
internal sealed record VideoMap(int Width = 1280, int Height = 720, int Fps = 60, int BitrateKbps = 8000, int RotateDeg = 0);

/// <summary>Optional section: profiles from before Phase 4 do not have it.</summary>
internal sealed record MotionMap(
    string Forward = "-z", double FilterHz = 5, double DelayMs = 80, double AccelGain = 1, double MaxAccel = 10,
    double AngleGain = 1, double MaxAngleDeg = 20, double MaxYawRateDps = 180, string Simhub = "127.0.0.1:30777")
{
    /// <summary>Where SimHub listens, or null if switched off with an empty text.</summary>
    public IPEndPoint? SimHubAddress => Simhub == "" ? null : IPEndPoint.Parse(Simhub);

    /// <summary>The phone side that points to the front of the car, in phone axes. Zero if the text is not valid.</summary>
    public Vector3 ForwardVector => Forward switch
    {
        "x" => Vector3.UnitX, "-x" => -Vector3.UnitX,
        "y" => Vector3.UnitY, "-y" => -Vector3.UnitY,
        "z" => Vector3.UnitZ, "-z" => -Vector3.UnitZ,
        _ => Vector3.Zero,
    };
}

internal static class ProfileLoader
{
    // Missing fields are an error: the program never invents values.
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    /// <summary>Loads and checks a profile. Returns it with the minified JSON that is pushed to the phone.</summary>
    public static (RigProfile Profile, byte[] Json) Load(string path)
    {
        var text = File.ReadAllText(path);
        RigProfile p;
        byte[] json;
        try
        {
            p = JsonSerializer.Deserialize<RigProfile>(text, Options) ?? throw new InvalidDataException("empty profile");
            using var doc = JsonDocument.Parse(text);
            json = JsonSerializer.SerializeToUtf8Bytes(doc.RootElement); // minified
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path}: {e.Message}", e);
        }

        if (p.Input.SettleMs is < 0 or > 30000) throw new InvalidDataException("input.settle_ms must be 0..30000");
        if (p.ControlRateHz is < 1 or > 500) throw new InvalidDataException("control_rate_hz must be 1..500");
        foreach (var (name, m) in new[] { ("steering", p.Input.Steering), ("throttle", p.Input.Throttle), ("brake", p.Input.Brake) })
        {
            if (m.Axis < 0) throw new InvalidDataException($"input.{name}.axis must be 0 or more");
            if (m.Deadzone is < 0 or > 0.9) throw new InvalidDataException($"input.{name}.deadzone must be 0..0.9");
            if (m.Curve is < 0.2 or > 5) throw new InvalidDataException($"input.{name}.curve must be 0.2..5");
        }
        var v = p.Video ?? new VideoMap();
        if (v.Width is < 320 or > 3840 || v.Height is < 240 or > 2160 || v.Width % 2 != 0 || v.Height % 2 != 0)
            throw new InvalidDataException("video: width must be 320..3840 and height 240..2160, both even");
        if (v.Fps is < 5 or > 120) throw new InvalidDataException("video.fps must be 5..120");
        if (v.BitrateKbps is < 200 or > 50000) throw new InvalidDataException("video.bitrate_kbps must be 200..50000");
        if (v.RotateDeg is not (0 or 90 or 180 or 270)) throw new InvalidDataException("video.rotate_deg must be 0, 90, 180 or 270");
        var mo = p.Motion ?? new MotionMap();
        if (mo.ForwardVector == Vector3.Zero) throw new InvalidDataException("motion.forward must be x, -x, y, -y, z or -z");
        if (mo.FilterHz is < 0.5 or > 30) throw new InvalidDataException("motion.filter_hz must be 0.5..30");
        if (mo.DelayMs is < 0 or > 1000) throw new InvalidDataException("motion.delay_ms must be 0..1000");
        if (mo.AccelGain is < 0 or > 10 || mo.AngleGain is < 0 or > 10) throw new InvalidDataException("motion: gains must be 0..10");
        if (mo.MaxAccel is < 0 or > 50) throw new InvalidDataException("motion.max_accel must be 0..50");
        if (mo.MaxAngleDeg is < 0 or > 45) throw new InvalidDataException("motion.max_angle_deg must be 0..45");
        if (mo.MaxYawRateDps is < 0 or > 720) throw new InvalidDataException("motion.max_yaw_rate_dps must be 0..720");
        if (mo.Simhub != "" && !(IPEndPoint.TryParse(mo.Simhub, out var sh) && sh.Port != 0 && sh.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork))
            throw new InvalidDataException("motion.simhub must be an IPv4 address with port, like 127.0.0.1:30777, or empty for off");
        // One Wi-Fi frame without IP fragmentation (PROTOCOL.md 2.2).
        if (Protocol.HeaderSize + 4 + json.Length > 1200)
            throw new InvalidDataException($"profile is {json.Length} bytes minified, the limit is {1200 - Protocol.HeaderSize - 4}");
        return (p, json);
    }
}
