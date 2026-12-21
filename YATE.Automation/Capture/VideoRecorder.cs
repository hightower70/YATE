using System.Collections.Concurrent;
using YATE.Core.Emulation;
using YATE.Core.Platform;

namespace YATE.Automation.Capture;

public enum VideoEncoderKind
{
    /// <summary>ffmpeg if it is found, otherwise Windows' own encoders.</summary>
    Automatic,
    Ffmpeg,
    Windows
}

/// <summary>
/// Records the machine's picture and sound into an MP4 file (H.264 and AAC) as it runs, in the machine's time: a
/// machine that runs faster or slower than real time still gives a video of the right speed. The picture is the
/// machine's pixels at the TV's 4:3 aspect, 1536 × 1152: every line four times, the pixels averaged across. Picture
/// styles are not recorded. The frames are taken where the session completes them, and encoded on a thread of their own.
/// </summary>
public sealed class VideoRecorder : IDisposable
{
    public const int Width = 1536;
    public const int Height = 1152;

    private const int QueueLength = 50; // frames, a second; the machine waits when the encoder falls behind

    private readonly EmulatorSession _session;
    private readonly IVideoEncoderFactory _factory;
    private readonly BlockingCollection<(int[] Pixels, short[] Samples)> _frames = new(QueueLength);
    private readonly Thread _thread;
    private readonly int _sampleRate;
    private Exception? _error;
    private long _sampleFrames;
    private long _videoFrames;
    private int _pictureWidth;
    private int _pictureHeight;
    private bool _isStopped;

    private VideoRecorder(EmulatorSession session, string path, IVideoEncoderFactory factory)
    {
        _session = session;
        _factory = factory;
        Path = path;
        _sampleRate = session.Core.Sound.SampleRate;
        _thread = new Thread(Encode) { IsBackground = true, Name = "Video recording" };
        _thread.Start();
        session.AudioFrameReady += OnFrame;
    }

    public string Path { get; }

    /// <summary>What encodes: ffmpeg's file or Windows.</summary>
    public string EncoderName => _factory.Name;

    /// <summary>The machine's time recorded so far.</summary>
    public TimeSpan Duration => TimeSpan.FromSeconds(Interlocked.Read(ref _sampleFrames) / (double)_sampleRate);

    /// <summary>The encoder failed; the recording has stopped taking frames.</summary>
    public Exception? Error => Volatile.Read(ref _error);

