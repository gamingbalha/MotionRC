using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;

namespace RcSimBridge.Rig;

/// <summary>UDP packets between PC and phone. Format: protocol/PROTOCOL.md section 2 (the source of truth).</summary>
internal static class Protocol
{
    public const int Port = 47100;
    public const string ServiceType = "_rcsimbridge._udp.local.";
    public const byte Version = 1;
    public const int HeaderSize = 16;

    public const byte Control = 1;
    public const byte Config = 2;
    public const byte Ping = 3;
    public const byte Pong = 4;
    public const byte Status = 5;
    public const byte Imu = 6;

    public const int VideoPort = 47101;
    public const byte VideoRequest = 7;
    public const byte VideoStatus = 8;
    public const byte Video = 9;
    public const int VideoHeaderSize = HeaderSize + 20;
    public const int VideoData = 1164; // data bytes in every fragment but the last

    public readonly record struct Header(byte Type, uint Seq, ulong TimestampUs);

    public readonly record struct PongData(uint PingSeq, ulong PingTimestampUs);

    /// <summary>Raw phone sensor values in the phone's axes: m/s² with gravity, rad/s, rotation from phone to world.</summary>
    public readonly record struct ImuData(ulong SampleUs, Vector3 Accel, Vector3 Gyro, Quaternion Orientation, bool HasGyro, bool HasOrientation);

    public readonly record struct VideoHeader(uint FrameId, ushort Index, ushort Count, ulong CaptureUs, bool Key);

    public sealed record VideoStatusData(
        ulong RequestUs, byte State, byte Thermal, ushort Width, ushort Height, ushort Fps, uint Frames, uint EncodeUs);

    public sealed record StatusData(
        byte PhoneState, bool Usb, byte Esp32State, bool Esp32ConfigOk, uint ConfigId,
        uint ControlRx, uint ControlLost, uint ControlOld, ushort SteerUs, ushort EscUs,
        uint UsbRttUs, ushort MaxGapMs, byte Flags)
    {
        public bool ConfigRejected => (Flags & 1) != 0;
        public bool Latched => (Flags & 2) != 0;
    }

    /// <summary>Monotonic clock in µs, the timestamp of every packet we send.</summary>
    public static ulong NowUs() => (ulong)(Stopwatch.GetElapsedTime(0).Ticks / 10);

