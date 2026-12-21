using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using YATE.AvaloniaHost.ViewModels;
using YATE.Core.Platform;

namespace YATE.AvaloniaHost.Platform;

internal sealed class AvaloniaVideoPresenter
{
    private readonly DisplayPaneViewModel _displayPane;
    private WriteableBitmap? _bitmap;

    public AvaloniaVideoPresenter(DisplayPaneViewModel displayPane)
    {
        _displayPane = displayPane;
    }

    public void Present(HostVideoFrame frame)
    {
        if (frame.PixelFormat != HostVideoPixelFormat.Bgr32)
        {
            throw new NotSupportedException($"Unsupported video pixel format: {frame.PixelFormat}");
        }

        if (_bitmap is null || _bitmap.PixelSize.Width != frame.Width || _bitmap.PixelSize.Height != frame.Height)
        {
            _bitmap = new WriteableBitmap(
                new PixelSize(frame.Width, frame.Height),
                new Vector(96, 96),
                PixelFormat.Bgra8888,
                AlphaFormat.Opaque);

            _displayPane.VideoSource = _bitmap;
        }

        using (ILockedFramebuffer lockedFrameBuffer = _bitmap.Lock())
        {
            if (frame.Int32Pixels is not null)
            {
                CopyInt32Pixels(frame, lockedFrameBuffer);
            }
            else if (frame.BytePixels is not null)
            {
                CopyBytePixels(frame, lockedFrameBuffer);
            }
        }

        _displayPane.RefreshVideoSource();
    }

    private static void CopyInt32Pixels(HostVideoFrame frame, ILockedFramebuffer lockedFrameBuffer)
    {
        int[] pixels = frame.Int32Pixels!;
        int sourceRowPixels = frame.Stride / sizeof(int);

        if (lockedFrameBuffer.RowBytes == frame.Stride)
        {
            Marshal.Copy(pixels, 0, lockedFrameBuffer.Address, pixels.Length);
            return;
        }

        for (int y = 0; y < frame.Height; y++)
        {
            IntPtr destination = lockedFrameBuffer.Address + y * lockedFrameBuffer.RowBytes;
            Marshal.Copy(pixels, y * sourceRowPixels, destination, sourceRowPixels);
        }
    }

    private static void CopyBytePixels(HostVideoFrame frame, ILockedFramebuffer lockedFrameBuffer)
    {
        byte[] pixels = frame.BytePixels!;

        if (lockedFrameBuffer.RowBytes == frame.Stride)
        {
            Marshal.Copy(pixels, 0, lockedFrameBuffer.Address, pixels.Length);
            return;
        }

        for (int y = 0; y < frame.Height; y++)
        {
            IntPtr destination = lockedFrameBuffer.Address + y * lockedFrameBuffer.RowBytes;
            Marshal.Copy(pixels, y * frame.Stride, destination, frame.Stride);
        }
    }
}
