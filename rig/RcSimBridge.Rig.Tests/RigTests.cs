using RcSimBridge.Rig;

namespace RcSimBridge.Rig.Tests;

/// <summary>Byte-for-byte test vectors from protocol/PROTOCOL.md 2.5, shared with the Android tests.</summary>
public class ProtocolTests
{
    private static byte[] Hex(string s) => Convert.FromHexString(s.Replace(" ", ""));

    [Fact]
    public void EncodesControlConfigPing()
    {
        Assert.Equal(Hex("52 42 01 01 01 00 00 00 E8 03 00 00 00 00 00 00 06 FF 90 01 00 00 00 00"),
            Protocol.EncodeControl(1, 1000, -250, 400, 0));
        Assert.Equal(Hex("52 42 01 02 01 00 00 00 00 00 00 00 00 00 00 00 04 03 02 01 7B 7D"),
            Protocol.EncodeConfig(1, 0, 0x01020304, "{}"u8.ToArray()));
        Assert.Equal(Hex("52 42 01 03 07 00 00 00 15 CD 5B 07 00 00 00 00"),
            Protocol.EncodePing(7, 123456789));
    }

    [Fact]
    public void DecodesPongAndStatus()
    {
        var pong = Hex("52 42 01 04 03 00 00 00 40 4B 4C 00 00 00 00 00 07 00 00 00 15 CD 5B 07 00 00 00 00");
        Assert.True(Protocol.TryHeader(pong, out var h));
        Assert.Equal(new Protocol.Header(Protocol.Pong, 3, 5_000_000), h);
        Assert.True(Protocol.TryPong(pong, out var p));
        Assert.Equal(new Protocol.PongData(7, 123456789), p);

        var status = Hex("52 42 01 05 05 00 00 00 D0 07 00 00 00 00 00 00 01 01 03 01 EF BE AD DE 64 00 00 00 " +
                         "02 00 00 00 01 00 00 00 DC 05 72 06 D2 04 00 00 19 00 00 00");
        Assert.Equal(new Protocol.StatusData(1, true, 3, true, 0xDEADBEEF, 100, 2, 1, 1500, 1650, 1234, 25, 0),
            Protocol.TryStatus(status));
    }

    [Fact]
    public void RejectsBadHeaders()
    {
        var ping = Protocol.EncodePing(1, 1);
        Assert.False(Protocol.TryHeader(ping.AsSpan(0, 15), out _));
        ping[2] = 2; // other protocol version
        Assert.False(Protocol.TryHeader(ping, out _));
    }
}

public class MappingTests
{
    private static AxisMap Map(bool invert = false, double deadzone = 0, double curve = 1) => new("", 0, invert, deadzone, curve);

    [Fact]
    public void Steering()
    {
        Assert.Equal(0, Mapping.ToProtocol(Mapping.Steering(0, Map())));
        Assert.Equal(1000, Mapping.ToProtocol(Mapping.Steering(32767, Map())));
        Assert.Equal(-1000, Mapping.ToProtocol(Mapping.Steering(-32768, Map())));
        Assert.Equal(-1000, Mapping.ToProtocol(Mapping.Steering(32767, Map(invert: true))));
        // deadzone 10 %: 5 % input is 0, half way between deadzone and full is 50 %
        Assert.Equal(0, Mapping.ToProtocol(Mapping.Steering(1638, Map(deadzone: 0.1))));
        Assert.Equal(-500, Mapping.ToProtocol(Mapping.Steering(-18022, Map(deadzone: 0.1))));
        // curve 2: half way gives a quarter, sign kept
        Assert.Equal(-250, Mapping.ToProtocol(Mapping.Steering(-16384, Map(curve: 2))));
    }

    [Fact]
    public void Pedal()
    {
        Assert.Equal(0, Mapping.ToProtocol(Mapping.Pedal(-32768, Map())));
        Assert.Equal(1000, Mapping.ToProtocol(Mapping.Pedal(32767, Map())));
        Assert.Equal(0, Mapping.ToProtocol(Mapping.Pedal(32767, Map(invert: true)))); // pedal resting at +32767
        Assert.Equal(0, Mapping.ToProtocol(Mapping.Pedal(-30000, Map(deadzone: 0.05)))); // 4 % pressed
    }

