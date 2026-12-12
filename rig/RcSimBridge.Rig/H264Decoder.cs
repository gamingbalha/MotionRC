using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace RcSimBridge.Rig;

/// <summary>A decoded picture: NV12, one byte of brightness per pixel, then the colors at a quarter of the size.</summary>
internal sealed class Picture
{
    public byte[] Data = [];
    public int Width, Height, Stride, ColorOffset;
    public ulong CaptureUs;
    public ulong ReceivedUs;
}

/// <summary>The H.264 decoder built into Windows (Media Foundation), in low latency mode. Use from one thread.</summary>
internal sealed class H264Decoder : IDisposable
{
    // CODECAPI_AVLowLatencyMode. Without it the decoder holds several frames back.
    // https://learn.microsoft.com/windows/win32/medfound/codecapi-avlowlatencymode
    private static readonly Guid LowLatencyMode = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    private const uint SyncTransforms = 1; // MFT_ENUM_FLAG_SYNCMFT: software interface, simple call and return

    private readonly IMFTransform transform;
    private int width, height, stride, rows, left, top;

    public H264Decoder()
    {
        MediaFactory.MFStartup(true).CheckError();
        var input = new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = VideoFormatGuids.H264 };
        using var found = MediaFactory.MFTEnumEx(TransformCategoryGuids.VideoDecoder, SyncTransforms, input, null);
        transform = found.FirstOrDefault()?.ActivateObject<IMFTransform>()
                    ?? throw new InvalidOperationException("Windows has no H.264 decoder. On Windows N install the Media Feature Pack.");
        transform.Attributes.Set(LowLatencyMode, 1u).CheckError();

        using var type = MediaFactory.MFCreateMediaType();
        type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        type.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.H264);
        transform.SetInputType(0, type, 0);
        SelectOutput();
        transform.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, 0);
    }

    /// <summary>Decodes one frame. Calls <paramref name="output"/> for every picture that is ready (normally exactly one).</summary>
    public void Decode(byte[] frame, ulong captureUs, Func<Picture> target, Action<Picture> output)
    {
        using (var buffer = MediaFactory.MFCreateMemoryBuffer(frame.Length))
        using (var sample = MediaFactory.MFCreateSample())
        {
            buffer.Lock(out var p, out _, out _);
            Marshal.Copy(frame, 0, p, frame.Length);
            buffer.Unlock();
            buffer.CurrentLength = frame.Length;
            sample.AddBuffer(buffer);
            sample.SampleTime = (long)captureUs * 10; // comes back with the picture
            transform.ProcessInput(0, sample, 0);
        }

        while (true)
        {
            using var buffer = MediaFactory.MFCreateMemoryBuffer(transform.GetOutputStreamInfo(0).Size);
            using var sample = MediaFactory.MFCreateSample();
            sample.AddBuffer(buffer);
            var data = new OutputDataBuffer { Sample = sample };
            var result = transform.ProcessOutput(ProcessOutputFlags.None, 1, ref data, out _);
            data.Events?.Dispose();
            if (result == ResultCode.TransformNeedMoreInput) return;
            if (result == ResultCode.TransformStreamChange)
            {
                SelectOutput(); // the first frame, or the phone changed the size
                continue;
            }
            result.CheckError();
            var picture = target();
            Copy(buffer, picture);
            picture.CaptureUs = (ulong)(sample.SampleTime / 10);
            output(picture);
        }
    }

    /// <summary>Forgets everything after an error. Continue with a key frame.</summary>
    public void Flush() => transform.ProcessMessage(TMessageType.MessageCommandFlush, 0);

    private void SelectOutput()
    {
        for (var i = 0; ; i++)
        {
            using var type = transform.GetOutputAvailableType(0, i); // throws after the last one
            if (type.GetGUID(MediaTypeAttributeKeys.Subtype) != VideoFormatGuids.NV12) continue;
            transform.SetOutputType(0, type, 0);

            // The decoder works in blocks of 16 pixels: 1080 lines come as 1088. The aperture is the visible part.
            var full = type.GetUInt64(MediaTypeAttributeKeys.FrameSize);
            width = (int)(full >> 32);
            height = rows = (int)(full & 0xFFFFFFFF);
            stride = type.GetUInt32(MediaTypeAttributeKeys.DefaultStride, out var s).Success ? (int)s : width;
            left = top = 0;
            var area = new byte[16]; // MFVideoArea: x and y as 16.16 fixed point, then width and height
            if (type.GetBlob(MediaTypeAttributeKeys.MinimumDisplayAperture, area).Success)
            {
                left = BitConverter.ToInt16(area, 2);
                top = BitConverter.ToInt16(area, 6);
                width = BitConverter.ToInt32(area, 8);
                height = BitConverter.ToInt32(area, 12);
            }
            return;
        }
    }

    private void Copy(IMFMediaBuffer buffer, Picture to)
    {
        var lines = height + height / 2;
        if (to.Data.Length != stride * lines) to.Data = new byte[stride * lines];
        to.Width = width;
        to.Height = height;
        to.Stride = stride;
        to.ColorOffset = stride * height;
        buffer.Lock(out var p, out _, out var length);
        try
        {
            if (length < stride * (rows + top / 2 + height / 2)) throw new InvalidDataException("decoded picture is too small");
            // Rows are copied whole. The last row may be short by "left" bytes, and left is normally 0.
            Marshal.Copy(p + top * stride + left, to.Data, 0, stride * height - left);
            Marshal.Copy(p + (rows + top / 2) * stride + left, to.Data, to.ColorOffset, stride * (height / 2) - left);
        }
        finally
        {
            buffer.Unlock();
        }
    }

    public void Dispose()
    {
        transform.Dispose();
        MediaFactory.MFShutdown();
    }
}
