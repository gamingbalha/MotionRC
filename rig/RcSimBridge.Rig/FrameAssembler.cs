namespace RcSimBridge.Rig;

/// <summary>
/// Puts video fragments back together (PROTOCOL.md 3.3). Keeps only the newest frame: an incomplete one is
/// dropped as soon as a newer one starts. After a loss it returns nothing until the next key frame,
/// because the frames in between refer to the missing one.
/// </summary>
internal sealed class FrameAssembler
{
    public const int MaxFragments = 4096; // 4.7 MB, far above any real frame: limits what a broken packet can allocate

    private bool any;
    private uint id;
    private byte[] data = [];
    private bool[] have = [];
    private int missing; // 0 = this frame is complete or given up
    private int size;

    /// <summary>True while the decoder cannot continue: ask the phone for a key frame.</summary>
    public bool NeedKey { get; private set; } = true;
    public long FramesLost { get; private set; }

    /// <summary>The decoder lost its state: continue at the next key frame.</summary>
    public void Reset() => NeedKey = true;

    /// <summary>The stream paused. The app may have been restarted and count from 0 again, so accept any frame id.</summary>
    public void Restart()
    {
        any = false;
        NeedKey = true;
    }

    /// <summary>Returns the frame that this fragment completed, or null.</summary>
    public byte[]? Add(in Protocol.VideoHeader h, ReadOnlySpan<byte> payload)
    {
        if (h.Count is 0 or > MaxFragments || h.Index >= h.Count || payload.Length is 0 or > Protocol.VideoData) return null;
        if (h.Index < h.Count - 1 && payload.Length != Protocol.VideoData) return null;

        var step = (int)(h.FrameId - id); // signed 32 bit difference, so wrap-around works
        if (!any || step > 0)
        {
            var lost = any ? step - 1 + (missing > 0 ? 1 : 0) : 0;
            if (lost > 0)
            {
                FramesLost += lost;
                NeedKey = true;
            }
            any = true;
            id = h.FrameId;
            missing = h.Count;
            size = 0;
            have = new bool[h.Count];
            data = new byte[h.Count * Protocol.VideoData];
        }
        else if (step < 0 || missing == 0 || h.Count != have.Length || have[h.Index])
        {
            return null; // late or duplicate
        }

        payload.CopyTo(data.AsSpan(h.Index * Protocol.VideoData));
        have[h.Index] = true;
        size += payload.Length;
        if (--missing > 0) return null;

        if (NeedKey && !h.Key) return null;
        NeedKey = false;
        return data[..size];
    }
}
