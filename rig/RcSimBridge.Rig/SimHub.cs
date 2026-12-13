using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace RcSimBridge.Rig;

/// <summary>
/// Sends motion to SimHub (External Sim Integration, UDP). The packet layout belongs to rig/simhub/rc-sim-bridge.simdef:
/// after any change of the fields in SimHub's "Sim definition editor", update the constants and <see cref="Encode"/>.
/// </summary>
internal sealed class SimHubSender : IDisposable
{
    public const string DefinitionId = "4ad9a012-9f5d-4496-bb81-655763706ecd";
    public const uint GameSignature = 0xBA9BF91D;
    public const uint TelemetrySignature = 0x011F3258;
    public const int PacketSize = 79;

    private readonly Socket socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    private readonly IPEndPoint target;
    private readonly ulong emitterId = (ulong)Random.Shared.NextInt64(1, long.MaxValue);
    private readonly ulong sessionId = (ulong)Random.Shared.NextInt64(1, long.MaxValue);
    private readonly long startUs = (long)Protocol.NowUs();
    private ulong counter;

    public SimHubSender(IPEndPoint target) => this.target = target;

    /// <param name="paused">No live motion right now. SimHub wants packets all the same.</param>
    public void Send(CarMotion m, bool paused = false, bool running = true)
    {
        var seconds = ((long)Protocol.NowUs() - startUs) / 1e6;
        try
        {
            socket.SendTo(Encode(m, emitterId, ++counter, sessionId, running, paused, seconds), target);
        }
        catch (SocketException)
        {
            // SimHub is not running (Windows reports that on a later send): the next packet tries again.
        }
    }

    /// <summary>
    /// Little-endian, no gaps. SimHub counts pitch nose down and yaw rate to the right as positive: the opposite of ours.
    /// Sway: SimHub's generated code says "positive is an acceleration to the right", but measured with 9.13.5 its effect
    /// "Sway to roll, lean outward" then leans inward. So sway goes out with our sign, positive to the left.
    /// </summary>
    public static byte[] Encode(CarMotion m, ulong emitter, ulong counter, ulong session, bool running, bool paused, double seconds)
    {
        var b = new byte[PacketSize];
        var s = b.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(s, GameSignature);
        BinaryPrimitives.WriteUInt32LittleEndian(s[4..], TelemetrySignature);
        BinaryPrimitives.WriteUInt16LittleEndian(s[8..], 1); // layout version 1.0
        BinaryPrimitives.WriteUInt64LittleEndian(s[12..], emitter);
        // byte 20: packet type, always 0
        BinaryPrimitives.WriteUInt64LittleEndian(s[21..], counter);
        b[29] = (byte)(running ? 1 : 0);
        b[30] = (byte)(paused ? 1 : 0);
        BinaryPrimitives.WriteUInt64LittleEndian(s[31..], session);
        // byte 39: replay
        b[40] = 1; // user in control
        // bytes 41, 42: AI in control, spectator
        BinaryPrimitives.WriteDoubleLittleEndian(s[43..], seconds);
        // bytes 51 to 54: physics discontinuity counter. Our motion never jumps, it fades.
        ReadOnlySpan<double> fields = [-m.Pitch, m.Roll, -m.YawRate, m.Surge, m.Sway, m.Heave];
        for (var i = 0; i < fields.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(s[(55 + 4 * i)..], (float)fields[i]);
        return b;
    }

    /// <summary>
    /// Tells SimHub where our definition is, so that "RC Sim Bridge" appears in its list. SimHub recommends to do this at
    /// every start: the path stays right when the program moves. Returns a problem in words, or null.
    /// </summary>
    public static string? Register()
    {
        var simHub = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimHub");
        if (!Directory.Exists(simHub)) return "SimHub is not installed for this user";
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(simHub, "ExternalSims", "Registrations"));
            File.WriteAllText(Path.Combine(folder.FullName, DefinitionId + ".simlink"),
                Path.Combine(AppContext.BaseDirectory, "simhub", "rc-sim-bridge.simdef"));
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "cannot register at SimHub: " + e.Message;
        }
    }

    public void Dispose() => socket.Dispose();
}
