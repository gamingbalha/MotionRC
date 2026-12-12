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
    private uint lastStatusSeq;
    private bool haveStatusSeq;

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
                    lock (rttMs)
                    {
                        rttMs.Enqueue((now - p.PingTimestampUs) / 1000.0);
                        if (rttMs.Count > 50) rttMs.Dequeue();
                    }
                    break;
                case Protocol.Status:
                    var s = Protocol.TryStatus(data);
                    if (s == null) break;
                    // After a pause accept any number: a restarted app counts from 0 again.
                    if (haveStatusSeq && now - (ulong)lastStatusUs < 1_000_000)
                    {
                        var d = (int)(h.Seq - lastStatusSeq); // signed 32 bit difference
                        if (d <= 0) break; // late or duplicate
                        Interlocked.Add(ref StatusLost, d - 1);
                    }
                    haveStatusSeq = true;
                    lastStatusSeq = h.Seq;
                    Interlocked.Increment(ref StatusReceived);
                    Status = s;
                    Interlocked.Exchange(ref lastStatusUs, (long)now);
                    break;
            }
        }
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
