namespace YATE.Core.Platform;

public enum HostVideoPixelFormat
{
    Bgr32
}

public sealed class HostVideoFrame
{
    public HostVideoFrame(byte[] pixels, int width, int height, int stride, HostVideoPixelFormat pixelFormat)
    {
        BytePixels = pixels ?? throw new ArgumentNullException(nameof(pixels));
        Width = width;
        Height = height;
        Stride = stride;
        PixelFormat = pixelFormat;
    }

    public HostVideoFrame(int[] pixels, int width, int height, int stride, HostVideoPixelFormat pixelFormat)
    {
        Int32Pixels = pixels ?? throw new ArgumentNullException(nameof(pixels));
        Width = width;
        Height = height;
        Stride = stride;
        PixelFormat = pixelFormat;
    }

    public byte[] BytePixels { get; }
    public int[] Int32Pixels { get; }
    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }
    public HostVideoPixelFormat PixelFormat { get; }
}

public delegate void HostVideoFrameReadyHandler(object sender, HostVideoFrame frame);
