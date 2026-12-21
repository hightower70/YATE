using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SkiaSharp;
using YATE.Core.Platform;

namespace YATE.AvaloniaHost.Platform;

/// <summary>
/// The newest frames, each with its time in the machine and when the host got it, for blending. The emulator's window
/// writes them, the thread that draws the windows reads them.
/// </summary>
public sealed class TvcPicture
{
    private const int Kept = 3;
    private const double MaxGap = 0.1; // seconds of the machine; frames further apart are not mixed

    private readonly object _lock = new();
    private readonly int[][] _pixels = new int[Kept][];
    private readonly FrameTime[] _times = new FrameTime[Kept];
    private readonly long[] _serials = new long[Kept];
    private long _lastSerial;
    private int _count;
    private int _newest = -1;
    private SKImageInfo _info;

    /// <param name="time">
    /// The frame's time in the machine and when the host got it; null shows it alone, as after a step.
    /// </param>
    public void Update(HostVideoFrame frame, FrameTime? time = null)
    {
        if (frame.PixelFormat != HostVideoPixelFormat.Bgr32 || frame.Int32Pixels is null || frame.Stride != frame.Width * sizeof(int))
        {
            throw new NotSupportedException($"Unsupported video pixel format: {frame.PixelFormat}");
        }

        lock (_lock)
        {
            if (_info.Width != frame.Width || _info.Height != frame.Height)
            {
                for (int i = 0; i < Kept; i++)
                {
                    _pixels[i] = new int[frame.Width * frame.Height];
                }

                _info = new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
                _count = 0;
            }

            FrameTime now = time ?? new FrameTime(_count > 0 ? _times[_newest].Time : 0, 0);
            if (time is null || (_count > 0 && (now.Time <= _times[_newest].Time || now.Time - _times[_newest].Time > MaxGap)))
            {
                _count = 0; // nothing to mix with
            }

            _newest = (_newest + 1) % Kept;
            _count = Math.Min(_count + 1, Kept);
            _times[_newest] = now;
            _serials[_newest] = ++_lastSerial;
            frame.Int32Pixels.AsSpan(0, _pixels[_newest].Length).CopyTo(_pixels[_newest]);
        }
    }

    /// <summary>The frames there are, oldest first; empty before the first.</summary>
    public FrameTime[] Times
    {
        get
        {
            lock (_lock)
            {
                var times = new FrameTime[_count];
                for (int i = 0; i < _count; i++)
                {
                    times[i] = _times[(_newest - _count + 1 + i + Kept) % Kept];
                }

                return times;
            }
        }
    }

    /// <returns>A copy of the newest frame, or null before the first.</returns>
    public SKImage? CreateImage() => CreateImage(out _, out _);

    /// <returns>A copy of the frame of this time, or null if it is no longer kept.</returns>
    public SKImage? CreateImage(double time) => CreateImage(time, out _);

    /// <param name="serial">Tells the frames apart, also two frames of one time, as after steps.</param>
    /// <param name="time">The frame's time in the machine.</param>
    public SKImage? CreateImage(out long serial, out double time)
    {
        lock (_lock)
        {
            serial = _newest < 0 ? 0 : _serials[_newest];
            time = _newest < 0 ? 0 : _times[_newest].Time;
            return _newest < 0 ? null : SKImage.FromPixelCopy(_info, MemoryMarshal.AsBytes<int>(_pixels[_newest]));
        }
    }

    /// <param name="serial">Tells the frames apart, also two frames of one time, as after steps.</param>
    public SKImage? CreateImage(double time, out long serial)
    {
        lock (_lock)
        {
            for (int i = 0; i < _count; i++)
            {
                int index = (_newest - i + Kept) % Kept;
                if (_times[index].Time == time)
                {
                    serial = _serials[index];
                    return SKImage.FromPixelCopy(_info, MemoryMarshal.AsBytes<int>(_pixels[index]));
                }
            }

            serial = 0;
            return null;
        }
    }
}