    private static byte[] Packet(byte type, uint seq, ulong timestampUs, int payload)
    {
        var b = new byte[HeaderSize + payload];
        b[0] = (byte)'R';
        b[1] = (byte)'B';
        b[2] = Version;
        b[3] = type;
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), seq);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(8), timestampUs);
        return b;
    }

    public static byte[] EncodeControl(uint seq, ulong timestampUs, short steer, ushort throttle, ushort brake)
    {
        var b = Packet(Control, seq, timestampUs, 8);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(16), steer);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(18), throttle);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(20), brake);
        // bytes 22-23: flags, reserved, 0
        return b;
    }

    public static byte[] EncodeConfig(uint seq, ulong timestampUs, uint configId, byte[] json)
    {
        var b = Packet(Config, seq, timestampUs, 4 + json.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(16), configId);
        json.CopyTo(b, 20);
        return b;
    }

    public static byte[] EncodePing(uint seq, ulong timestampUs) => Packet(Ping, seq, timestampUs, 0);

    public static bool TryHeader(ReadOnlySpan<byte> b, out Header h)
    {
        h = default;
        if (b.Length < HeaderSize || b[0] != 'R' || b[1] != 'B' || b[2] != Version) return false;
        h = new Header(b[3], BinaryPrimitives.ReadUInt32LittleEndian(b[4..]), BinaryPrimitives.ReadUInt64LittleEndian(b[8..]));
        return true;
    }

    public static bool TryPong(ReadOnlySpan<byte> b, out PongData p)
    {
        p = default;
        if (b.Length < HeaderSize + 12) return false;
        p = new PongData(BinaryPrimitives.ReadUInt32LittleEndian(b[16..]), BinaryPrimitives.ReadUInt64LittleEndian(b[20..]));
        return true;
    }

    public static bool TryImu(ReadOnlySpan<byte> b, out ImuData d)
    {
        d = default;
        if (b.Length < HeaderSize + 52) return false;
        var v = new float[10];
        for (var i = 0; i < v.Length; i++) v[i] = BinaryPrimitives.ReadSingleLittleEndian(b[(24 + 4 * i)..]);
        d = new ImuData(BinaryPrimitives.ReadUInt64LittleEndian(b[16..]),
            new Vector3(v[0], v[1], v[2]), new Vector3(v[3], v[4], v[5]), new Quaternion(v[6], v[7], v[8], v[9]),
            (b[64] & 1) != 0, (b[64] & 2) != 0);
        return true;
    }

    public static StatusData? TryStatus(ReadOnlySpan<byte> b)
    {
        if (b.Length < HeaderSize + 32) return null;
        return new StatusData(
            PhoneState: b[16],
            Usb: b[17] != 0,
            Esp32State: b[18],
            Esp32ConfigOk: b[19] != 0,
            ConfigId: BinaryPrimitives.ReadUInt32LittleEndian(b[20..]),
            ControlRx: BinaryPrimitives.ReadUInt32LittleEndian(b[24..]),
            ControlLost: BinaryPrimitives.ReadUInt32LittleEndian(b[28..]),
            ControlOld: BinaryPrimitives.ReadUInt32LittleEndian(b[32..]),
            SteerUs: BinaryPrimitives.ReadUInt16LittleEndian(b[36..]),
            EscUs: BinaryPrimitives.ReadUInt16LittleEndian(b[38..]),
            UsbRttUs: BinaryPrimitives.ReadUInt32LittleEndian(b[40..]),
            MaxGapMs: BinaryPrimitives.ReadUInt16LittleEndian(b[44..]),
            Flags: b[46]);
    }

    public static byte[] EncodeVideoRequest(uint seq, ulong timestampUs, bool key)
    {
        var b = Packet(VideoRequest, seq, timestampUs, 4);
        b[16] = (byte)(key ? 1 : 0);
        return b;
    }

    public static VideoStatusData? TryVideoStatus(ReadOnlySpan<byte> b) => b.Length < HeaderSize + 24 ? null : new VideoStatusData(
        RequestUs: BinaryPrimitives.ReadUInt64LittleEndian(b[16..]),
        State: b[24],
        Thermal: b[25],
        Width: BinaryPrimitives.ReadUInt16LittleEndian(b[26..]),
        Height: BinaryPrimitives.ReadUInt16LittleEndian(b[28..]),
        Fps: BinaryPrimitives.ReadUInt16LittleEndian(b[30..]),
        Frames: BinaryPrimitives.ReadUInt32LittleEndian(b[32..]),
        EncodeUs: BinaryPrimitives.ReadUInt32LittleEndian(b[36..]));

    /// <summary>Fields of a VIDEO packet. Its H.264 data starts at <see cref="VideoHeaderSize"/>.</summary>
    public static bool TryVideo(ReadOnlySpan<byte> b, out VideoHeader v)
    {
        v = default;
        if (b.Length <= VideoHeaderSize) return false;
        v = new VideoHeader(
            BinaryPrimitives.ReadUInt32LittleEndian(b[16..]),
            BinaryPrimitives.ReadUInt16LittleEndian(b[20..]),
            BinaryPrimitives.ReadUInt16LittleEndian(b[22..]),
            BinaryPrimitives.ReadUInt64LittleEndian(b[24..]),
            (b[32] & 1) != 0);
        return true;
    }

    public static readonly string[] PhoneStates = ["NO CONTROLLER", "DRIVING", "NETWORK TIMEOUT", "MANUAL TEST"];
    public static readonly string[] Esp32States = ["IDLE", "ARMING", "LOCKED", "ACTIVE", "FAILSAFE"];
}
