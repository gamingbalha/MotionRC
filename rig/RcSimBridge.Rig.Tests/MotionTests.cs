using System.Numerics;
using RcSimBridge.Rig;

namespace RcSimBridge.Rig.Tests;

/// <summary>
/// Simulates a phone on a car: the test moves the car in world axes (x forward, y left, z up), computes what the
/// phone's sensors would show, and checks what comes out.
/// </summary>
public class MotionTests
{
    private const float G = 9.81f;
    private const float Deg = MathF.PI / 180;

    /// <summary>Phone axes to car axes. Landscape, screen to the back, camera to the front: phone x (short side) up, z backwards.</summary>
    private static Quaternion Landscape()
    {
        // Columns: where the phone's x, y, z axes point in the car. x up, y = z cross x, z backwards.
        Vector3 x = Vector3.UnitZ, z = -Vector3.UnitX, y = Vector3.Cross(z, x);
        return Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1));
    }

    private sealed class Car(MotionMap map, Quaternion mount)
    {
        public readonly MotionProcessor Motion = new(map);
        public long TimeUs = 1_000_000;
        private Quaternion before = mount;
        private float falseTilt; // rad

        /// <summary>One sample 10 ms later, then the output at that moment.</summary>
        public CarMotion Step(Vector3 accel, Quaternion car, Vector3 gyroCar = default, bool send = true)
        {
            TimeUs += 10_000;
            var phone = car * mount; // phone axes to world
            var inPhone = Vector3.Transform(accel + new Vector3(0, 0, G), Quaternion.Conjugate(phone));
            var turn = Quaternion.Normalize(Quaternion.Conjugate(before) * phone); // since the last sample, in phone axes
            if (turn.W < 0) turn = -turn;
            var axis = new Vector3(turn.X, turn.Y, turn.Z);
            var gyro = Vector3.Transform(gyroCar, Quaternion.Conjugate(mount));
            if (axis.Length() > 1e-6f) gyro += Vector3.Normalize(axis) * (2 * MathF.Atan2(axis.Length(), turn.W) / 0.01f);
            before = phone;
            if (accel != default) gyro.X += TimeUs / 20_000 % 2 == 0 ? 0.05f : -0.05f; // a driving car shakes
            // Like a real phone: its orientation slowly takes a forward acceleration for nose up.
            falseTilt += (MathF.Atan2(accel.X, G) - falseTilt) * 0.01f / 3;
            var fused = Quaternion.CreateFromAxisAngle(-Vector3.UnitY, falseTilt) * phone;
            if (send) Motion.Add(new Protocol.ImuData((ulong)TimeUs, inPhone, gyro, fused, true, true));
            return Motion.Output(TimeUs, TimeUs);
        }

        public CarMotion Run(int steps, Vector3 accel = default, Quaternion? car = null, Vector3 gyroCar = default, bool send = true)
        {
            CarMotion m = default;
            for (var i = 0; i < steps; i++) m = Step(accel, car ?? Quaternion.Identity, gyroCar, send);
            return m;
        }
    }

    private static void Near(CarMotion want, CarMotion got, double tolerance = 0.02)
    {
        Assert.Equal(want.Surge, got.Surge, tolerance);
        Assert.Equal(want.Sway, got.Sway, tolerance);
        Assert.Equal(want.Heave, got.Heave, tolerance);
        Assert.Equal(want.Pitch, got.Pitch, tolerance);
        Assert.Equal(want.Roll, got.Roll, tolerance);
        Assert.Equal(want.YawRate, got.YawRate, tolerance);
    }

    public static TheoryData<string, float> Mounts => new() { { "-z", 0 }, { "-z", 25 }, { "-z", -40 } };

    [Theory]
    [MemberData(nameof(Mounts))]
    public void EveryAxisHasTheRightSignForAnyPhoneTilt(string forward, float tilt)
    {
        var mount = Quaternion.CreateFromAxisAngle(Vector3.UnitY, tilt * Deg) * Landscape();
        var map = new MotionMap(Forward: forward);
        Quaternion Turn(Vector3 axis, float deg) => Quaternion.CreateFromAxisAngle(axis, deg * Deg);
        CarMotion After(Vector3 accel = default, Quaternion? pose = null, Vector3 gyro = default)
        {
            var car = new Car(map, mount);
            Near(default, car.Run(200));
            return car.Run(60, accel, pose, gyro);
        }

        // 0.5: a small part of a steady acceleration already counts as tilt after 0.6 s
        Near(new(3, 0, 0, 0, 0, 0), After(new Vector3(3, 0, 0)), 0.5); // speeding up
        Near(new(0, 2, 0, 0, 0, 0), After(new Vector3(0, 2, 0)), 0.5); // left turn pulls the car to the left
        Near(new(0, 0, 4, 0, 0, 0), After(new Vector3(0, 0, 4)), 0.5); // pushed up by a bump
        Near(new(0, 0, 0, 10, 0, 0), After(pose: Turn(-Vector3.UnitY, 10))); // nose up, and no false surge from gravity
        Near(new(0, 0, 0, 0, 10, 0), After(pose: Turn(Vector3.UnitX, 10))); // right side down, and no false sway
        Near(new(0, 0, 0, 0, 0, 30), After(gyro: new Vector3(0, 0, 30 * Deg))); // turning left
        Near(new(0, 0, 0, 10, 0, 0), After(pose: Turn(Vector3.UnitZ, 120) * Turn(-Vector3.UnitY, 10))); // whatever the compass direction
    }

    [Fact]
    public void FlatPhoneWithItsTopToTheFront()
    {
        // Screen up, top edge to the front: phone y = forward, x = right
        var mount = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -90 * Deg);
        var car = new Car(new MotionMap(Forward: "y"), mount);
        car.Run(200);
        Near(new(3, 2, 0, 0, 0, 0), car.Run(60, new Vector3(3, 2, 0)), 0.5);

        var wrong = new Car(new MotionMap(Forward: "-z"), mount); // the camera looks at the ground
        Near(default, wrong.Run(300, default));
        Assert.Contains("motion.forward", wrong.Motion.Problem);
    }

    /// <summary>Found on the real truck: surge stayed negative at steady speed after speeding up.</summary>
    [Fact]
    public void SurgeGoesBackToZeroAtSteadySpeed()
    {
        var car = new Car(new MotionMap(), Landscape());
        car.Run(200);
        Assert.InRange(car.Run(150, new Vector3(2, 0, 0)).Surge, 1.8, 2.0); // 1.5 s: 0 to 3 m/s
        for (var i = 0; i < 300; i++)
        {
            var m = car.Step(default, Quaternion.Identity);
            if (i > 50) Assert.InRange(m.Surge, -0.2, 0.05);
        }
    }

    /// <summary>Found on the real truck: 2.7 degrees of false pitch after a fast turn by hand, it took many seconds to go.</summary>
    [Fact]
    public void FalseTiltGoesAwayQuicklyAtRest()
    {
        var car = new Car(new MotionMap(), Landscape());
        car.Run(200);
        Assert.InRange(car.Run(20, gyroCar: new Vector3(0, -0.23f, 0)).Pitch, 1, 2.7); // the gyroscope sees a turn that never happened
        Near(default, car.Run(350), 0.05);
    }

    [Fact]
    public void NoMotionUntilTheCarStoodStill()
    {
        var car = new Car(new MotionMap(), Landscape());
        for (var i = 0; i < 300; i++) Assert.Equal(default, car.Step(new Vector3(i % 20 < 10 ? 2 : -2, 0, 0), Quaternion.Identity));
        Assert.Contains("stand still", car.Motion.Problem);
        car.Run(200);
        Assert.Null(car.Motion.Problem);
    }

    [Fact]
    public void VibrationIsFilteredAndLimitsHold()
    {
        var car = new Car(new MotionMap(), Landscape());
        car.Run(200);
        double worst = 0;
        for (var i = 0; i < 200; i++)
        {
            var m = car.Step(new Vector3(0, 0, i % 4 < 2 ? 5 : -5), Quaternion.Identity); // 25 Hz motor vibration
            if (i > 50) worst = Math.Max(worst, Math.Abs(m.Heave));
        }
        Assert.InRange(worst, 0, 0.8);

        double peak = 0, previous = 0, jump = 0;
        for (var i = 0; i < 100; i++) // hits a wall: 20 g
        {
            var m = car.Step(new Vector3(i < 30 ? -200 : 0, 0, 0), Quaternion.Identity);
            peak = Math.Min(peak, m.Surge);
            jump = Math.Max(jump, Math.Abs(m.Surge - previous));
            previous = m.Surge;
        }
        Assert.InRange(peak, -10, -9.5); // the limit, never past it
        Assert.InRange(jump, 0, 2); // and no jump on the way
    }

    [Theory]
    [InlineData(80)]
    [InlineData(150)]
    public void MotionComesDelayMsAfterTheMovement(double delay)
    {
        var car = new Car(new MotionMap(DelayMs: delay), Landscape());
        car.Run(200);
        // A slowly growing turn: value / slope = time, so the delay can be read off directly.
        CarMotion m = default;
        for (var i = 1; i <= 200; i++) m = car.Step(default, Quaternion.Identity, new Vector3(0, 0, i * 0.5f * Deg));
        Assert.Equal(delay, 2000 - m.YawRate / 50.0 * 1000, 1.0); // slope 50 °/s per second
        Assert.Equal(delay, car.Motion.OutputAgeMs, 1.0);
    }

    [Fact]
    public void FadesToZeroWhenTheDataStops()
    {
        var car = new Car(new MotionMap(), Landscape());
        car.Run(200);
        var tilted = Quaternion.CreateFromAxisAngle(-Vector3.UnitY, 15 * Deg);
        var previous = car.Run(200, car: tilted).Pitch;
        Assert.Equal(15, previous, 0.05);
        for (var i = 0; i < 100; i++)
        {
            var now = car.Step(default, tilted, send: false).Pitch;
            Assert.InRange(previous - now, -1e-6, 0.4); // only downwards, 15 degrees in half a second
            previous = now;
        }
        Assert.Equal(0, previous);
        Assert.Contains("stopped", car.Motion.Problem);
        Assert.Equal(15, car.Run(200, car: tilted).Pitch, 0.05); // and comes back
    }

    [Fact]
    public void FadesWithoutAJumpAtTheEnd()
    {
        var car = new Car(new MotionMap(DelayMs: 300), Landscape());
        car.Run(200);
        CarMotion m = default;
        for (var i = 1; i <= 50; i++) m = car.Step(new Vector3(i * 0.1f, 0, 0), Quaternion.Identity); // delayed value far behind the newest
        var previous = m.Surge;
        Assert.InRange(previous, 1, 3);
        for (var i = 1; i <= 60; i++)
        {
            var now = car.Motion.Output(null, car.TimeUs + i * 10_000).Surge; // the program ends
            Assert.InRange(previous - now, 0, 0.1);
            previous = now;
        }
        Assert.Equal(0, previous);
        Assert.False(car.Motion.Active);
    }

    [Fact]
    public void GarbageIsIgnored()
    {
        var car = new Car(new MotionMap(), Landscape());
        car.Run(200);
        var t = (ulong)car.TimeUs + 5_000;
        car.Motion.Add(new(t, new Vector3(float.NaN, 0, 0), default, Landscape(), true, true));
        car.Motion.Add(new(t, new Vector3(0, 0, G), new Vector3(0, float.PositiveInfinity, 0), default, true, true));
        Near(default, car.Run(50));
    }

    /// <summary>Test vector from protocol/PROTOCOL.md 2.5, shared with the Android tests.</summary>
    [Fact]
    public void DecodesImu()
    {
        var b = Convert.FromHexString(("52 42 01 06 04 00 00 00 40 4B 4C 00 00 00 00 00 30 24 4C 00 00 00 00 00 00 00 80 3F 00 00 00 C0 00 00 18 41 " +
            "00 00 00 3F 00 00 80 BE 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 80 3F 03 00 00 00").Replace(" ", ""));
        Assert.True(Protocol.TryHeader(b, out var h));
        Assert.Equal(new Protocol.Header(Protocol.Imu, 4, 5_000_000), h);
        Assert.True(Protocol.TryImu(b, out var d));
        Assert.Equal(new Protocol.ImuData(4_990_000, new(1, -2, 9.5f), new(0.5f, -0.25f, 0), new(0, 0, 0, 1), true, true), d);
        Assert.False(Protocol.TryImu(b.AsSpan(0, 67), out _));
    }

    /// <summary>Offsets as in the code SimHub's definition editor generates (packed struct, 79 bytes), signs as measured in SimHub 9.13.5.</summary>
    [Fact]
    public void SimHubPacket()
    {
        var b = SimHubSender.Encode(new(1, 2, 3, 4, 5, 6), 0x1122334455667788, 9, 0x99, true, false, 1.5);
        Assert.Equal(79, b.Length);
        Assert.Equal("1DF99BBA58321F0101000000" + "8877665544332211" + "00" + "0900000000000000" + "0100" + "9900000000000000" + "00010000",
            Convert.ToHexString(b, 0, 43));
        Assert.Equal(1.5, BitConverter.ToDouble(b, 43));
        Assert.Equal(0u, BitConverter.ToUInt32(b, 51));
        // pitch nose down, roll right, yaw rate right, surge forward, sway left (measured, see Encode), heave up
        Assert.Equal([-4, 5, -6, 1, 2, 3], Enumerable.Range(0, 6).Select(i => BitConverter.ToSingle(b, 55 + 4 * i)));
    }

    /// <summary>The program and the definition file SimHub reads must agree, or SimHub drops every packet.</summary>
    [Fact]
    public void SimHubDefinitionMatches()
    {
        var d = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "simhub", "rc-sim-bridge.simdef")))!;
        Assert.Equal(SimHubSender.DefinitionId, (string)d["UniqueId"]!);
        Assert.Equal(SimHubSender.GameSignature, (uint)d["GameSignature"]!);
        Assert.Equal(SimHubSender.TelemetrySignature, (uint)d["TelemetrySignature"]!);
        Assert.Equal(new MotionMap().SimHubAddress!.Port, (int)d["DefaultUDPPort"]!);
        Assert.Equal(["PitchDegrees", "RollDegrees", "YawRateDegreesPerSecond", "LocalSurgeMs2", "LocalSwayMs2", "LocalHeaveMs2"],
            d["TelemetryDefinition"]!["Fields"]!.AsArray().Select(f => (string)f!["FieldType"]!));
    }

    [Fact]
    public void SequenceFilter()
    {
        var f = new SeqFilter();
        Assert.True(f.Accept(uint.MaxValue, 1_000_000));
        Assert.True(f.Accept(1, 1_010_000)); // wrapped around, 0 was lost
        Assert.False(f.Accept(0, 1_020_000)); // late
        Assert.Equal(1, f.Lost);
        Assert.True(f.Accept(0, 3_000_000)); // the app restarted
        Assert.Equal(1, f.Lost);
    }
}