    [Fact]
    public void DeviceMustMatchExactlyOne()
    {
        string[] rig = ["Fanatec CSL DD", "Heusinkveld Sim Pedals", "Fanatec Handbrake"];
        Assert.Equal((1, 1), Mapping.MatchDevice(rig, "pedals")); // case ignored
        Assert.Equal(0, Mapping.MatchDevice(rig, "Moza").Count);
        Assert.Equal(2, Mapping.MatchDevice(rig, "Fanatec").Count); // ambiguous: not usable
        Assert.Equal(3, Mapping.MatchDevice(rig, "").Count); // empty only works with one controller
        Assert.Equal((0, 1), Mapping.MatchDevice(["Logitech G29"], ""));
    }

    [Fact]
    public void PedalsMustBePressedTogetherAndReleasedToArm()
    {
        var arm = new PedalArm();
        long ms = 0;
        bool Hold(double throttle, double brake, int forMs, bool ok = true)
        {
            for (var end = ms + forMs; ms < end; ms += 10) arm.Update(throttle, brake, ok, ms);
            return arm.Armed;
        }

        Assert.False(Hold(0.2, 0.2, 1000)); // G29 before the pedals have moved
        Assert.False(Hold(0, 0, 1000)); // released alone is not enough
        Assert.False(Hold(0, 1, 1000)); // stuck brake, which is reverse on some cars
        Assert.False(Hold(1, 0, 1000));
        Assert.False(Hold(0, 0, 1000)); // one after the other is not together
        Assert.False(Hold(1, 1, 100) | Hold(0, 0, 1000)); // a jump while the wheel starts up
        Assert.False(Hold(0.9, 0.85, 1000)); // pressed
        Assert.True(arm.Ready);
        Assert.False(Hold(0.5, 0, 200));
        Assert.True(Hold(0, 0, 10));
        Assert.True(Hold(1, 0, 1000)); // driving

        Assert.False(Hold(1, 0, 10, ok: false)); // device lost
        Assert.False(Hold(1, 0, 1000) | Hold(0, 0, 1000)); // back: arm again
        Assert.True(Hold(1, 1, 500) | Hold(0, 0, 10));
    }

    [Fact]
    public void WrongInvertDoesNotArm()
    {
        var arm = new PedalArm(); // at rest both pedals read 1, pressed they read 0
        long ms = 0;
        for (var press = 0; press < 3; press++)
        {
            for (var i = 0; i < 600; i++) Assert.False(arm.Update(1, 1, true, ms += 10));
            for (var i = 0; i < 100; i++) Assert.False(arm.Update(0, 0, true, ms += 10));
        }
    }
}

public class ProfileTests
{
    [Fact]
    public void LoadsTheBundledDefault()
    {
        var (p, json) = ProfileLoader.Load(Path.Combine(AppContext.BaseDirectory, "default.json"));
        Assert.Equal(100, p.ControlRateHz);
        Assert.Equal(1, p.Input.Throttle.Axis);
        Assert.Equal('{', (char)json[0]);
        Assert.DoesNotContain((byte)'\n', json); // minified
    }

