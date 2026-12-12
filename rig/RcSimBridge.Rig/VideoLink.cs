using System.Net;
using System.Net.Sockets;
using SharpGen.Runtime;

namespace RcSimBridge.Rig;

/// <summary>
/// Receives and decodes the phone's video (PROTOCOL.md section 3) on its own thread.
/// Keeps only the newest picture: there is no queue that could add delay.
/// </summary>
internal sealed class VideoLink : IDisposable
{
    private readonly Socket socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    private readonly IPEndPoint phone;
    private readonly Action onPicture;
    private readonly Timer requests;
    private readonly FrameAssembler assembler = new(); // receive thread only
    private readonly ClockSync clock = new(); // receive thread only
    private readonly Lock swap = new();
    private Picture back = new(), ready = new();
    private bool fresh;
    private volatile bool needKey = true;
    private long lastRequestUs;
    private uint requestSeq;
    private long lastStatusUs;
    private ulong lastVideoUs; // receive thread only

    public volatile Protocol.VideoStatusData? Status;
    public long Bytes, FramesDecoded, FramesLost, DecodeErrors, DecodeUs;
    /// <summary>Phone clock minus PC clock in µs, or long.MinValue until known.</summary>
    public long ClockOffsetUs = long.MinValue;
    public long RttUs;
    public volatile string? Error;

    /// <param name="onPicture">Called on the receive thread when a new picture is ready.</param>
    public VideoLink(IPAddress phone, Action onPicture)
    {
        this.phone = new IPEndPoint(phone, Protocol.VideoPort);
        this.onPicture = onPicture;
        socket.ReceiveBufferSize = 4 << 20; // a key frame arrives as a burst of 100 packets and more
        socket.Bind(new IPEndPoint(IPAddress.Any, 0));
        new Thread(ReceiveLoop) { IsBackground = true, Name = "video-rx" }.Start();
        requests = new Timer(_ => Request(), null, 0, 20);
    }

    public double? StatusAgeMs
    {
        get
        {
            var t = Interlocked.Read(ref lastStatusUs);
            return t == 0 ? null : ((long)Protocol.NowUs() - t) / 1000.0;
        }
    }

    /// <summary>Swaps <paramref name="mine"/> for the newest picture. False if there is no new one.</summary>
    public bool TryTake(ref Picture mine)
    {
        lock (swap)
        {
            if (!fresh) return false;
            (mine, ready) = (ready, mine);
            fresh = false;
            return true;
        }
    }

    /// <summary>Keeps the stream alive. After a loss it asks for a key frame, again every 100 ms until one arrives.</summary>
    private void Request()
    {
        var now = (long)Protocol.NowUs();
        var last = Interlocked.Read(ref lastRequestUs);
        if (now - last < (needKey ? 100_000 : 200_000)) return;
        if (Interlocked.CompareExchange(ref lastRequestUs, now, last) != last) return; // timer calls can overlap
        try
        {
            socket.SendTo(Protocol.EncodeVideoRequest(Interlocked.Increment(ref requestSeq), (ulong)now, needKey), phone);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            // No route right now, or closed: the next one tries again.
        }
    }

    private void ReceiveLoop()
    {
        H264Decoder decoder;
        try
        {
            decoder = new H264Decoder();
        }
        catch (Exception e) when (e is SharpGenException or InvalidOperationException or DllNotFoundException)
        {
            Error = "Cannot start the video decoder: " + e.Message;
            return;
        }

        using (decoder)
        {
            var buffer = new byte[2048];
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            while (true)
            {
                int n;
                try
                {
                    n = socket.ReceiveFrom(buffer, ref from);
                }
                catch (SocketException e) when (e.SocketErrorCode is SocketError.ConnectionReset or SocketError.MessageSize)
                {
                    continue; // "port unreachable" from an earlier send, or a packet that is not ours
                }
                catch (Exception e) when (e is SocketException or ObjectDisposedException)
                {
                    return; // closed
                }
                if (!((IPEndPoint)from).Address.Equals(phone.Address)) continue;
                var now = Protocol.NowUs();
                var packet = buffer.AsSpan(0, n);
                if (!Protocol.TryHeader(packet, out var h)) continue;
                if (h.Type == Protocol.VideoStatus && Protocol.TryVideoStatus(packet) is { } st)
                {
                    clock.Add(st.RequestUs, h.TimestampUs, now);
                    Interlocked.Exchange(ref ClockOffsetUs, clock.OffsetUs);
                    Interlocked.Exchange(ref RttUs, clock.LastRttUs);
                    Interlocked.Exchange(ref lastStatusUs, (long)now);
                    Status = st;
                }
                else if (h.Type == Protocol.Video && Protocol.TryVideo(packet, out var v))
                {
                    Interlocked.Add(ref Bytes, n);
                    if (now - lastVideoUs > 1_000_000) assembler.Restart();
                    lastVideoUs = now;
                    var frame = assembler.Add(v, packet[Protocol.VideoHeaderSize..]);
                    Interlocked.Exchange(ref FramesLost, assembler.FramesLost);
                    if (frame != null) Decode(decoder, frame, v.CaptureUs, now);
                    var was = needKey;
                    needKey = assembler.NeedKey;
                    if (needKey && !was) Request(); // at once, not at the next timer tick
                }
            }
        }
    }

    private void Decode(H264Decoder decoder, byte[] frame, ulong captureUs, ulong receivedUs)
    {
        try
        {
            decoder.Decode(frame, captureUs, () => back, picture =>
            {
                picture.ReceivedUs = receivedUs;
                lock (swap)
                {
                    (back, ready) = (ready, back);
                    fresh = true;
                }
                Interlocked.Increment(ref FramesDecoded);
                Interlocked.Exchange(ref DecodeUs, (long)(Protocol.NowUs() - receivedUs));
                onPicture();
            });
        }
        catch (Exception e) when (e is SharpGenException or InvalidDataException)
        {
            Interlocked.Increment(ref DecodeErrors);
            assembler.Reset();
            try
            {
                decoder.Flush();
            }
            catch (SharpGenException)
            {
                Error = "The video decoder stopped: " + e.Message;
            }
        }
    }

    public void Dispose()
    {
        requests.Dispose();
        socket.Dispose();
    }
}

/// <summary>
/// Estimates the phone's clock from request / status pairs. The fastest of the last 50 is the best one:
/// waiting in a queue only ever makes the round trip longer, and lopsided.
/// </summary>
internal sealed class ClockSync
{
    private readonly Queue<(long Rtt, long Offset)> samples = new();

    public long OffsetUs { get; private set; }
    public long LastRttUs { get; private set; }

    public void Add(ulong sentUs, ulong phoneUs, ulong nowUs)
    {
        LastRttUs = (long)(nowUs - sentUs);
        samples.Enqueue((LastRttUs, (long)phoneUs - (long)sentUs - LastRttUs / 2));
        if (samples.Count > 50) samples.Dequeue();
        OffsetUs = samples.MinBy(s => s.Rtt).Offset;
    }
}
