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
/// If the encoder falls behind, a machine running in real time keeps its speed and the video repeats pictures; one that
/// runs as fast as it can waits, so that nothing is lost.
/// </summary>
public sealed class VideoRecorder : IDisposable
{
    public const int Width = 1536;
    public const int Height = 1152;

    private const int QueueLength = 50; // pictures, a second

    private readonly EmulatorSession _session;
    private readonly IVideoEncoderFactory _factory;
    private readonly BlockingCollection<(int[]? Pixels, short[] Samples)> _frames = new(); // no picture: the last one again
    private readonly SemaphoreSlim _freePictures = new(QueueLength);
    private readonly ConcurrentBag<int[]> _pictures = []; // used before; a new one for each frame would keep the garbage collector busy
    private readonly Thread _thread;
    private readonly int _sampleRate;
    private Exception? _error;
    private long _sampleFrames;
    private long _videoFrames;
    private int _repeatedPictures;
    private int _pictureWidth;
    private int _pictureHeight;
    private bool _isStopped;

    internal VideoRecorder(EmulatorSession session, string path, IVideoEncoderFactory factory)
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

    /// <summary>Pictures the encoder was too slow for; the video shows the one before instead.</summary>
    public int RepeatedPictures => Volatile.Read(ref _repeatedPictures);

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
        int[]? copy = null;
        if (TakePlace())
        {
            int length = frame.Width * frame.Height;
            if (!_pictures.TryTake(out copy) || copy.Length != length)
            {
                copy = new int[length];
            }

            pixels.AsSpan(0, length).CopyTo(copy);
        }
        else
        {
            Interlocked.Increment(ref _repeatedPictures);
        }

