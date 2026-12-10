using System.Buffers.Binary;
using System.Diagnostics;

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

    public readonly record struct Header(byte Type, uint Seq, ulong TimestampUs);

    public readonly record struct PongData(uint PingSeq, ulong PingTimestampUs);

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

    public static readonly string[] PhoneStates = ["NO CONTROLLER", "DRIVING", "NETWORK TIMEOUT", "MANUAL TEST"];
    public static readonly string[] Esp32States = ["IDLE", "ARMING", "LOCKED", "ACTIVE", "FAILSAFE"];
}
