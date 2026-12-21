using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace YATE.Automation.Capture;

/// <summary>
/// Encodes with Windows' own H.264 and AAC encoders through Media Foundation's sink writer, so nothing has to be
/// installed. Its COM objects are called through their tables of methods; the numbers are their places in the Windows
/// SDK's headers (mfobjects.h, mfreadwrite.h).
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class MediaFoundationEncoder : IVideoEncoder
{
    private const uint MfVersion = 0x0002_0070;
    private const uint VideoBitrate = 16_000_000;
    private const uint AacBytesPerSecond = 24_000; // 192 kbit/s

    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid SubType = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid AverageBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    private static readonly Guid InterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    private static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static readonly Guid PixelAspectRatio = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    private static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    private static readonly Guid Mpeg2Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    private static readonly Guid YuvMatrix = new("3e23d450-2c75-4d25-a00e-b91670d12327");
    private static readonly Guid NominalRange = new("c21b8ee5-b956-4071-8daf-325edf5cab11");
    private static readonly Guid Primaries = new("dbfbe4d7-0740-4ee0-8192-850ab0e21935");
    private static readonly Guid TransferFunction = new("5fb0fce9-be5c-4935-a811-ec838f8eed93");
    private static readonly Guid BitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    private static readonly Guid SamplesPerSecond = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    private static readonly Guid Channels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    private static readonly Guid AverageBytesPerSecond = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    private static readonly Guid BlockAlignment = new("322de230-9eeb-43bd-ab7a-ff412251541d");
    private static readonly Guid HardwareTransforms = new("a634a91c-822b-41b9-a494-4de4643612b0");
    private static readonly Guid Video = new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid Audio = new("73647561-0000-0010-8000-00aa00389b71");
    private static readonly Guid H264 = new("34363248-0000-0010-8000-00aa00389b71");
    private static readonly Guid Nv12 = new("3231564e-0000-0010-8000-00aa00389b71");
    private static readonly Guid Aac = new("00001610-0000-0010-8000-00aa00389b71");
    private static readonly Guid Pcm = new("00000001-0000-0010-8000-00aa00389b71");

    private readonly VideoPicture _picture;
    private readonly byte[] _nv12 = new byte[VideoRecorder.Width * VideoRecorder.Height * 3 / 2];
    private readonly int _sampleRate;
    private readonly bool _isComReady;
    private nint _writer;
    private uint _videoStream;
    private uint _audioStream;
    private long _videoFrames;
    private long _audioFrames;
    private bool _isStarted;

    private MediaFoundationEncoder(string path, int width, int height, int sampleRate, int frameSamples)
    {
        _picture = new VideoPicture(width, height);
        _sampleRate = sampleRate;
        FrameSamples = frameSamples;
        _isComReady = CoInitializeEx(0, 0) >= 0; // multithreaded
        Check(MFStartup(MfVersion, 0), "start Media Foundation");
        _isStarted = true;
        try
        {
            File.Delete(path);
            nint attributes = 0;
            Check(MFCreateAttributes(out attributes, 1), "make the writer's settings");
            try
            {
                SetUInt32(attributes, HardwareTransforms, 1);
                Check(MFCreateSinkWriterFromURL(path, 0, attributes, out _writer), "open the file");
            }
            finally
            {
                Release(attributes);
            }

            ulong size = (ulong)VideoRecorder.Width << 32 | VideoRecorder.Height;
            ulong rate = (ulong)sampleRate << 32 | (uint)frameSamples;
            _videoStream = AddStream(Video, H264, type =>
            {
                SetUInt32(type, AverageBitrate, VideoBitrate);
                SetUInt32(type, Mpeg2Profile, 100); // High
                SetVideo(type, size, rate);
            }, type =>
            {
                SetUInt32(type, DefaultStride, VideoRecorder.Width);
                SetVideo(type, size, rate);
            }, Nv12, "the H.264 encoder");
            _audioStream = AddStream(Audio, Aac, type =>
            {
                SetAudio(type);
                SetUInt32(type, AverageBytesPerSecond, AacBytesPerSecond);
            }, type =>
            {
                SetAudio(type);
                SetUInt32(type, BlockAlignment, 4);
                SetUInt32(type, AverageBytesPerSecond, (uint)sampleRate * 4);
            }, Pcm, "the AAC encoder");
            Check(Call(_writer, 5), "start writing"); // BeginWriting
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public int FrameSamples { get; }

    public void WriteVideo(int[] pixels)
    {
        _picture.ToNv12(pixels, _nv12);
        long start = _videoFrames * FrameSamples * 10_000_000L / _sampleRate;
        long end = (_videoFrames + 1) * FrameSamples * 10_000_000L / _sampleRate;
        WriteSample(_videoStream, MemoryMarshal.AsBytes(_nv12.AsSpan()), start, end - start);
        _videoFrames++;
    }

    public void WriteAudio(short[] samples)
    {
        int frames = samples.Length / 2;
        if (frames == 0)
        {
            return;
        }

        long start = _audioFrames * 10_000_000L / _sampleRate;
        long end = (_audioFrames + frames) * 10_000_000L / _sampleRate;
        WriteSample(_audioStream, MemoryMarshal.AsBytes(samples.AsSpan()), start, end - start);
        _audioFrames += frames;
    }

    public void Finish() => Check(Call(_writer, 11), "finish the file"); // Finalize

    public void Dispose()
    {
        Release(_writer);
        _writer = 0;
        if (_isStarted)
        {
            MFShutdown();
            _isStarted = false;
        }

        if (_isComReady)
        {
            CoUninitialize();
        }
    }

    private uint AddStream(Guid major, Guid output, Action<nint> setOutput, Action<nint> setInput, Guid input, string encoder)
    {
        uint stream;
        nint type = CreateType(major, output);
        try
        {
            setOutput(type);
            Check(((delegate* unmanaged[Stdcall]<nint, nint, uint*, int>)Method(_writer, 3))(_writer, type, &stream), $"set up {encoder}");
        }
        finally
        {
            Release(type);
        }

        type = CreateType(major, input);
        try
        {
            setInput(type);
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)Method(_writer, 4))(_writer, stream, type, 0), $"feed {encoder}");
        }
        finally
        {
            Release(type);
        }

        return stream;
    }

    private void SetVideo(nint type, ulong size, ulong rate)
    {
        SetUInt32(type, InterlaceMode, 2); // progressive
        SetUInt64(type, FrameSize, size);
        SetUInt64(type, FrameRate, rate);
        SetUInt64(type, PixelAspectRatio, 1UL << 32 | 1);
        SetUInt32(type, YuvMatrix, 1); // BT.709
        SetUInt32(type, NominalRange, 2); // 16-235
        SetUInt32(type, Primaries, 2); // BT.709
        SetUInt32(type, TransferFunction, 5); // 709
    }

    private void SetAudio(nint type)
    {
        SetUInt32(type, BitsPerSample, 16);
        SetUInt32(type, SamplesPerSecond, (uint)_sampleRate);
        SetUInt32(type, Channels, 2);
    }

    private void WriteSample(uint stream, ReadOnlySpan<byte> data, long time, long duration)
    {
        Check(MFCreateMemoryBuffer((uint)data.Length, out nint buffer), "make a buffer");
        nint sample = 0;
        try
        {
            byte* bytes;
            Check(((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, int>)Method(buffer, 3))(buffer, &bytes, null, null), "fill a buffer");
            data.CopyTo(new Span<byte>(bytes, data.Length));
            ((delegate* unmanaged[Stdcall]<nint, int>)Method(buffer, 4))(buffer); // Unlock
            Check(((delegate* unmanaged[Stdcall]<nint, uint, int>)Method(buffer, 6))(buffer, (uint)data.Length), "fill a buffer");
            Check(MFCreateSample(out sample), "make a sample");
            Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)Method(sample, 42))(sample, buffer), "make a sample"); // AddBuffer
            Check(((delegate* unmanaged[Stdcall]<nint, long, int>)Method(sample, 36))(sample, time), "time a sample");
            Check(((delegate* unmanaged[Stdcall]<nint, long, int>)Method(sample, 38))(sample, duration), "time a sample");
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint, int>)Method(_writer, 6))(_writer, stream, sample), "encode");
        }
        finally
        {
            Release(sample);
            Release(buffer);
        }
    }

    private static nint CreateType(Guid major, Guid sub)
    {
        Check(MFCreateMediaType(out nint type), "make a media type");
        SetGuid(type, MajorType, major);
        SetGuid(type, SubType, sub);
        return type;
    }

    private static void* Method(nint obj, int slot) => (*(void***)obj)[slot];

    private static int Call(nint obj, int slot) => ((delegate* unmanaged[Stdcall]<nint, int>)Method(obj, slot))(obj);

    private static void SetUInt32(nint attributes, Guid key, uint value) =>
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)Method(attributes, 21))(attributes, &key, value), "set a value");

    private static void SetUInt64(nint attributes, Guid key, ulong value) =>
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, ulong, int>)Method(attributes, 22))(attributes, &key, value), "set a value");

    private static void SetGuid(nint attributes, Guid key, Guid value) =>
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Method(attributes, 24))(attributes, &key, &value), "set a value");

    private static void Release(nint obj)
    {
        if (obj != 0)
        {
            ((delegate* unmanaged[Stdcall]<nint, uint>)Method(obj, 2))(obj);
        }
    }

    private static void Check(int result, string doing)
    {
        if (result < 0)
        {
            throw new IOException($"Windows could not {doing} (0x{result:X8}: {Marshal.GetExceptionForHR(result)?.Message})");
        }
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(nint reserved, uint model);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("mfplat.dll")]
    private static extern int MFStartup(uint version, uint flags);

    [DllImport("mfplat.dll")]
    private static extern int MFShutdown();

    [DllImport("mfplat.dll")]
    private static extern int MFCreateAttributes(out nint attributes, uint size);

    [DllImport("mfplat.dll")]
    private static extern int MFCreateMediaType(out nint type);

    [DllImport("mfplat.dll")]
    private static extern int MFCreateSample(out nint sample);

    [DllImport("mfplat.dll")]
    private static extern int MFCreateMemoryBuffer(uint length, out nint buffer);

    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
    private static extern int MFCreateSinkWriterFromURL(string url, nint byteStream, nint attributes, out nint writer);

    internal sealed class Factory : IVideoEncoderFactory
    {
        public string Name => "Windows' encoders";

        public IVideoEncoder Create(string path, int width, int height, int sampleRate, int frameSamples) =>
            new MediaFoundationEncoder(path, width, height, sampleRate, frameSamples);
    }
}
