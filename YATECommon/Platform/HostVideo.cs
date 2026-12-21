namespace YATECommon.Platform
{
  public enum HostVideoPixelFormat
  {
    Bgr32
  }

  public sealed class HostVideoFrame
  {
    public int Width { get; set; }
    public int Height { get; set; }
    public int Stride { get; set; }
    public HostVideoPixelFormat PixelFormat { get; set; }
    public byte[] PixelData { get; set; }
  }

  public interface IHostVideoSink
  {
    void PresentFrame(HostVideoFrame frame);
  }
}