        try
        {
            _frames.Add((copy, samples.ToArray()));
        }
        catch (InvalidOperationException)
        {
            // stopped meanwhile
        }
    }

    /// <summary>Whether the queue takes another picture.</summary>
    private bool TakePlace()
    {
        if (_session.IsInRealTime)
        {
            return _freePictures.Wait(0);
        }

        while (!_freePictures.Wait(100))
        {
            if (Error is not null)
            {
                return false; // nobody makes place any more
            }
        }

        return true;
    }

    private void Encode()
    {
        IVideoEncoder? encoder = null;
        try
        {
            int[]? pixels = null;
            foreach ((int[]? next, short[] samples) in _frames.GetConsumingEnumerable())
            {
                if (next is not null)
                {
                    if (pixels is not null)
                    {
                        _pictures.Add(pixels);
                    }

                    pixels = next;
                    _freePictures.Release();
                }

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
                while (_videoFrames < due && pixels is not null)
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
    private const int ColorCacheSize = 1024; // a power of 2; the TVC shows 16 colours, some cards more
    private const int ShareBits = 8;
    private const int ColorBits = 8;
    private const int Whole = 1 << ShareBits;

    private readonly int _width;
    private readonly int _height;
    private readonly int[] _left;
    private readonly int[] _leftShare; // of Whole
    private readonly byte[] _nv12 = new byte[VideoRecorder.Width * VideoRecorder.Height * 3 / 2];
    private readonly int[] _shown; // the pixels _nv12 has
    private bool _isEmpty = true;

    // Mixing two colours gives the same before and after the conversion, so each colour is converted once.
    private readonly int[] _cachedColors = new int[ColorCacheSize];
    private readonly int[] _cachedYuv = new int[ColorCacheSize * 3];
    private readonly int[] _y;
    private readonly int[] _u;
    private readonly int[] _v;

    public VideoPicture(int width, int height)
    {
        _width = width;
        _height = height;
        _shown = new int[width * height];
        _y = new int[width + 1];
        _u = new int[width + 1];
        _v = new int[width + 1];
        Array.Fill(_cachedColors, -1); // no colour: the top byte is left out below
        // Each column of the video covers part of one or two pixels.
        _left = new int[VideoRecorder.Width];
        _leftShare = new int[VideoRecorder.Width];
        double step = width / (double)VideoRecorder.Width;
        for (int x = 0; x < VideoRecorder.Width; x++)
        {
            double start = x * step;
            int pixel = Math.Min(width - 1, (int)start);
            double end = start + step;
            _left[x] = pixel;
            _leftShare[x] = (int)Math.Round((Math.Min(end, pixel + 1) - start) / step * Whole);
        }
    }

    /// <summary>
    /// The picture as NV12: a plane of Y, then U and V together at half the size. It is valid until the next call, which
    /// converts only the lines that differ.
    /// </summary>
    public ReadOnlySpan<byte> ToNv12(int[] pixels)
    {
        const int width = VideoRecorder.Width;
        int linesPerRow = VideoRecorder.Height / _height; // 4 for 288 lines
        Span<byte> luma = _nv12.AsSpan(0, width * VideoRecorder.Height);
        Span<byte> chroma = _nv12.AsSpan(width * VideoRecorder.Height);
        for (int line = 0; line < _height; line++)
        {
            ReadOnlySpan<int> row = pixels.AsSpan(line * _width, _width);
            Span<int> shown = _shown.AsSpan(line * _width, _width);
            if (!_isEmpty && row.SequenceEqual(shown))
            {
                continue;
            }

            row.CopyTo(shown);
            int first = line * linesPerRow;
            Span<byte> y = luma.Slice(first * width, width);
            int firstChroma = (first + 1) / 2; // the first even line's
            int chromaLines = (first + linesPerRow + 1) / 2 - firstChroma;
            ConvertRow(row, y, chromaLines > 0 ? chroma.Slice(firstChroma * width, width) : default);
            for (int i = 1; i < linesPerRow; i++)
            {
                y.CopyTo(luma[((first + i) * width)..]);
            }

            for (int i = 1; i < chromaLines; i++)
            {
                chroma.Slice(firstChroma * width, width).CopyTo(chroma[((firstChroma + i) * width)..]);
            }
        }

        _isEmpty = false;

        return _nv12;
    }

    private void ConvertRow(ReadOnlySpan<int> row, Span<byte> luma, Span<byte> chroma)
    {
        // Locals, as the code should be fast in a debug build too.
        int[] ys = _y, us = _u, vs = _v, lefts = _left, shares = _leftShare;
        int last = 0, y = 0, u = 0, v = 0;
        for (int x = 0; x < row.Length; x++)
        {
            int color = row[x] & 0xffffff;
            if (x == 0 || color != last)
            {
                last = color;
                int at = (color ^ color >> 7 ^ color >> 14) & (ColorCacheSize - 1);
                if (_cachedColors[at] != color)
                {
                    AddColor(at, color);
                }

                y = _cachedYuv[at * 3];
                u = _cachedYuv[at * 3 + 1];
                v = _cachedYuv[at * 3 + 2];
            }

            ys[x] = y;
            us[x] = u;
            vs[x] = v;
        }

        // The last column has no right neighbour.
        ys[row.Length] = y;
        us[row.Length] = u;
        vs[row.Length] = v;

        const int half = 1 << (ShareBits + ColorBits - 1);
        for (int x = 0; x < luma.Length; x++)
        {
            int left = lefts[x], share = shares[x];
            luma[x] = (byte)((ys[left] * share + ys[left + 1] * (Whole - share) + half) >> (ShareBits + ColorBits));
        }

        for (int x = 0; x < chroma.Length; x += 2)
        {
            int left = lefts[x], share = shares[x], left2 = lefts[x + 1], share2 = shares[x + 1];
            chroma[x] = (byte)((us[left] * share + us[left + 1] * (Whole - share) +
                us[left2] * share2 + us[left2 + 1] * (Whole - share2) + 2 * half) >> (ShareBits + ColorBits + 1));
            chroma[x + 1] = (byte)((vs[left] * share + vs[left + 1] * (Whole - share) +
                vs[left2] * share2 + vs[left2 + 1] * (Whole - share2) + 2 * half) >> (ShareBits + ColorBits + 1));
        }
    }

    private void AddColor(int at, int color)
    {
        const double scale = 1 << ColorBits;
        int r = color >> 16 & 0xff, g = color >> 8 & 0xff, b = color & 0xff;
        _cachedColors[at] = color;
        _cachedYuv[at * 3] = (int)Math.Round((16 + 0.1826 * r + 0.6142 * g + 0.0620 * b) * scale);
        _cachedYuv[at * 3 + 1] = (int)Math.Round((128 - 0.1006 * r - 0.3386 * g + 0.4392 * b) * scale);
        _cachedYuv[at * 3 + 2] = (int)Math.Round((128 + 0.4392 * r - 0.3989 * g - 0.0403 * b) * scale);
    }
}