    /// <summary>Starts recording the frames the session completes from now on.</summary>
    /// <param name="ffmpeg">An ffmpeg program to use; null looks for one, see <see cref="FfmpegEncoder.Find"/>.</param>
    /// <exception cref="InvalidOperationException">There is no encoder for <paramref name="kind"/>.</exception>
    public static VideoRecorder Start(EmulatorSession session, string path, VideoEncoderKind kind = VideoEncoderKind.Automatic, string? ffmpeg = null)
    {
        string full = System.IO.Path.GetFullPath(path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        return new VideoRecorder(session, full, ChooseEncoder(kind, ffmpeg));
    }

    /// <summary>The encoder <see cref="Start"/> would use, or why there is none.</summary>
    public static string DescribeEncoder(VideoEncoderKind kind = VideoEncoderKind.Automatic, string? ffmpeg = null)
    {
        try
        {
            return ChooseEncoder(kind, ffmpeg).Name;
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Ends the recording and writes the file; it may take a few seconds.</summary>
    /// <exception cref="IOException">The encoder failed.</exception>
    public void Stop()
    {
        if (_isStopped)
        {
            return;
        }

        _isStopped = true;
        _session.AudioFrameReady -= OnFrame;
        _frames.CompleteAdding();
        _thread.Join();
        if (_error is { } error)
        {
            throw new IOException($"The video was not written: {error.Message}", error);
        }
    }

    public void Dispose()
    {
        try
        {
            Stop();
        }
        catch (IOException)
        {
        }

        _frames.Dispose();
    }

    private static IVideoEncoderFactory ChooseEncoder(VideoEncoderKind kind, string? ffmpeg)
    {
        if (kind != VideoEncoderKind.Windows && FfmpegEncoder.Find(ffmpeg) is { } program)
        {
            return new FfmpegEncoder.Factory(program);
        }

        if (kind != VideoEncoderKind.Ffmpeg && OperatingSystem.IsWindows())
        {
            return new MediaFoundationEncoder.Factory();
        }

        throw new InvalidOperationException(kind == VideoEncoderKind.Windows
            ? "Windows' encoders are only on Windows."
            : "Recording needs ffmpeg: install it (for example apt install ffmpeg, brew install ffmpeg), put it on the PATH or name it in YATE_FFMPEG.");
    }

    // On the emulation thread, holding the session's lock: only copies.
    private void OnFrame(ReadOnlySpan<short> samples)
    {
        if (_frames.IsAddingCompleted || Error is not null)
        {
            return;
        }

        HostVideoFrame frame = _session.Core.Video.GetCompletedFrame();
        if (frame.Int32Pixels is not { } pixels || frame.PixelFormat != HostVideoPixelFormat.Bgr32)
        {
            return;
        }

        _pictureWidth = frame.Width;
        _pictureHeight = frame.Height;
        int[] copy = pixels.AsSpan(0, frame.Width * frame.Height).ToArray();
        try
        {
            _frames.Add((copy, samples.ToArray()));
        }
        catch (InvalidOperationException)
        {
            // stopped meanwhile
        }
    }

    private void Encode()
    {
        IVideoEncoder? encoder = null;
        try
        {
            foreach ((int[] pixels, short[] samples) in _frames.GetConsumingEnumerable())
            {
                if (encoder is null)
                {
                    // The frame rate is the machine's: its first frame's length in samples.
                    int frameSamples = Math.Max(1, samples.Length / 2);
                    encoder = _factory.Create(Path, _pictureWidth, _pictureHeight, _sampleRate, frameSamples);
                }

                encoder.WriteAudio(samples);
                long sampleFrames = Interlocked.Add(ref _sampleFrames, samples.Length / 2);

                // As many pictures as keep the video with the sound: now and then one twice or none.
                long due = (long)Math.Round(sampleFrames / (double)encoder.FrameSamples);
                while (_videoFrames < due)
                {
                    encoder.WriteVideo(pixels);
                    _videoFrames++;
                }
            }

            encoder?.Finish();
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _error, ex);
            // Let the session go on: take what is still queued.
            while (_frames.TryTake(out _))
            {
            }
        }
        finally
        {
            encoder?.Dispose();
        }
    }
}

internal interface IVideoEncoderFactory
{
    string Name { get; }

    /// <param name="frameSamples">Sound samples a frame lasts, which sets the frame rate.</param>
    IVideoEncoder Create(string path, int width, int height, int sampleRate, int frameSamples);
}

/// <summary>Writes one MP4 file; used by one thread.</summary>
internal interface IVideoEncoder : IDisposable
{
    int FrameSamples { get; }

    /// <param name="pixels">The machine's picture, BGR32.</param>
    void WriteVideo(int[] pixels);

    /// <param name="samples">Interleaved stereo.</param>
    void WriteAudio(short[] samples);

    /// <summary>Completes the file.</summary>
    void Finish();
}

/// <summary>The machine's picture at the TV's 4:3 aspect, in the colours of a video file (BT.709, 16-235).</summary>
internal sealed class VideoPicture
{
    private readonly int _width;
    private readonly int _height;
    private readonly int[] _left;
    private readonly float[] _leftShare;

    public VideoPicture(int width, int height)
    {
        _width = width;
        _height = height;
        // Each column of the video covers part of one or two pixels.
        _left = new int[VideoRecorder.Width];
        _leftShare = new float[VideoRecorder.Width];
        double step = width / (double)VideoRecorder.Width;
        for (int x = 0; x < VideoRecorder.Width; x++)
        {
            double start = x * step;
            int pixel = Math.Min(width - 1, (int)start);
            double end = start + step;
            _left[x] = pixel;
            _leftShare[x] = (float)(Math.Min(end, pixel + 1) - start) / (float)step;
        }
    }

    /// <summary>The picture as NV12: a plane of Y, then U and V together at half the size.</summary>
    public void ToNv12(int[] pixels, Span<byte> nv12)
    {
        Span<float> r = stackalloc float[VideoRecorder.Width];
        Span<float> g = stackalloc float[VideoRecorder.Width];
        Span<float> b = stackalloc float[VideoRecorder.Width];
        Span<byte> y = stackalloc byte[VideoRecorder.Width];
        Span<byte> uv = stackalloc byte[VideoRecorder.Width];
        int linesPerRow = VideoRecorder.Height / _height; // 4 for 288 lines
        int chromaStart = VideoRecorder.Width * VideoRecorder.Height;
        for (int line = 0; line < _height; line++)
        {
            ReadOnlySpan<int> row = pixels.AsSpan(line * _width, _width);
            for (int x = 0; x < VideoRecorder.Width; x++)
            {
                int left = row[_left[x]];
                int right = row[Math.Min(_width - 1, _left[x] + 1)];
                float share = _leftShare[x];
                r[x] = Mix(left >> 16, right >> 16, share);
                g[x] = Mix(left >> 8, right >> 8, share);
                b[x] = Mix(left, right, share);
            }

            for (int x = 0; x < VideoRecorder.Width; x += 2)
            {
                y[x] = Luma(r[x], g[x], b[x]);
                y[x + 1] = Luma(r[x + 1], g[x + 1], b[x + 1]);
                float rr = (r[x] + r[x + 1]) / 2;
                float gg = (g[x] + g[x + 1]) / 2;
                float bb = (b[x] + b[x + 1]) / 2;
                uv[x] = ToByte(128 + (-0.1006f * rr - 0.3386f * gg + 0.4392f * bb) * 255);
                uv[x + 1] = ToByte(128 + (0.4392f * rr - 0.3989f * gg - 0.0403f * bb) * 255);
            }

            for (int i = 0; i < linesPerRow; i++)
            {
                int videoLine = line * linesPerRow + i;
                y.CopyTo(nv12[(videoLine * VideoRecorder.Width)..]);
                if (videoLine % 2 == 0)
                {
                    uv.CopyTo(nv12[(chromaStart + videoLine / 2 * VideoRecorder.Width)..]);
                }
            }
        }
    }

    private static float Mix(int left, int right, float share) => ((left & 0xff) * share + (right & 0xff) * (1 - share)) / 255f;

    private static byte Luma(float r, float g, float b) => ToByte(16 + (0.1826f * r + 0.6142f * g + 0.0620f * b) * 255);

    private static byte ToByte(float value) => (byte)Math.Clamp(MathF.Round(value), 0, 255);
}
