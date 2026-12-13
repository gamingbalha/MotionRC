using System.Net;
using System.Net.Sockets;
using Zeroconf;

namespace RcSimBridge.Rig;

/// <summary>UDP link to the phone: sends control / config / ping, receives pong and status on its own thread.</summary>
internal sealed class PhoneLink : IDisposable
{
    private readonly UdpClient udp = new(0, AddressFamily.InterNetwork);
    private readonly IPEndPoint phone;
    private readonly Thread receiver;
    private readonly Queue<double> rttMs = new(); // guarded by itself
    private uint controlSeq;
    private uint pingSeq;
    private uint configSeq;
    // Receive thread only
    private readonly SeqFilter statusSeq = new(), imuSeq = new();
    private readonly ClockSync clock = new();
    private long imuAgeSumUs, imuAgeCount, imuWindowUs;

    public PhoneLink(IPEndPoint phone)
    {
        this.phone = phone;
        receiver = new Thread(ReceiveLoop) { IsBackground = true, Name = "udp-rx" };
        receiver.Start();
    }

    public IPEndPoint Phone => phone;
    public long ControlSent { get; private set; }
    public long StatusReceived;
    public long StatusLost;
    public volatile Protocol.StatusData? Status;
    private long lastStatusUs;

    /// <summary>Called on the receive thread for every new sensor value.</summary>
    public volatile Action<Protocol.ImuData>? ImuReceived;
    public long ImuLost;

    public sealed record ImuStats(double Rate, double AgeMs);

    /// <summary>Sensor packets per second and the time from the phone's sensor to this PC, over the last second.</summary>
    public volatile ImuStats Imu = new(0, double.NaN);

    private long clockOffsetUs = long.MinValue;

    /// <summary>Phone clock minus PC clock in µs, or null until known.</summary>
    public long? ClockOffsetUs => Interlocked.Read(ref clockOffsetUs) is var o && o == long.MinValue ? null : o;

    /// <summary>Milliseconds since the last status packet, or null if none yet.</summary>
    public double? StatusAgeMs
    {
        get
        {
            var t = Interlocked.Read(ref lastStatusUs);
            return t == 0 ? null : (Protocol.NowUs() - (ulong)t) / 1000.0;
        }
    }

    public void SendControl(short steer, ushort throttle, ushort brake)
    {
        Send(Protocol.EncodeControl(controlSeq++, Protocol.NowUs(), steer, throttle, brake));
        ControlSent++;
    }

    public void SendPing() => Send(Protocol.EncodePing(pingSeq++, Protocol.NowUs()));

    public void SendConfig(uint configId, byte[] json) => Send(Protocol.EncodeConfig(configSeq++, Protocol.NowUs(), configId, json));

    public double[] RttSnapshot()
    {
        lock (rttMs) return rttMs.ToArray();
    }

    private void Send(byte[] packet)
    {
        try
        {
            udp.Send(packet, packet.Length, phone);
        }
        catch (SocketException)
        {
            // No route right now: the next packet tries again.
        }
    }

    private void ReceiveLoop()
    {
        var from = new IPEndPoint(IPAddress.Any, 0);
        while (true)
        {
            byte[] data;
            try
            {
                data = udp.Receive(ref from);
            }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset)
            {
                continue; // Windows reports an ICMP "port unreachable" from an earlier send here: harmless.
            }
            catch (Exception e) when (e is ObjectDisposedException or SocketException)
            {
                return; // closed
            }

            var now = Protocol.NowUs();
            if (!Protocol.TryHeader(data, out var h)) continue;
            switch (h.Type)
            {
                case Protocol.Pong when Protocol.TryPong(data, out var p):
                    clock.Add(p.PingTimestampUs, h.TimestampUs, now);
                    Interlocked.Exchange(ref clockOffsetUs, clock.OffsetUs);
                    lock (rttMs)
                    {
                        rttMs.Enqueue((now - p.PingTimestampUs) / 1000.0);
                        if (rttMs.Count > 50) rttMs.Dequeue();
                    }
                    break;
                case Protocol.Status:
                    var s = Protocol.TryStatus(data);
                    if (s == null) break;
                    if (!statusSeq.Accept(h.Seq, now)) break;
                    Interlocked.Exchange(ref StatusLost, statusSeq.Lost);
                    Interlocked.Increment(ref StatusReceived);
                    Status = s;
                    Interlocked.Exchange(ref lastStatusUs, (long)now);
                    break;
                case Protocol.Imu when Protocol.TryImu(data, out var imu):
                    if (!imuSeq.Accept(h.Seq, now)) break;
                    Interlocked.Exchange(ref ImuLost, imuSeq.Lost);
                    CountImu(imu, (long)now);
                    ImuReceived?.Invoke(imu);
                    break;
            }
        }
    }

    private void CountImu(Protocol.ImuData imu, long nowUs)
    {
        if (nowUs - imuWindowUs > 2_000_000) (imuWindowUs, imuAgeSumUs, imuAgeCount) = (nowUs, 0, 0); // start, or after a pause
        imuAgeSumUs += nowUs + (ClockOffsetUs ?? 0) - (long)imu.SampleUs;
        imuAgeCount++;
        var dt = nowUs - imuWindowUs;
        if (dt < 1_000_000) return;
        Imu = new ImuStats(imuAgeCount * 1e6 / dt, ClockOffsetUs == null ? double.NaN : imuAgeSumUs / 1000.0 / imuAgeCount);
        (imuWindowUs, imuAgeSumUs, imuAgeCount) = (nowUs, 0, 0);
    }

    public void Dispose() => udp.Dispose();

    /// <summary>Finds phones advertising _rcsimbridge._udp via mDNS.</summary>
    public static async Task<List<(string Name, IPEndPoint Endpoint)>> DiscoverAsync(TimeSpan scanTime)
    {
        var hosts = await ZeroconfResolver.ResolveAsync(Protocol.ServiceType, scanTime);
        var found = new List<(string, IPEndPoint)>();
        foreach (var host in hosts)
        {
            var ip = host.IPAddresses
                .Select(s => IPAddress.TryParse(s, out var a) ? a : null)
                .FirstOrDefault(a => a?.AddressFamily == AddressFamily.InterNetwork);
            if (ip == null) continue;
            foreach (var service in host.Services.Values) found.Add((host.DisplayName, new IPEndPoint(ip, service.Port)));
        }
        return found;
    }
}

/// <summary>Drops late and duplicate packets and counts lost ones.</summary>
internal sealed class SeqFilter
{
    private uint last;
    private ulong lastUs;
    private bool any;

    public long Lost { get; private set; }

    public bool Accept(uint seq, ulong nowUs)
    {
        // After a pause accept any number: a restarted app counts from 0 again.
        if (any && nowUs - lastUs < 1_000_000)
        {
            var d = (int)(seq - last); // signed 32 bit difference
            if (d <= 0) return false;
            Lost += d - 1;
        }
        (any, last, lastUs) = (true, seq, nowUs);
        return true;
    }
}
