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
    public void ThrottleLatch()
    {
        var l = new ThrottleLatch();
        Assert.Equal(0, l.Apply(500, true)); // pedal held at start
        Assert.Equal(0, l.Apply(0, true));
        Assert.Equal(500, l.Apply(500, true));
        Assert.Equal(0, l.Apply(500, false)); // device lost
        Assert.Equal(0, l.Apply(500, true)); // back, but not released yet
        Assert.Equal(0, l.Apply(0, true));
        Assert.Equal(300, l.Apply(300, true));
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
