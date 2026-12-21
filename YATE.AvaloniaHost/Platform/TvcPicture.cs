using System;
using System.Runtime.InteropServices;
using SkiaSharp;
using YATE.Core.Platform;

namespace YATE.AvaloniaHost.Platform;

/// <summary>The newest frame. The emulator's window writes it, the thread that draws the windows reads it.</summary>
public sealed class TvcPicture
{
    private readonly object _lock = new();
    private int[] _pixels = [];
    private SKImageInfo _info;

    public void Update(HostVideoFrame frame)
    {
        if (frame.PixelFormat != HostVideoPixelFormat.Bgr32 || frame.Int32Pixels is null || frame.Stride != frame.Width * sizeof(int))
        {
            throw new NotSupportedException($"Unsupported video pixel format: {frame.PixelFormat}");
        }

        lock (_lock)
        {
            if (_info.Width != frame.Width || _info.Height != frame.Height)
            {
                _pixels = new int[frame.Width * frame.Height];
                _info = new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            }

            frame.Int32Pixels.AsSpan(0, _pixels.Length).CopyTo(_pixels);
        }
    }

    /// <returns>A copy, or null before the first frame.</returns>
    public SKImage? CreateImage()
    {
        lock (_lock)
        {
            return _pixels.Length == 0 ? null : SKImage.FromPixelCopy(_info, MemoryMarshal.AsBytes<int>(_pixels));
        }
    }
}