    [Fact]
    public void RejectsMissingFields()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """{ "name": "x", "control_rate_hz": 100 }""");
            Assert.Throws<InvalidDataException>(() => ProfileLoader.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class VideoTests
{
    private static byte[] Hex(string s) => Convert.FromHexString(s.Replace(" ", ""));

    [Fact]
    public void PacketsMatchTheTestVectors() // PROTOCOL.md 3.4
    {
        Assert.Equal(Hex("52 42 01 07 02 00 00 00 E8 03 00 00 00 00 00 00 01 00 00 00"), Protocol.EncodeVideoRequest(2, 1000, true));
        Assert.Equal(new Protocol.VideoStatusData(1000, 3, 1, 1280, 720, 60, 600, 9000), Protocol.TryVideoStatus(Hex(
            "52 42 01 08 03 00 00 00 40 4B 4C 00 00 00 00 00 E8 03 00 00 00 00 00 00 03 01 00 05 D0 02 3C 00 58 02 00 00 28 23 00 00")));
        var packet = Hex("52 42 01 09 09 00 00 00 40 4B 4C 00 00 00 00 00 02 01 00 00 01 00 02 00 30 24 4C 00 00 00 00 00 01 00 00 00 AA BB");
        Assert.True(Protocol.TryVideo(packet, out var v));
        Assert.Equal(new Protocol.VideoHeader(258, 1, 2, 4_990_000, true), v);
        Assert.Equal(new byte[] { 0xAA, 0xBB }, packet[Protocol.VideoHeaderSize..]);
        Assert.False(Protocol.TryVideo(packet.AsSpan(0, 36), out _)); // no data
    }

    private static byte[]? Add(FrameAssembler a, uint id, ushort index, ushort count, bool key = false) =>
        a.Add(new Protocol.VideoHeader(id, index, count, 0, key),
            Enumerable.Repeat((byte)(index + 1), index < count - 1 ? Protocol.VideoData : 10).ToArray());

    [Fact]
    public void AssemblesFragmentsInAnyOrder()
    {
        var a = new FrameAssembler();
        Assert.Null(Add(a, 7, 2, 3, key: true));
        Assert.Null(Add(a, 7, 0, 3, key: true));
        Assert.Null(Add(a, 7, 0, 3, key: true)); // duplicate
        var f = Add(a, 7, 1, 3, key: true);
        Assert.Equal(2 * Protocol.VideoData + 10, f!.Length);
        Assert.Equal((1, 2, 3), (f[0], f[Protocol.VideoData], f[^1]));
        Assert.Null(Add(a, 7, 1, 3, key: true)); // late
        Assert.NotNull(Add(a, 8, 0, 1));
        Assert.Equal(0, a.FramesLost);
    }

    [Fact]
    public void WaitsForAKeyFrameAfterALoss()
    {
        var a = new FrameAssembler();
        Assert.True(a.NeedKey);
        Assert.Null(Add(a, 1, 0, 1)); // a decoder cannot start here
        Assert.NotNull(Add(a, 2, 0, 1, key: true));
        Assert.False(a.NeedKey);
        Assert.Null(Add(a, 3, 0, 2)); // second half never comes
        Assert.Null(Add(a, 4, 0, 1));
        Assert.True(a.NeedKey);
        Assert.Equal(1, a.FramesLost);
        Assert.Null(Add(a, 3, 1, 2)); // too late now
        Assert.NotNull(Add(a, 5, 0, 1, key: true));
        Assert.Null(Add(a, 8, 0, 1)); // 6 and 7 missing completely
        Assert.Equal(3, a.FramesLost);
        a.Restart(); // app restarted, counts from 0
        Assert.NotNull(Add(a, 0, 0, 1, key: true));
        Assert.Equal(3, a.FramesLost);
    }

    [Fact]
    public void IgnoresBrokenFragments()
    {
        var a = new FrameAssembler();
        Assert.Null(a.Add(new Protocol.VideoHeader(1, 0, 0, 0, true), new byte[5]));
        Assert.Null(a.Add(new Protocol.VideoHeader(1, 2, 2, 0, true), new byte[5]));
        Assert.Null(a.Add(new Protocol.VideoHeader(1, 0, 2, 0, true), new byte[5])); // only the last one may be short
        Assert.Null(a.Add(new Protocol.VideoHeader(1, 0, 60000, 0, true), new byte[Protocol.VideoData]));
        Assert.Null(a.Add(new Protocol.VideoHeader(1, 0, 1, 0, true), new byte[Protocol.VideoData + 1]));
        Assert.NotNull(Add(a, 1, 0, 1, key: true));
    }

    [Fact]
    public void ClockUsesTheFastestRoundTrip()
    {
        var c = new ClockSync(); // the phone's clock is 1,000,000 ahead
        c.Add(100, 1_000_100 + 1000, 100 + 2000);
        Assert.Equal(1_000_000, c.OffsetUs);
        c.Add(10_000, 1_010_000 + 30_000, 10_000 + 31_000); // slow on the way there only: would be 14.5 ms off
        Assert.Equal(1_000_000, c.OffsetUs);
        Assert.Equal(31_000, c.LastRttUs);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(230)]
    public void FlashMeterFindsTheDelay(int delayMs)
    {
        var m = new FlashMeter(_ => 100);
        var history = new Queue<double>();
        for (long ms = 0; ms < 20_000; ms++)
        {
            if (m.Due(ms * 1000)) m.Switched(ms * 1000);
            history.Enqueue(m.White ? 180 : 40); // what the camera sees
            if (history.Count > delayMs && history.Dequeue() is var seen && ms % 16 == 0) m.Shown(seen, ms * 1000);
        }
        Assert.InRange(m.SamplesMs.Count, 20, 25);
        Assert.All(m.SamplesMs, s => Assert.InRange(s, delayMs - 1, delayMs + 17));
        Assert.Equal(0, m.Missed);
    }

    [Fact]
    public void FlashMeterReportsNothingWithoutContrast()
    {
        var m = new FlashMeter(_ => 0);
        for (long ms = 0; ms < 10_000; ms++)
        {
            if (m.Due(ms * 1000)) m.Switched(ms * 1000);
            m.Shown(100 + ms % 10, ms * 1000); // the camera looks somewhere else
        }
        Assert.Empty(m.SamplesMs);
    }

    [Fact]
    public void TruckProfileLoads()
    {
        var (_, json) = ProfileLoader.Load(Path.Combine(AppContext.BaseDirectory, "truck.json"));
        Assert.InRange(json.Length, 1, 1180); // fits in one CONFIG packet
    }

    [Fact]
    public void VideoSectionIsOptionalAndChecked()
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "default.json"));
        var node = System.Text.Json.Nodes.JsonNode.Parse(text)!.AsObject();
        node.Remove("video");
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, node.ToJsonString());
            Assert.Null(ProfileLoader.Load(path).Profile.Video);
            node["video"] = new System.Text.Json.Nodes.JsonObject { ["rotate_deg"] = 180 };
            File.WriteAllText(path, node.ToJsonString());
            Assert.Equal(new VideoMap(RotateDeg: 180), ProfileLoader.Load(path).Profile.Video);
            node["video"]!["rotate_deg"] = 45;
            File.WriteAllText(path, node.ToJsonString());
            Assert.Throws<InvalidDataException>(() => ProfileLoader.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void VideoKeepsItsShape()
    {
        var area = new SDL.SDL_FRect { w = 1000, h = 1000 };
        var f = VideoWindow.Fit(1280, 720, 0, area);
        Assert.Equal((0f, 1000f, 562.5f), (f.x, f.w, f.h));
        f = VideoWindow.Fit(1280, 720, 90, area); // turned: the long side is up, so the width limits it
        Assert.Equal((1000f, 562.5f), (f.w, f.h));
    }
}

public class PhoneLinkTests
{
    [Fact]
    public void StatusComesBackAfterThePhoneAppRestarts()
    {
        using var phone = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        using var link = new PhoneLink((System.Net.IPEndPoint)phone.Client.LocalEndPoint!);
        link.SendPing();
        var pc = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
        phone.Receive(ref pc);

        bool Accepts(uint seq)
        {
            var before = Interlocked.Read(ref link.StatusReceived);
            var b = new byte[48];
            new byte[] { (byte)'R', (byte)'B', 1, 5 }.CopyTo(b, 0);
            BitConverter.TryWriteBytes(b.AsSpan(4), seq);
            phone.Send(b, b.Length, pc);
            return SpinWait.SpinUntil(() => Interlocked.Read(ref link.StatusReceived) > before, 200);
        }

        Assert.True(Accepts(500));
        Assert.False(Accepts(499)); // late
        Thread.Sleep(1100); // the app restarts and counts from 0 again
        Assert.True(Accepts(0));
        Assert.Equal(0, link.StatusLost);
    }
}
